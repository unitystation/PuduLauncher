namespace PuduLauncher.Services.Interfaces;

public interface IScannerService
{
    Task<bool> InstallBuildAsync(string archivePath, string installPath, string declaredGoodFileVersion, CancellationToken ct);
    Task<bool> IsAllowedGoodFileVersionAsync(string goodFileVersion);
}
