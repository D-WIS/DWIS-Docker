using Docker.DotNet.Models;
using DWIS.Docker.Core.Catalog;
using DWIS.Docker.Core.Models;
using DWIS.Docker.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ContainerState = DWIS.Docker.Core.Models.ContainerState;

namespace DWIS.Docker.Core.Tests;

/// <summary>Updating the image of a container: pull first, and remove the old image only when nothing needs it.</summary>
public class ImageUpdateTests
{
    private const string Old = "sha256:old";
    private const string New = "sha256:new";

    [Fact]
    public async Task The_new_image_is_pulled_before_the_container_is_touched()
    {
        var docker = new FakeDocker(hubImage: New, "bb-1");

        await Update(docker, "bb-1");

        Assert.Equal(["pull", "stop bb-1", "remove bb-1", "create bb-1", $"rmi {Old}", "start bb-1"], docker.Log);
    }

    [Fact]
    public async Task A_failed_pull_leaves_the_container_alone()
    {
        var docker = new FakeDocker(hubImage: New, "bb-1") { PullError = new ImagePullException("Could not pull: no network") };

        await Assert.ThrowsAsync<ImagePullException>(() => Update(docker, "bb-1"));

        Assert.Equal(["pull"], docker.Log);
        Assert.Equal(Old, Assert.Single(docker.Containers).ImageId);
    }

    [Fact]
    public async Task The_old_image_is_kept_while_another_container_uses_it()
    {
        var docker = new FakeDocker(hubImage: New, "bb-1", "bb-2");

        await Update(docker, "bb-1");

        Assert.DoesNotContain(docker.Log, l => l.StartsWith("rmi"));
        Assert.Contains(Old, docker.Images.Keys);
        Assert.Equal(New, docker.Containers.Single(c => c.Name == "bb-1").ImageId);
    }

    [Fact]
    public async Task The_old_image_is_removed_when_its_last_container_is_updated()
    {
        var docker = new FakeDocker(hubImage: New, "bb-1", "bb-2");

        await Update(docker, "bb-1");
        await Update(docker, "bb-2");

        Assert.Equal([$"rmi {Old}"], docker.Log.Where(l => l.StartsWith("rmi")));
        Assert.Equal([New], docker.Images.Keys);
    }

    [Fact]
    public async Task Nothing_is_removed_when_the_image_was_already_the_newest()
    {
        var docker = new FakeDocker(hubImage: Old, "bb-1");

        await Update(docker, "bb-1");

        Assert.DoesNotContain(docker.Log, l => l.StartsWith("rmi"));
        Assert.Equal([Old], docker.Images.Keys);
    }

    [Fact]
    public async Task An_old_image_that_still_has_another_tag_is_kept()
    {
        var docker = new FakeDocker(hubImage: New, "bb-1");
        docker.Images[Old].Add("my/copy:1");

        await Update(docker, "bb-1");

        Assert.DoesNotContain(docker.Log, l => l.StartsWith("rmi"));
    }

    [Fact]
    public async Task Images_from_the_local_folder_are_never_removed()
    {
        var docker = new FakeDocker(hubImage: New, "bb-1");
        var settings = new InMemorySettingsStore(new AppSettings { ImageSource = ImageSource.LocalFolder });

        await Update(docker, "bb-1", settings);

        Assert.DoesNotContain(docker.Log, l => l.StartsWith("rmi"));
        Assert.Equal("pull", docker.Log[0]);
    }

    // ---------------------------------------------------------------- helpers

    private static Task Update(FakeDocker docker, string name, InMemorySettingsStore? settings = null)
    {
        settings ??= new InMemorySettingsStore();
        var env = new HostEnvironment(
            new DwisCoreOptions { DataDirectory = Path.Combine(Path.GetTempPath(), "dwis-docker-tests") },
            NullLogger<HostEnvironment>.Instance);
        var manager = new ModuleManager(docker, new FakeStatus(), settings, new ConfigFileService(env, settings), new OperationTracker(), env, NullLogger<ModuleManager>.Instance);
        var board = new BlackboardInfo(docker.Containers.Single(c => c.Name == name), 48030, HubUrl: null, Group: null, IsLegacy: false);
        return manager.UpdateBlackboardImageAsync(board);
    }

