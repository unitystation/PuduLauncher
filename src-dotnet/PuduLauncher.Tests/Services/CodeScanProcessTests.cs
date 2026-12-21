using PuduLauncher.ContentScanning;

namespace PuduLauncher.Tests.Services;

public sealed class CodeScanProcessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PuduCodeScanTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("[]", 0, true)]
    [InlineData("[\"Disallowed method\"]", 0, false)]
    [InlineData("[]", 1, false)]
    [InlineData("null", 0, false)]
    [InlineData("{}", 0, false)]
    [InlineData("partial json", 0, false)]
    public async Task ScanResult_RequiresSuccessfulProcessAndEmptyErrorArray(string report, int exitCode, bool expected)
    {
        Directory.CreateDirectory(_root);
        string reportPath = Path.Combine(_root, "errors.json");
        await File.WriteAllTextAsync(reportPath, report);
        var messages = new List<string>();

        Assert.Equal(expected, await CodeScanProcess.ReadResultAsync(reportPath, exitCode, messages.Add, CancellationToken.None));
        if (report.Contains("Disallowed method")) Assert.Contains("Disallowed method", messages);
    }

    [Fact]
    public async Task MissingReport_FailsScan()
    {
        Assert.False(await CodeScanProcess.ReadResultAsync(Path.Combine(_root, "errors.json"), 0, _ => { }, CancellationToken.None));
    }

    [Theory]
    [InlineData("Windows", "Unitystation_Data/Managed")]
    [InlineData("Linux", "Unitystation_Data/Managed")]
    [InlineData("Mac", "Mac.app/Contents/Resources/Data/Managed")]
    public void PrepareBuild_TrustsOnlyCdnFiles(string platform, string relativeManagedPath)
    {
        string untrusted = Path.Combine(_root, "untrusted");
        string trusted = Path.Combine(_root, "trusted");
        Directory.CreateDirectory(untrusted);
        Directory.CreateDirectory(trusted);
        File.WriteAllText(Path.Combine(untrusted, "Content.dll"), "scan me");
        File.WriteAllText(Path.Combine(untrusted, "Mirror.dll"), "fork copy");
        File.WriteAllText(Path.Combine(trusted, "Mirror.dll"), "cdn copy");
        string runDirectory = Path.Combine(_root, "run");
        Directory.CreateDirectory(runDirectory);
        File.WriteAllText(Path.Combine(runDirectory, "FilesToMoveToManaged.json"), "[\"Content\"]");
        string buildDirectory = Path.Combine(runDirectory, "build");

        CodeScanProcess.PrepareBuild(untrusted, trusted, buildDirectory, runDirectory, platform, CancellationToken.None);

        string stagedManaged = Path.Combine(buildDirectory, relativeManagedPath);
        Assert.Equal("scan me", File.ReadAllText(Path.Combine(stagedManaged, "Content.dll")));
        Assert.Equal("cdn copy", File.ReadAllText(Path.Combine(stagedManaged, "Mirror.dll")));
        string trustedDirectory = Path.Combine(runDirectory, "MissingAssemblies", platform);
        Assert.Equal("cdn copy", File.ReadAllText(Path.Combine(trustedDirectory, "Mirror.dll")));
        Assert.Single(Directory.GetFiles(trustedDirectory));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(runDirectory, "FilesToMoveToManaged.json")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
