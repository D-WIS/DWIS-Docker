using DWIS.Docker.Core.Models;
using MudBlazor;

namespace DWIS.Docker.UI;

/// <summary>How a state is drawn: icon, colour and label. One mapping for every tab.</summary>
public sealed record StateLook(string Icon, Color Color, string Text, string? Tooltip = null);

public static class DwisStates
{
    public static StateLook Container(ContainerInfo? c) => c switch
    {
        null => new(DwisIcons.Missing, Color.Default, "Missing", "No container exists yet"),
        { State: ContainerState.Running } => new(DwisIcons.Running, Color.Success, "Running", c.StatusText),
        { State: ContainerState.Restarting } => new(DwisIcons.Connecting, Color.Info, "Restarting", c.StatusText),
        { State: ContainerState.Paused } => new(DwisIcons.Stopped, Color.Warning, "Paused", c.StatusText),
        { State: ContainerState.Created } => new(DwisIcons.Stopped, Color.Warning, "Created", "Created, never started"),
        { State: ContainerState.Dead } => new(DwisIcons.Error, Color.Error, "Dead", c.StatusText),
        _ => new(DwisIcons.Stopped, Color.Warning, "Stopped", c.StatusText)
    };

    /// <summary>Shown next to a stopped container whose host port is held by running containers, so it cannot start.</summary>
    public static StateLook PortInUse(int port, IReadOnlyList<string> holders) =>
        new(DwisIcons.Mismatch, Color.Warning, "Port in use",
            $"Port {port} is used by {string.Join(", ", holders)}. Stop that container before starting this one.");

    /// <summary>"Pull" (Docker Hub) or "Load" (tarball from the images folder).</summary>
    public static string ImageVerb(ImageSource source) => source == ImageSource.LocalFolder ? "Load" : "Pull";

    public static StateLook Image(ImageStatus s, bool present, ImageSource source = ImageSource.DockerHub) => (s, source) switch
    {
        (ImageStatus.UpToDate, ImageSource.LocalFolder) => new(DwisIcons.UpToDate, Color.Success, "Up to date", "Local image is the one in the images folder"),
        (ImageStatus.UpToDate, _) => new(DwisIcons.UpToDate, Color.Success, "Up to date", "Local image matches the registry"),
        (ImageStatus.UpdateAvailable, ImageSource.LocalFolder) => new(DwisIcons.UpdateAvailable, Color.Warning, "Update available", "The images folder has a different (newer) tarball of this image"),
        (ImageStatus.UpdateAvailable, _) => new(DwisIcons.UpdateAvailable, Color.Warning, "Update available", "The registry has a newer image"),
        (ImageStatus.NotPulled, ImageSource.LocalFolder) => new(DwisIcons.NotPulled, Color.Default, "Not loaded", "Image is not on this machine yet"),
        (ImageStatus.NotPulled, _) => new(DwisIcons.NotPulled, Color.Default, "Not pulled", "Image is not on this machine yet"),
        (_, ImageSource.LocalFolder) => present
            ? new(DwisIcons.Unknown, Color.Default, "Present", "No tarball of this image in the images folder")
            : new(DwisIcons.Unknown, Color.Default, "Unknown", "No tarball of this image in the images folder"),
        _ => present
            ? new(DwisIcons.Unknown, Color.Default, "Present", "Registry not checked yet")
            : new(DwisIcons.Unknown, Color.Default, "Unknown", "Registry not checked yet")
    };

    public static StateLook Config(bool? exists) => exists switch
    {
        null => new(DwisIcons.Config, Color.Default, "No config", "This module has no configuration file"),
        true => new(DwisIcons.Config, Color.Success, "Config", "config.json exists"),
        false => new(DwisIcons.ConfigMissing, Color.Warning, "No file", "config.json has not been created yet")
    };

    public static StateLook Hub(HubConnectionStatus s) => s switch
    {
        HubConnectionStatus.Connected => new(DwisIcons.Connected, Color.Success, "Connected"),
        HubConnectionStatus.Connecting => new(DwisIcons.Connecting, Color.Info, "Connecting"),
        HubConnectionStatus.Reconnecting => new(DwisIcons.Connecting, Color.Warning, "Reconnecting"),
        HubConnectionStatus.Failed => new(DwisIcons.Error, Color.Error, "Failed"),
        _ => new(DwisIcons.Disconnected, Color.Default, "Disconnected")
    };

    public static Color ActionColor(string icon) => icon switch
    {
        DwisIcons.Start => Color.Success,
        DwisIcons.Stop => Color.Error,
        DwisIcons.Restart => Color.Warning,
        DwisIcons.Create => Color.Primary,
        DwisIcons.Update or DwisIcons.Pull => Color.Info,
        DwisIcons.ClearManifests => Color.Warning,
        _ => Color.Default
    };
}
