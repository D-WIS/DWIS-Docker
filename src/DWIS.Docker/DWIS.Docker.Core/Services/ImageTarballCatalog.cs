using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using DWIS.Docker.Core.Models;
using Microsoft.Extensions.Logging;

namespace DWIS.Docker.Core.Services;

/// <summary>One image tarball (<c>docker save</c> output) found in the images folder.</summary>
/// <param name="Path">Path of the file as this process sees it.</param>
/// <param name="Tags">Image references it holds, normalised (<c>repo:tag</c>, no <c>docker.io/</c> or <c>library/</c>).</param>
/// <param name="ImageIds">Ids it holds (<c>sha256:...</c>): image config digests, and manifest digests for the containerd image store.</param>
public sealed record ImageTarball(string Path, DateTimeOffset LastWriteTime, IReadOnlyList<string> Tags, IReadOnlySet<string> ImageIds)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>What the archive's <c>manifest.json</c> / <c>index.json</c> say.</summary>
public sealed record TarballManifest(IReadOnlyList<string> Tags, IReadOnlySet<string> ImageIds);

/// <summary>
/// Lists the image tarballs in <c>&lt;volumes root&gt;/dwis-docker/images</c> and tells which file holds an image.
/// The tags come from inside the archive, so file names do not matter. Archives are read once and cached
/// by path, size and last write time, because reading a large tarball is slow.
/// </summary>
public sealed class ImageTarballCatalog(HostEnvironment env, ISettingsStore settings, ILogger<ImageTarballCatalog> logger)
{
    private static readonly string[] Extensions = [".tar", ".tar.gz", ".tgz"];

    private readonly Dictionary<string, (long size, DateTime written, ImageTarball? tarball)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<ImageTarball> _last = [];

    /// <summary>Where this process reads the tarballs.</summary>
    public string Directory => env.ImagesDirectory(settings.Current);

    /// <summary>The same folder as the user sees it on the host, for messages.</summary>
    public string DirectoryOnHost => env.ImagesDirectoryOnHost(settings.Current);

    /// <summary>The result of the last scan, without touching the disk.</summary>
    public IReadOnlyList<ImageTarball> Last => _last;

