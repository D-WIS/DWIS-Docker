using DWIS.Docker.Core.Services;
using Xunit;

namespace DWIS.Docker.Core.Tests;

public class InheritedCaCertificateTests
{
    [Theory]
    [InlineData("/home/dwis-docker/company-ca.pem", @"C:\Volumes", @"C:\Volumes\dwis-docker\company-ca.pem")]
    [InlineData("/home/dwis-docker/company-ca.pem", "/home/beda/Volumes", "/home/beda/Volumes/dwis-docker/company-ca.pem")]
    [InlineData("/home//certs/a.pem", @"C:\Volumes\", @"C:\Volumes\certs\a.pem")]
    public void File_under_home_maps_to_the_host_volumes_root(string containerPath, string hostRoot, string expected) =>
        Assert.Equal(expected, HostEnvironment.ToHostPath(containerPath, hostRoot));

    [Theory]
    [InlineData("/etc/ssl/certs/ca-certificates.crt", @"C:\Volumes")] // not under /home: nothing to mount
    [InlineData("/homework/a.pem", @"C:\Volumes")]
    [InlineData("/home/../etc/passwd", @"C:\Volumes")]
    [InlineData("/home/", @"C:\Volumes")]
    [InlineData("/home/dwis-docker/company-ca.pem", "")] // host root not detected yet
    public void Other_paths_give_no_host_path(string containerPath, string hostRoot) =>
        Assert.Null(HostEnvironment.ToHostPath(containerPath, hostRoot));
}
