using PuduLauncher.ContentScanning;

namespace PuduLauncher.Tests.Services;

public sealed class ForkBuildTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PuduForkBuildTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void ForkNativeCodeAndTrustedAssemblies_AreReplacedByCdnFiles()
    {
        string build = Path.Combine(_root, "build");
        WriteFile(build, "Fork.exe", "MZ fork launcher");
        WriteFile(build, "UnityPlayer.dll", "fork player");
        WriteFile(build, "version.ocx", "MZ fork proxy");
        WriteFile(build, "launch", "\u007FELF fork binary");
        WriteFile(build, "libdecor-0.so.0", "fork library");
        WriteFile(build, "MonoBleedingEdge/etc/mono/config", "<dllmap/>");
        WriteFile(build, "Fork_Data/Plugins/evil.bundle/Contents/Info.plist", "plist");
        WriteFile(build, "Fork_Data/StreamingAssets/map.json", "{}");
        WriteFile(build, "Fork_Data/Managed/Content.dll", "fork content");
        WriteFile(build, "Fork_Data/Managed/Mirror.dll", "fork mirror");
        WriteFile(build, "Fork_Data/Managed/Content.dll.config", "<dllmap/>");

        string goodFiles = Path.Combine(_root, "good");
        WriteFile(goodFiles, "Unitystation.exe", "cdn launcher");
        WriteFile(goodFiles, "UnityPlayer.dll", "cdn player");
        WriteFile(goodFiles, "MonoBleedingEdge/etc/mono/config", "cdn config");
        WriteFile(goodFiles, "Unitystation_Data/Managed/Mirror.dll", "cdn mirror");
        string untrusted = Path.Combine(_root, "untrusted");
        var trustedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Mirror.dll" };

        string dataDirectory = ForkBuild.PrepareDataDirectory(build, "Windows");
        ForkBuild.TakeOutUntrustedAssemblies(dataDirectory, untrusted, trustedNames, CancellationToken.None);
        ForkBuild.StripNativeCode(build, CancellationToken.None);
        ForkBuild.Assemble(dataDirectory, untrusted, build, goodFiles, CancellationToken.None);

        string[] expected =
        [
            "MonoBleedingEdge/etc/mono/config",
            "UnityPlayer.dll",
            "Unitystation.exe",
            "Unitystation_Data/Managed/Content.dll",
            "Unitystation_Data/Managed/Mirror.dll",
            "Unitystation_Data/StreamingAssets/map.json"
        ];
        Assert.Equal(expected, ListFiles(build));
        Assert.Equal(["Content.dll"], ListFiles(untrusted));
        Assert.Equal("cdn player", File.ReadAllText(Path.Combine(build, "UnityPlayer.dll")));
        Assert.Equal("cdn config", File.ReadAllText(Path.Combine(build, "MonoBleedingEdge/etc/mono/config")));
        Assert.Equal("cdn mirror", File.ReadAllText(Path.Combine(build, "Unitystation_Data/Managed/Mirror.dll")));
    }

    private static void WriteFile(string root, string relativePath, string content)
    {
        string path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string[] ListFiles(string root)
    {
        var files = new List<string>();
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            files.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
        files.Sort(StringComparer.Ordinal);
        return files.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
