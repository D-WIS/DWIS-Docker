// Recreates every container of the given image with a freshly pulled copy.
// Runs as a throwaway container launched by dwis-docker's "Update application" button.
// With --no-pull the image was already loaded from a tarball by the app, so it is not pulled.

using DWIS.Docker.Core;
using DWIS.Docker.Core.Catalog;
using DWIS.Docker.Core.Models;
using DWIS.Docker.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var pull = !args.Contains(DockerService.NoPullArgument, StringComparer.OrdinalIgnoreCase);
var imageRef = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? ModuleCatalog.AppImageRef;

var services = new ServiceCollection()
    .AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information))
    .AddDwisDockerCore(o =>
    {
        o.PersistSettings = false;
        o.EnableHubs = false;
        o.EnableMonitor = false;
    });

await using var provider = services.BuildServiceProvider();
var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("updater");
var docker = provider.GetRequiredService<IDockerService>();

using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
var progress = new Progress<PullProgress>(p =>
{
    if (p.OverallFraction is { } f) Console.WriteLine($"  {p.Status} {f:P0}");
});

try
{
    logger.LogInformation("Updating containers of {Image}{Mode}", imageRef, pull ? "" : " (image already loaded, no pull)");
    await docker.RecreateContainersOfImageAsync(imageRef, pull, progress, cts.Token);
    logger.LogInformation("Done");
    return 0;
}
catch (DwisDockerException ex)
{
    logger.LogError("Update failed: {Message}", ex.UserMessage);
    return 1;
}
catch (OperationCanceledException)
{
    logger.LogError("Update timed out");
    return 2;
}
