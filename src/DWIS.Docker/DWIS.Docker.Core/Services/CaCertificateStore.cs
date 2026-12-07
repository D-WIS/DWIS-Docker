using DWIS.Docker.Core.Models;
using Microsoft.Extensions.Logging;

namespace DWIS.Docker.Core.Services;

/// <summary>
/// Lists the extra CA certificates (for example a company root CA) that every container we create
/// should trust. They live in a sub-folder of the volumes root; <see cref="ContainerSpecBuilder"/>
/// mounts each file into <c>/etc/ssl/certs</c>, where .NET on Linux picks it up as a trusted root.
/// </summary>
public sealed class CaCertificateStore(ISettingsStore settings, HostEnvironment env, ILogger<CaCertificateStore> logger)
{
    private static readonly string[] Extensions = [".crt", ".cer", ".pem"];

    private string HostRoot => string.IsNullOrWhiteSpace(settings.Current.HostVolumesRoot) ? env.DefaultHostVolumesRoot : settings.Current.HostVolumesRoot!;

    /// <summary>Host-side folder for the given folder name (the saved setting when null). Empty when turned off or the root is unknown.</summary>
    public string HostFolder(string? folderName = null)
    {
        var name = folderName ?? settings.Current.CaCertificatesFolderName;
        return string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(HostRoot) ? "" : ContainerSpecBuilder.JoinHostPath(HostRoot, name.Trim());
    }

    /// <summary>Certificate file names in the folder (the saved setting when null), sorted. Creates the folder if missing.</summary>
    public IReadOnlyList<string> List(string? folderName = null)
    {
        var name = folderName ?? settings.Current.CaCertificatesFolderName;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(HostRoot)) return [];
        var local = Path.Combine(env.LocalVolumesRoot(HostRoot), name.Trim());
        try
        {
            Directory.CreateDirectory(local);
            return Directory.EnumerateFiles(local)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not list CA certificates in {Folder}", local);
            return [];
        }
    }

    /// <summary>
    /// Certificates to mount into a new container. Only Linux containers have <c>/etc/ssl/certs</c>,
    /// so a Windows engine gets none.
    /// </summary>
    public IReadOnlyList<CaCertificate> ForContainers(bool linuxEngine)
    {
        if (!linuxEngine) return [];
        var folder = HostFolder();
        return List().Select(f => new CaCertificate(ContainerSpecBuilder.JoinHostPath(folder, f), f)).ToList();
    }
}
