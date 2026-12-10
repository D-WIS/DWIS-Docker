using System.Text.Json.Serialization;

namespace DWIS.Docker.Core.Models;

/// <summary>Where images come from: Docker Hub, or tarballs (<c>docker save</c> output) in the local images folder.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ImageSource>))]
public enum ImageSource { DockerHub, LocalFolder }

/// <summary>User settings, persisted as JSON by <see cref="Services.ISettingsStore"/>.</summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Docker API endpoint. Null = DOCKER_HOST env var if sane, else the platform default.</summary>
    public string? DockerEndpoint { get; set; }

    /// <summary>Host-side folder that holds the module folders. Null = auto-detected default.</summary>
    public string? HostVolumesRoot { get; set; }

    /// <summary>Value of BLACKBOARD_IP given to modules so they can reach the blackboard.</summary>
    public string BlackboardHostIp { get; set; } = "host.docker.internal";

    /// <summary>
    /// Host path of a PEM file (one or more certificates) that the containers connecting to a hub must trust
    /// in addition to the public CAs, for a hub behind HTTPS with a certificate from a private CA. Null = none.
    /// </summary>
    public string? CaCertificateFile { get; set; }

    public List<HubDefinition> Hubs { get; set; } = [HubDefinition.Norce];

    public bool ReplicationEnabled { get; set; } = true;
    public string? ReplicationHubId { get; set; } = HubDefinition.Norce.Id;
    public string ReplicationGroup { get; set; } = "default";
    public string? ReplicationGroupPassword { get; set; }

    /// <summary>
    /// Docker Hub (pull) or local folder (<c>docker load</c> of the tarballs in <c>&lt;volumes root&gt;/dwis-docker/images</c>).
    /// In local-folder mode the app never contacts Docker Hub.
    /// </summary>
    public ImageSource ImageSource { get; set; } = ImageSource.DockerHub;

    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan RegistryCheckInterval { get; set; } = TimeSpan.FromMinutes(30);
    public int LogTailLines { get; set; } = 500;

    public const string DefaultRecorderImage = "digiwells/dwis-blackboard-recorder:latest";
    public const string DefaultPlayerImage = "digiwells/dwis-blackboard-player:latest";

    /// <summary>Defaults of earlier versions: names that were never published on Docker Hub.</summary>
    public const string LegacyRecorderImage = "digiwells/blackboardrecorder:latest";
    public const string LegacyPlayerImage = "digiwells/blackboardplayer:latest";

    /// <summary>Image of the blackboard recorder (listens to a hub group and writes chunk files).</summary>
    public string RecorderImage { get; set; } = DefaultRecorderImage;

    /// <summary>Image of the blackboard player (replays chunk files into a hub group).</summary>
    public string PlayerImage { get; set; } = DefaultPlayerImage;

    /// <summary>Sub-folder of the volumes root that holds one folder per recording.</summary>
    public string RecordingsFolderName { get; set; } = "Recordings";

    /// <summary>Image of the SignalR hub server, for hubs launched locally.</summary>
    public string LocalHubImage { get; set; } = "digiwells/dwissignalr:latest";

    /// <summary>Image of the standalone hub-to-hub replicator.</summary>
    public string HubReplicationImage { get; set; } = "digiwells/dwishubreplication:latest";

    [JsonIgnore]
    public HubDefinition? ReplicationHub =>
        ReplicationHubId is null ? null : Hubs.FirstOrDefault(h => h.Id == ReplicationHubId);

    /// <summary>
    /// Replaces recorder/player image names that are still the defaults of earlier versions by the published names.
    /// A name the user chose is left alone. Returns true when something changed.
    /// </summary>
    public bool MigrateLegacyImageNames()
    {
        var changed = false;
        if (string.Equals(RecorderImage?.Trim(), LegacyRecorderImage, StringComparison.OrdinalIgnoreCase))
        {
            RecorderImage = DefaultRecorderImage;
            changed = true;
        }
        if (string.Equals(PlayerImage?.Trim(), LegacyPlayerImage, StringComparison.OrdinalIgnoreCase))
        {
            PlayerImage = DefaultPlayerImage;
            changed = true;
        }
        return changed;
    }

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        DockerEndpoint = DockerEndpoint,
        HostVolumesRoot = HostVolumesRoot,
        BlackboardHostIp = BlackboardHostIp,
        CaCertificateFile = CaCertificateFile,
        Hubs = Hubs.ToList(),
        ReplicationEnabled = ReplicationEnabled,
        ReplicationHubId = ReplicationHubId,
        ReplicationGroup = ReplicationGroup,
        ReplicationGroupPassword = ReplicationGroupPassword,
        ImageSource = ImageSource,
        PollingInterval = PollingInterval,
        RegistryCheckInterval = RegistryCheckInterval,
        LogTailLines = LogTailLines,
        RecorderImage = RecorderImage,
        PlayerImage = PlayerImage,
        RecordingsFolderName = RecordingsFolderName,
        LocalHubImage = LocalHubImage,
        HubReplicationImage = HubReplicationImage
    };

    /// <summary>Returns a list of problems; empty when the settings are usable.</summary>
    /// <param name="fileExists">
    /// Tells whether a host file exists; the CA certificate file is checked with it when given. Null skips the
    /// check (the file is a host path, which this process cannot always see).
    /// </param>
    public IReadOnlyList<string> Validate(Func<string, bool>? fileExists = null)
    {
        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(DockerEndpoint) && !Uri.TryCreate(DockerEndpoint, UriKind.Absolute, out _))
            errors.Add($"Docker endpoint '{DockerEndpoint}' is not a valid URI.");

        if (string.IsNullOrWhiteSpace(BlackboardHostIp))
            errors.Add("Blackboard host IP must not be empty.");

        if (CaCertificateFile is not null)
        {
            if (string.IsNullOrWhiteSpace(CaCertificateFile) || CaCertificateFile.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                errors.Add("CA certificate file must be a file path, or empty.");
            else if (fileExists is not null && !fileExists(CaCertificateFile))
                errors.Add($"CA certificate file '{CaCertificateFile}' does not exist.");
        }

        if (PollingInterval < TimeSpan.FromSeconds(1) || PollingInterval > TimeSpan.FromMinutes(5))
            errors.Add("Polling interval must be between 1 second and 5 minutes.");

        if (LogTailLines is < 10 or > 100_000)
            errors.Add("Log tail must be between 10 and 100000 lines.");

        if (string.IsNullOrWhiteSpace(RecorderImage) || RecorderImage.Any(char.IsWhiteSpace))
            errors.Add("Recorder image must be a valid image reference.");
        if (string.IsNullOrWhiteSpace(PlayerImage) || PlayerImage.Any(char.IsWhiteSpace))
            errors.Add("Player image must be a valid image reference.");
        if (string.IsNullOrWhiteSpace(RecordingsFolderName) || RecordingsFolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            errors.Add("Recordings folder name must be a plain folder name.");
        if (string.IsNullOrWhiteSpace(LocalHubImage) || LocalHubImage.Any(char.IsWhiteSpace))
            errors.Add("Local hub image must be a valid image reference.");
        if (string.IsNullOrWhiteSpace(HubReplicationImage) || HubReplicationImage.Any(char.IsWhiteSpace))
            errors.Add("Hub replication image must be a valid image reference.");

        var duplicateIds = Hubs.GroupBy(h => h.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicateIds.Count > 0)
            errors.Add($"Duplicate hub ids: {string.Join(", ", duplicateIds)}.");

        foreach (var hub in Hubs)
        {
            if (string.IsNullOrWhiteSpace(hub.Name))
                errors.Add($"Hub '{hub.Id}' has no name.");
            if (!Uri.TryCreate(hub.BaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                errors.Add($"Hub '{hub.Name}' has an invalid URL '{hub.BaseUrl}'.");
        }

        if (ReplicationEnabled)
        {
            if (ReplicationHub is null)
                errors.Add("Replication is enabled but no hub is selected.");
            if (string.IsNullOrWhiteSpace(ReplicationGroup))
                errors.Add("Replication group must not be empty.");
        }

        return errors;
    }
}