    /// <summary>Creates the images folder when it is missing. Never throws.</summary>
    public void EnsureDirectory()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not create the images folder {Folder}: {Message}", Directory, ex.Message);
        }
    }

    /// <summary>Lists the tarballs in the folder, reading only new or changed files. Never throws.</summary>
    public async Task<IReadOnlyList<ImageTarball>> ScanAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = Directory;
            var files = System.IO.Directory.Exists(dir)
                ? new DirectoryInfo(dir).EnumerateFiles().Where(f => IsTarball(f.Name)).ToList()
                : [];

            var result = new List<ImageTarball>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                seen.Add(file.FullName);
                if (_cache.TryGetValue(file.FullName, out var cached) && cached.size == file.Length && cached.written == file.LastWriteTimeUtc)
                {
                    if (cached.tarball is not null) result.Add(cached.tarball);
                    continue;
                }

                var tarball = await Task.Run(() => Read(file), ct).ConfigureAwait(false);
                _cache[file.FullName] = (file.Length, file.LastWriteTimeUtc, tarball);
                if (tarball is not null) result.Add(tarball);
            }
            foreach (var gone in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
                _cache.Remove(gone);

            _last = result.OrderByDescending(t => t.LastWriteTime).ToList();
            return _last;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not list the images folder {Folder}: {Message}", Directory, ex.Message);
            return _last;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The tarball that holds <paramref name="imageRef"/>; the newest file when several do. Scans the folder first.</summary>
    public async Task<ImageTarball?> FindAsync(string imageRef, CancellationToken ct = default) =>
        Find(await ScanAsync(ct).ConfigureAwait(false), imageRef, logger);

    /// <summary>The tarball of <paramref name="imageRef"/> from the last scan.</summary>
    public ImageTarball? Peek(string imageRef) => Find(_last, imageRef, null);

    public static ImageTarball? Find(IEnumerable<ImageTarball> tarballs, string imageRef, ILogger? logger = null)
    {
        var wanted = NormalizeRef(imageRef);
        var matches = tarballs.Where(t => t.Tags.Contains(wanted, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(t => t.LastWriteTime)
            .ToList();
        if (matches.Count > 1)
            logger?.LogWarning("Several tarballs hold {Image}; using the newest, {File}", imageRef, matches[0].FileName);
        return matches.FirstOrDefault();
    }

    public static bool IsTarball(string fileName) =>
        Extensions.Any(e => fileName.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Normalises an image reference the way <c>docker save</c> writes it: adds <c>:latest</c> when there is no tag
    /// and drops the <c>docker.io/</c> and <c>library/</c> prefixes the containerd image store adds.
    /// </summary>
    public static string NormalizeRef(string imageRef)
    {
        var r = imageRef.Trim();
        if (r.StartsWith("docker.io/", StringComparison.OrdinalIgnoreCase)) r = r["docker.io/".Length..];
        if (r.StartsWith("library/", StringComparison.OrdinalIgnoreCase)) r = r["library/".Length..];
        var lastSlash = r.LastIndexOf('/');
        if (r.IndexOf(':', lastSlash + 1) < 0 && !r.Contains('@')) r += ":latest";
        return r;
    }

    private ImageTarball? Read(FileInfo file)
    {
        try
        {
            using var stream = file.OpenRead();
            var manifest = ReadManifest(stream, IsGzip(file.Name));
            if (manifest is null || manifest.Tags.Count == 0)
            {
                logger.LogWarning("{File} in the images folder holds no tagged image (save it with 'docker save repo:tag')", file.Name);
                return null;
            }
            return new ImageTarball(file.FullName, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero), manifest.Tags, manifest.ImageIds);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not read {File} in the images folder: {Message}", file.Name, ex.Message);
            return null;
        }
    }

    private static bool IsGzip(string fileName) =>
        fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the tags and image ids of a <c>docker save</c> archive. Null when it has neither manifest.json nor index.json.</summary>
    public static TarballManifest? ReadManifest(Stream archive, bool gzip)
    {
        using var gz = gzip ? new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true) : null;
        using var reader = new TarReader(gz ?? archive, leaveOpen: true);

        byte[]? manifestJson = null, indexJson = null;
        while (reader.GetNextEntry() is { } entry)
        {
            var name = entry.Name.TrimStart('.', '/');
            if (entry.DataStream is null) continue;
            if (name == "manifest.json") manifestJson = ReadAll(entry.DataStream);
            else if (name == "index.json") indexJson = ReadAll(entry.DataStream);
            if (manifestJson is not null && indexJson is not null) break;
        }
        if (manifestJson is null && indexJson is null) return null;

        var tags = new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (manifestJson is not null) ParseDockerManifest(manifestJson, tags, ids);
        if (indexJson is not null) ParseOciIndex(indexJson, tags, ids);
        return new TarballManifest(tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), ids);
    }

    private static byte[] ReadAll(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    // [{"Config":"<hex>.json" | "blobs/sha256/<hex>","RepoTags":["repo:tag"],"Layers":[...]}]
    private static void ParseDockerManifest(byte[] json, List<string> tags, HashSet<string> ids)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        foreach (var image in doc.RootElement.EnumerateArray())
        {
            if (image.TryGetProperty("RepoTags", out var repoTags) && repoTags.ValueKind == JsonValueKind.Array)
                foreach (var t in repoTags.EnumerateArray())
                    if (t.GetString() is { Length: > 0 } tag) tags.Add(NormalizeRef(tag));
            if (image.TryGetProperty("Config", out var config) && config.GetString() is { Length: > 0 } c)
                ids.Add("sha256:" + Path.GetFileNameWithoutExtension(c.Replace('\\', '/').Split('/')[^1]));
        }
    }

    // {"manifests":[{"digest":"sha256:...","annotations":{"io.containerd.image.name":"docker.io/x/y:tag","org.opencontainers.image.ref.name":"tag"}}]}
    private static void ParseOciIndex(byte[] json, List<string> tags, HashSet<string> ids)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("manifests", out var manifests) || manifests.ValueKind != JsonValueKind.Array) return;
        foreach (var m in manifests.EnumerateArray())
        {
            if (m.TryGetProperty("digest", out var digest) && digest.GetString() is { Length: > 0 } d) ids.Add(d);
            if (m.TryGetProperty("annotations", out var annotations) && annotations.ValueKind == JsonValueKind.Object
                && annotations.TryGetProperty("io.containerd.image.name", out var name) && name.GetString() is { Length: > 0 } n)
                tags.Add(NormalizeRef(n));
        }
    }
}