    private sealed class FakeStatus : IStatusService
    {
        public StatusSnapshot Current => StatusSnapshot.Empty;
#pragma warning disable CS0067 // never raised in these tests
        public event EventHandler<StatusSnapshot>? Changed;
#pragma warning restore CS0067
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CheckForUpdatesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>A tiny Docker: images with tags, containers, and a log of what was asked.</summary>
    private sealed class FakeDocker : IDockerService
    {
        private readonly string _hubImage;

        public FakeDocker(string hubImage, params string[] blackboards)
        {
            _hubImage = hubImage;
            Images[Old] = [ModuleCatalog.Blackboard.ImageRef];
            foreach (var name in blackboards)
                Containers.Add(Info(name, ContainerState.Running, ModuleCatalog.Blackboard.ImageRef, Old, new Dictionary<string, string>()));
        }

        public Dictionary<string, List<string>> Images { get; } = [];
        public List<ContainerInfo> Containers { get; } = [];
        public List<string> Log { get; } = [];
        public Exception? PullError { get; init; }

        public string EndpointDescription => "fake";

        private static ContainerInfo Info(string name, ContainerState state, string imageRef, string imageId, IDictionary<string, string> labels) =>
            new($"id-{name}", name, state, state.ToString(), imageRef, imageId, new Dictionary<string, string>(labels), DateTimeOffset.UtcNow);

        private string NameOf(string containerId) => Containers.Single(c => c.Id == containerId).Name;

        public Task AcquireImageAsync(string imageRef, IProgress<PullProgress>? progress, CancellationToken ct = default)
        {
            Log.Add("pull");
            if (PullError is not null) return Task.FromException(PullError);
            foreach (var tags in Images.Values) tags.Remove(imageRef);
            if (!Images.TryGetValue(_hubImage, out var target)) Images[_hubImage] = target = [];
            target.Add(imageRef);
            return Task.CompletedTask;
        }

        public Task StopAsync(string containerId, CancellationToken ct = default)
        {
            Log.Add($"stop {NameOf(containerId)}");
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string containerId, bool force, CancellationToken ct = default)
        {
            Log.Add($"remove {NameOf(containerId)}");
            Containers.RemoveAll(c => c.Id == containerId);
            return Task.CompletedTask;
        }

        public Task<ContainerInfo> CreateContainerAsync(ModuleDefinition module, RunContext ctx, IProgress<PullProgress>? progress, CancellationToken ct = default)
        {
            var spec = ContainerSpecBuilder.Build(module, ctx);
            Log.Add($"create {spec.Name}");
            var imageId = Images.Single(i => i.Value.Contains(spec.Image)).Key;
            var info = Info(spec.Name, ContainerState.Created, spec.Image, imageId, spec.Labels);
            Containers.Add(info);
            return Task.FromResult(info);
        }

        public Task StartAsync(string containerId, CancellationToken ct = default)
        {
            Log.Add($"start {NameOf(containerId)}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ContainerInfo>> ListContainersAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContainerInfo>>(Containers.ToList());

        public Task<IReadOnlyList<LocalImageInfo>> ListImagesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LocalImageInfo>>(Images
                .Select(i => new LocalImageInfo(i.Key, i.Value.Count == 0 ? ["<none>:<none>"] : i.Value.ToList(), [], DateTimeOffset.UtcNow))
                .ToList());

        public Task<bool> RemoveImageAsync(string imageRef, bool force, CancellationToken ct = default)
        {
            Log.Add($"rmi {imageRef}");
            return Task.FromResult(Images.Remove(imageRef));
        }

        public Task<EngineStatus> PingAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ContainerInspectResponse> InspectAsync(string containerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> CreateRawAsync(CreateContainerParameters parameters, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RestartAsync(string containerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetLogsAsync(string containerId, int tailLines, CancellationToken ct = default) => throw new NotSupportedException();
        public Task PullImageAsync(string repo, string tag, IProgress<PullProgress>? progress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task LoadImageAsync(string tarballPath, IProgress<PullProgress>? progress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task EnsureImageAsync(string imageRef, IProgress<PullProgress>? progress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RecreateContainersOfImageAsync(string imageRef, bool pull, IProgress<PullProgress>? progress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task LaunchSelfUpdaterAsync(string appImageRef, string updaterImageRef, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> DetectHostVolumesRootAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
