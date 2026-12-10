using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using DWIS.Docker.Core.Models;
using DWIS.Docker.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DWIS.Docker.Core.Tests;

public sealed class ImageTarballCatalogTests : IDisposable
{
    private const string LegacyManifest =
        """[{"Config":"0123abcd.json","RepoTags":["digiwells/dwis-scheduler:stable"],"Layers":["l1/layer.tar"]}]""";

    private const string OciManifest =
        """[{"Config":"blobs/sha256/feed42","RepoTags":["digiwells/ddhubserver:latest","digiwells/ddhubserver:v2"],"Layers":[]}]""";

    private const string OciIndex =
        """{"schemaVersion":2,"manifests":[{"digest":"sha256:index1","annotations":{"io.containerd.image.name":"docker.io/digiwells/dwissignalr:latest"}}]}""";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dwis-tarball-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static byte[] Archive(bool gzip, params (string name, string content)[] entries)
    {
        var ms = new MemoryStream();
        using (Stream target = gzip ? new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true) : ms)
        using (var writer = new TarWriter(target, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "blobs/sha256/big") { DataStream = new MemoryStream(new byte[5000]) });
            foreach (var (name, content) in entries)
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) });
        }
        return ms.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reads_tags_and_id_of_the_classic_layout(bool gzip)
    {
        var m = ImageTarballCatalog.ReadManifest(new MemoryStream(Archive(gzip, ("manifest.json", LegacyManifest))), gzip);
        Assert.NotNull(m);
        Assert.Equal(["digiwells/dwis-scheduler:stable"], m.Tags);
        Assert.Contains("sha256:0123abcd", m.ImageIds);
    }

    [Fact]
    public void Reads_tags_and_ids_of_the_oci_layout()
    {
        var m = ImageTarballCatalog.ReadManifest(new MemoryStream(Archive(false, ("index.json", OciIndex), ("manifest.json", OciManifest))), false);
        Assert.NotNull(m);
        Assert.Equal(["digiwells/ddhubserver:latest", "digiwells/ddhubserver:v2", "digiwells/dwissignalr:latest"], m.Tags);
        Assert.Contains("sha256:feed42", m.ImageIds);
        Assert.Contains("sha256:index1", m.ImageIds);
    }

    [Fact]
    public void Archive_without_manifest_gives_nothing() =>
        Assert.Null(ImageTarballCatalog.ReadManifest(new MemoryStream(Archive(false, ("other.json", "{}"))), false));

    [Theory]
    [InlineData("digiwells/x", "digiwells/x:latest")]
    [InlineData("docker.io/digiwells/x:stable", "digiwells/x:stable")]
    [InlineData("docker.io/library/redis:7", "redis:7")]
    [InlineData("localhost:5000/x", "localhost:5000/x:latest")]
    public void Normalizes_references(string input, string expected) =>
        Assert.Equal(expected, ImageTarballCatalog.NormalizeRef(input));

    private (ImageTarballCatalog catalog, string folder) NewCatalog()
    {
        var settings = new InMemorySettingsStore(new AppSettings { HostVolumesRoot = _root, ImageSource = ImageSource.LocalFolder });
        var env = new HostEnvironment(new DwisCoreOptions(), NullLogger<HostEnvironment>.Instance);
        var catalog = new ImageTarballCatalog(env, settings, NullLogger<ImageTarballCatalog>.Instance);
        return (catalog, catalog.Directory);
    }

    [Fact]
    public async Task Folder_is_dwis_docker_images_under_the_volumes_root()
    {
        var (catalog, folder) = NewCatalog();
        Assert.Equal(Path.Combine(_root, "dwis-docker", "images"), folder);
        Assert.Empty(await catalog.ScanAsync()); // missing folder is not an error
        catalog.EnsureDirectory();
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task Finds_the_newest_tarball_of_an_image_and_ignores_other_files()
    {
        var (catalog, folder) = NewCatalog();
        catalog.EnsureDirectory();
        var old = Path.Combine(folder, "old.tar");
        var recent = Path.Combine(folder, "scheduler.tar.gz");
        await File.WriteAllBytesAsync(old, Archive(false, ("manifest.json", LegacyManifest)));
        await File.WriteAllBytesAsync(recent, Archive(true, ("manifest.json", LegacyManifest.Replace("0123abcd", "9999"))));
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.txt"), "not an image");
        await File.WriteAllTextAsync(Path.Combine(folder, "broken.tar"), "not a tar");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));

        var found = await catalog.FindAsync("digiwells/dwis-scheduler:stable");
        Assert.NotNull(found);
        Assert.Equal("scheduler.tar.gz", found.FileName);
        Assert.Contains("sha256:9999", found.ImageIds);
        Assert.Equal(2, catalog.Last.Count);
        Assert.Null(await catalog.FindAsync("digiwells/dwis-scheduler:other"));
    }

    [Fact]
    public async Task Changed_file_is_read_again()
    {
        var (catalog, folder) = NewCatalog();
        catalog.EnsureDirectory();
        var file = Path.Combine(folder, "a.tar");
        await File.WriteAllBytesAsync(file, Archive(false, ("manifest.json", LegacyManifest)));
        Assert.NotNull(await catalog.FindAsync("digiwells/dwis-scheduler:stable"));

        await File.WriteAllBytesAsync(file, Archive(false, ("manifest.json", OciManifest)));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.Null(await catalog.FindAsync("digiwells/dwis-scheduler:stable"));
        Assert.NotNull(await catalog.FindAsync("digiwells/ddhubserver:latest"));

        File.Delete(file);
        Assert.Empty(await catalog.ScanAsync());
    }

    [Fact]
    public void Clone_keeps_the_image_source() =>
        Assert.Equal(ImageSource.LocalFolder, new AppSettings { ImageSource = ImageSource.LocalFolder }.Clone().ImageSource);
}
