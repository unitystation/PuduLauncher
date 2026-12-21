using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using PuduLauncher.Constants;
using PuduLauncher.ContentScanning;
using PuduLauncher.Services.Interfaces;

namespace PuduLauncher.Services;

public class ScannerService(
    IHttpClientFactory httpClientFactory,
    IEnvironmentService environmentService,
    ILogger<ScannerService> logger) : IScannerService
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _goodFilesLocks =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<bool> InstallBuildAsync(string archivePath, string installPath, string declaredGoodFileVersion,
        CancellationToken ct)
    {
        string stagingDirectory = installPath + ".staging";
        string untrustedDirectory = installPath + ".untrusted";
        DeleteDirectoryIfExists(stagingDirectory);
        DeleteDirectoryIfExists(untrustedDirectory);
        try
        {
            logger.LogInformation("Extracting build to {Path}", stagingDirectory);
            await ZipFile.ExtractToDirectoryAsync(archivePath, stagingDirectory, ct);

            string platform = environmentService.GetPlatformName();
            string dataDirectory = ForkBuild.PrepareDataDirectory(stagingDirectory, platform);
            string goodFileVersion = await ResolveGoodFileVersionAsync(declaredGoodFileVersion, dataDirectory);

            string goodFilesDirectory = await DownloadGoodFilesAsync(goodFileVersion, ct);
            string trustedDirectory = FindManagedDirectory(goodFilesDirectory)
                ?? throw new CodeScanningException($"Good files {goodFileVersion} have no Managed directory.");
            HashSet<string> trustedNames = GetFileNames(trustedDirectory);
            logger.LogInformation("Good files loaded: {Count} trusted DLLs for version {Version}",
                trustedNames.Count, goodFileVersion);

            ForkBuild.TakeOutUntrustedAssemblies(dataDirectory, untrustedDirectory, trustedNames, ct);
            ForkBuild.StripNativeCode(stagingDirectory, ct);

            bool scanPassed = await ScanAsync(untrustedDirectory, trustedDirectory, ct);
            if (!scanPassed) return false;

            ForkBuild.Assemble(dataDirectory, untrustedDirectory, stagingDirectory, goodFilesDirectory, ct);
            DeleteDirectoryIfExists(installPath);
            Directory.Move(stagingDirectory, installPath);
            return true;
        }
        finally
        {
            DeleteDirectoryIfExists(stagingDirectory);
            DeleteDirectoryIfExists(untrustedDirectory);
        }
    }

    public async Task<bool> IsAllowedGoodFileVersionAsync(string goodFileVersion)
    {
        try
        {
            using HttpClient client = httpClientFactory.CreateClient();
            string json = await client.GetStringAsync(Api.AllowedGoodFilesUrl);

            using JsonDocument doc = JsonDocument.Parse(json);
            foreach (JsonElement element in doc.RootElement.EnumerateArray())
            {
                if (element.GetString() == goodFileVersion) return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to validate GoodFileVersion: {Version}", goodFileVersion);
            return false;
        }
    }

    private async Task<string> ResolveGoodFileVersionAsync(string declaredGoodFileVersion, string dataDirectory)
    {
        string? goodFileVersion = string.IsNullOrWhiteSpace(declaredGoodFileVersion)
            ? ForkBuild.ReadGoodFileVersion(dataDirectory)
            : declaredGoodFileVersion;
        if (string.IsNullOrWhiteSpace(goodFileVersion))
            throw new CodeScanningException("The build does not declare a GoodFileVersion.");
        if (!await IsAllowedGoodFileVersionAsync(goodFileVersion))
            throw new CodeScanningException($"GoodFileVersion {goodFileVersion} is not on the allow list.");
        return goodFileVersion;
    }

    private async Task<bool> ScanAsync(string untrustedDirectory, string trustedDirectory, CancellationToken ct)
    {
        using HttpClient client = httpClientFactory.CreateClient();
        string runtimeIdentifier = environmentService.GetRuntimeIdentifier();
        string cacheDirectory = Path.Combine(environmentService.GetUserdataDirectory(), "CodeScan");
        var scanner = new CodeScanClient(client, cacheDirectory, runtimeIdentifier);
        return await scanner.ScanAsync(untrustedDirectory, trustedDirectory,
            message => logger.LogInformation("[CodeScan] {Message}", message), ct);
    }

    private static HashSet<string> GetFileNames(string directory)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(directory, "*.dll"))
            names.Add(Path.GetFileName(file));
        return names;
    }

    private void DeleteDirectoryIfExists(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to clean up directory: {Path}", path);
        }
    }

    private async Task<string> DownloadGoodFilesAsync(string goodFileVersion, CancellationToken ct)
    {
        string platformSuffix = environmentService.GetPlatformName();

        string folderName = $"{goodFileVersion}_{platformSuffix}";
        string cachePath = Path.Combine(
            environmentService.GetUserdataDirectory(), "GoodFiles", goodFileVersion, folderName);

        if (Directory.Exists(cachePath))
        {
            logger.LogDebug("Using cached good files at {Path}", cachePath);
            return cachePath;
        }

        SemaphoreSlim perVersionLock = _goodFilesLocks.GetOrAdd(cachePath, _ => new SemaphoreSlim(1, 1));
        await perVersionLock.WaitAsync(ct);
        try
        {
            // Another concurrent scan may have completed while we waited.
            if (Directory.Exists(cachePath))
            {
                logger.LogDebug("Using cached good files at {Path}", cachePath);
                return cachePath;
            }

            string zipUrl = $"{Api.GoodFilesBaseUrl}/{goodFileVersion}/{folderName}.zip";
            logger.LogInformation("Downloading good files from {Url}", zipUrl);

            using HttpClient client = httpClientFactory.CreateClient();
            using HttpResponseMessage response = await client.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            string extractPath = Path.Combine(
                environmentService.GetUserdataDirectory(), "GoodFiles", goodFileVersion);
            Directory.CreateDirectory(extractPath);

            await using Stream responseStream = await response.Content.ReadAsStreamAsync(ct);
            await using ZipArchive archive = new(responseStream);
            await archive.ExtractToDirectoryAsync(extractPath, overwriteFiles: true, cancellationToken: ct);

            // The zip contains a subfolder like StandaloneWindows64; rename to the expected cache name.
            string zipFolderName = environmentService.GetCanonicalEnvironment();

            string zipExtractedDir = Path.Combine(extractPath, zipFolderName);
            if (Directory.Exists(zipExtractedDir) && !string.Equals(zipExtractedDir, cachePath, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(zipExtractedDir, cachePath);
            }

            logger.LogInformation("Good files extracted to {Path}", cachePath);
            return cachePath;
        }
        finally
        {
            perVersionLock.Release();
        }
    }

    private static string? FindManagedDirectory(string installPath)
    {
        if (!Directory.Exists(installPath)) return null;

        // Look for *_Data/Managed/ pattern (Unity convention)
        foreach (string dir in Directory.GetDirectories(installPath))
        {
            string managedPath = Path.Combine(dir, "Managed");
            if (dir.EndsWith("_Data", StringComparison.Ordinal) && Directory.Exists(managedPath))
            {
                return managedPath;
            }
        }

        // macOS: Unitystation.app/Contents/Resources/Data/Managed
        string macPath = Path.Combine(installPath, "Unitystation.app", "Contents", "Resources", "Data", "Managed");
        if (Directory.Exists(macPath))
        {
            return macPath;
        }

        return null;
    }
}
