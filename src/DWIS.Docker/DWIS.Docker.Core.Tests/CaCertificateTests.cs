using DWIS.Docker.Core.Catalog;
using DWIS.Docker.Core.Models;
using DWIS.Docker.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DWIS.Docker.Core.Tests;

public class CaCertificateTests
{
    private static readonly IReadOnlyList<CaCertificate> Norce = [new(@"C:\Volumes\Certificates\NORCE CA.cer", "NORCE CA.cer")];
    private const string NorceBind = @"C:\Volumes\Certificates\NORCE CA.cer:/etc/ssl/certs/dwis-NORCE_CA.cer:ro";

    [Fact]
    public void Blackboard_gets_certificate_mounted_read_only()
    {
        var ctx = new RunContext("host.docker.internal", @"C:\Volumes", null, true, CaCertificates: Norce);
        var p = ContainerSpecBuilder.Build(ModuleCatalog.Blackboard, ctx);

        Assert.Equal([NorceBind], p.HostConfig.Binds);
    }

    [Fact]
    public void Service_keeps_its_config_folder_first()
    {
        var ctx = new RunContext("host.docker.internal", @"C:\Volumes", null, true, CaCertificates: Norce);
        var p = ContainerSpecBuilder.Build(ModuleCatalog.Composer, ctx);

        Assert.Equal([@"C:\Volumes\DWISAdviceComposerService:/home", NorceBind], p.HostConfig.Binds);
    }

    [Fact]
    public void Hubs_replicators_and_recording_tools_get_certificates()
    {
        var hub = ContainerSpecBuilder.BuildLocalHub(new LocalHubSpec("h", 5291, "", [], []), "img", "local-h", true, Norce);
        var replication = ContainerSpecBuilder.BuildHubReplication(new HubReplicationSpec("r", [new ReplicationRouteInfo("a", "g", "b", "g")]), "img", true, Norce);
        var recorder = ContainerSpecBuilder.BuildRecorder("x", "img", "https://hub", "g", @"C:\Volumes\Recordings\x", true, Norce);

        Assert.Equal([NorceBind], hub.HostConfig.Binds);
        Assert.Equal([NorceBind], replication.HostConfig.Binds);
        Assert.Equal([@"C:\Volumes\Recordings\x:/recording", NorceBind], recorder.HostConfig.Binds);
    }

    [Fact]
    public void Store_lists_certificate_files_and_skips_other_files_and_windows_engines()
    {
        var root = Path.Combine(Path.GetTempPath(), "dwis-ca-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new InMemorySettingsStore(new AppSettings { HostVolumesRoot = root });
            var store = new CaCertificateStore(settings, new HostEnvironment(new DwisCoreOptions(), NullLogger<HostEnvironment>.Instance), NullLogger<CaCertificateStore>.Instance);

            Assert.Empty(store.List()); // creates the folder
            var folder = Path.Combine(root, "Certificates");
            File.WriteAllText(Path.Combine(folder, "norce.cer"), "x");
            File.WriteAllText(Path.Combine(folder, "b.pem"), "x");
            File.WriteAllText(Path.Combine(folder, "readme.txt"), "x");

            Assert.Equal(["b.pem", "norce.cer"], store.List());
            var mounts = store.ForContainers(linuxEngine: true);
            Assert.Equal(ContainerSpecBuilder.JoinHostPath(folder, "b.pem"), mounts[0].HostPath);
            Assert.Empty(store.ForContainers(linuxEngine: false));

            settings.Current.CaCertificatesFolderName = "";
            Assert.Empty(store.ForContainers(linuxEngine: true));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Folder_name_must_be_plain() =>
        Assert.Contains(new AppSettings { CaCertificatesFolderName = "a/b" }.Validate(), e => e.Contains("Certificates folder"));
}
