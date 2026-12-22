using Microsoft.Extensions.Logging.Abstractions;
using PuduLauncher.Models.Enums;
using PuduLauncher.Services;

namespace PuduLauncher.Tests.Services;

public class EnvironmentServiceTests
{
    [Fact]
    public void GetGameProcessStartInfo_KeepsServerAddressAsOneArgumentWithoutShell()
    {
        const string address = "127.0.0.1; echo INJECTED; $(echo INJECTED)";
        var service = new EnvironmentService(NullLogger<EnvironmentService>.Instance);

        var processStartInfo = service.GetGameProcessStartInfo("game.exe", ["--server", address]);

        Assert.NotNull(processStartInfo);
        Assert.Empty(processStartInfo.Arguments);

        if (service.GetCurrentEnvironment() == CurrentEnvironment.MacOsStandalone)
        {
            Assert.Equal("open", processStartInfo.FileName);
            Assert.Equal(["-a", "game.exe", "--args", "--server", address], processStartInfo.ArgumentList);
            return;
        }

        Assert.Equal("game.exe", processStartInfo.FileName);
        Assert.Equal(["--server", address], processStartInfo.ArgumentList);
    }

    [Fact]
    public void ShouldDisableUpdateCheck_IsTrueOnlyForFlatpak()
    {
        var service = new EnvironmentService(NullLogger<EnvironmentService>.Instance);
        bool shouldDisableUpdateCheck = service.ShouldDisableUpdateCheck();

        Assert.Equal(service.GetCurrentEnvironment() == CurrentEnvironment.LinuxFlatpak, shouldDisableUpdateCheck);
    }

    [Fact]
    public void GetUserdataDirectory_UsesExpectedBaseForCurrentEnvironment()
    {
        var service = new EnvironmentService(NullLogger<EnvironmentService>.Instance);
        string directory = service.GetUserdataDirectory();

        Assert.False(string.IsNullOrWhiteSpace(directory));

        switch (service.GetCurrentEnvironment())
        {
            case CurrentEnvironment.WindowsStandalone:
                Assert.EndsWith("/PuduLauncher", directory, StringComparison.Ordinal);
                break;
            case CurrentEnvironment.LinuxFlatpak:
                Assert.EndsWith("/.var/app/org.corp0.PuduLauncher", directory, StringComparison.Ordinal);
                break;
            case CurrentEnvironment.MacOsStandalone:
            case CurrentEnvironment.LinuxStandalone:
                Assert.EndsWith("/.local/share/PuduLauncher", directory, StringComparison.Ordinal);
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }
}
