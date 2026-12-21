using System.Text.Json;

namespace PuduLauncher.ContentScanning;

public static class ForkBuild
{
    public const string DataDirectoryName = "Unitystation_Data";
    private const string MacDataPath = "Unitystation.app/Contents/Resources/Data";

    private static readonly string[] NativeExtensions = [".exe", ".dll", ".so", ".dylib", ".bundle"];
    private static readonly string[] NativeDirectorySuffixes = [".bundle", ".framework"];
    private static readonly string[] RuntimeDirectoryNames = ["MonoBleedingEdge"];

    private static readonly byte[][] ExecutableSignatures =
    [
        [.. "MZ"u8],
        [0x7F, 0x45, 0x4C, 0x46],
        [0xFE, 0xED, 0xFA, 0xCE],
        [0xFE, 0xED, 0xFA, 0xCF],
        [0xCE, 0xFA, 0xED, 0xFE],
        [0xCF, 0xFA, 0xED, 0xFE],
        [0xCA, 0xFE, 0xBA, 0xBE],
        [.. "#!"u8]
    ];

    public static string PrepareDataDirectory(string buildDirectory, string platform)
    {
        if (platform == "Mac")
        {
            string macDataDirectory = Path.Combine(buildDirectory, MacDataPath);
            if (!Directory.Exists(macDataDirectory))
                throw new CodeScanningException($"The build has no {MacDataPath} directory.");
            return macDataDirectory;
        }

        string[] dataDirectories = Directory.GetDirectories(buildDirectory, "*_Data");
        if (dataDirectories.Length != 1)
            throw new CodeScanningException($"The build must contain exactly one *_Data directory, found {dataDirectories.Length}.");

        string dataDirectory = dataDirectories[0];
        string expectedDataDirectory = Path.Combine(buildDirectory, DataDirectoryName);
        if (Path.GetFileName(dataDirectory) != DataDirectoryName)
            Directory.Move(dataDirectory, expectedDataDirectory);
        return expectedDataDirectory;
    }

    public static string? ReadGoodFileVersion(string dataDirectory)
    {
        string buildInfoPath = Path.Combine(dataDirectory, "StreamingAssets", "Config", "buildinfo.json");
        if (!File.Exists(buildInfoPath)) return null;

        using JsonDocument buildInfo = JsonDocument.Parse(File.ReadAllText(buildInfoPath));
        if (!buildInfo.RootElement.TryGetProperty("GoodFileVersion", out JsonElement version)) return null;
        if (version.ValueKind != JsonValueKind.String) return null;
        return version.GetString();
    }

    public static void TakeOutUntrustedAssemblies(string dataDirectory, string destination, IReadOnlySet<string> trustedNames,
        CancellationToken ct)
    {
        string managedDirectory = Path.Combine(dataDirectory, "Managed");
        if (!Directory.Exists(managedDirectory))
            throw new CodeScanningException("The build has no Managed directory.");

        Directory.Move(managedDirectory, destination);
        foreach (string directory in Directory.GetDirectories(destination))
            Directory.Delete(directory, recursive: true);

        foreach (string file in Directory.GetFiles(destination))
        {
            ct.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(file);
            bool isAssembly = fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            if (!isAssembly || trustedNames.Contains(fileName)) File.Delete(file);
        }
    }

    public static void StripNativeCode(string buildDirectory, CancellationToken ct)
    {
        foreach (string directory in Directory.GetDirectories(buildDirectory))
        {
            ct.ThrowIfCancellationRequested();
            if (IsNativeDirectory(directory))
            {
                Directory.Delete(directory, recursive: true);
                continue;
            }
            StripNativeCode(directory, ct);
        }

        foreach (string file in Directory.GetFiles(buildDirectory))
        {
            ct.ThrowIfCancellationRequested();
            if (IsNativeFile(file)) File.Delete(file);
        }
    }

    public static void Assemble(string dataDirectory, string scannedAssemblies, string buildDirectory, string goodFilesDirectory,
        CancellationToken ct)
    {
        CodeScanProcess.CopyDirectory(scannedAssemblies, Path.Combine(dataDirectory, "Managed"), ct);
        CodeScanProcess.CopyDirectory(goodFilesDirectory, buildDirectory, ct);
    }

    private static bool IsNativeDirectory(string directory)
    {
        string name = Path.GetFileName(directory);
        foreach (string suffix in NativeDirectorySuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return RuntimeDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsNativeFile(string file)
    {
        string name = Path.GetFileName(file);
        if (name.Contains(".so.", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (string extension in NativeExtensions)
        {
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return HasExecutableSignature(file);
    }

    private static bool HasExecutableSignature(string file)
    {
        Span<byte> header = stackalloc byte[4];
        int read;
        using (FileStream stream = File.OpenRead(file))
            read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

        foreach (byte[] signature in ExecutableSignatures)
        {
            if (read >= signature.Length && header[..signature.Length].SequenceEqual(signature)) return true;
        }
        return false;
    }
}
