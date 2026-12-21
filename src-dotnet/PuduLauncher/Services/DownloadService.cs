using System.Collections.Concurrent;
using System.Diagnostics;
using PuduLauncher.Abstractions.Interfaces;
using PuduLauncher.Models.Events;
using PuduLauncher.Models.Installations;
using PuduLauncher.Services.Interfaces;

namespace PuduLauncher.Services;

public class DownloadService(
    IHttpClientFactory httpClientFactory,
    IEventPublisher eventPublisher,
    IScannerService scannerService,
    ILogger<DownloadService> logger) : IDownloadService
{
    private readonly ConcurrentDictionary<string, Download> _downloads = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cancellationTokens = new();

    public async Task StartDownloadAsync(
        DownloadStartRequest request,
        Func<DownloadedInstallation, CancellationToken, Task> onInstalledAsync)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onInstalledAsync);
        ThrowIfRequestIsIncomplete(request);

        logger.LogInformation("Starting download for {ForkName} v{BuildVersion} from {Url}",
            request.ForkName, request.BuildVersion, request.DownloadUrl);

        string key = DownloadKey(request.ForkName, request.BuildVersion);
        if (IsDownloadInProgress(key))
        {
            logger.LogWarning("Download already in progress: {ForkName} v{BuildVersion}",
                request.ForkName, request.BuildVersion);
            return;
        }

        await ThrowIfGoodFileVersionIsNotAllowedAsync(request);

        Download download = CreateDownload(request);
        CancellationTokenSource cts = TrackDownload(key, download);
        await PublishStateChangedAsync(download);

        _ = Task.Run(() => ExecuteDownloadPipelineAsync(download, onInstalledAsync, cts.Token), cts.Token);
    }

    private static void ThrowIfRequestIsIncomplete(DownloadStartRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ForkName))
        {
            throw new InvalidOperationException("Download request fork name is required");
        }

        if (request.BuildVersion <= 0)
        {
            throw new InvalidOperationException("Download request build version must be greater than 0");
        }

        if (string.IsNullOrWhiteSpace(request.DownloadUrl))
        {
            throw new InvalidOperationException("Download request URL is required");
        }

        if (string.IsNullOrWhiteSpace(request.InstallPath))
        {
            throw new InvalidOperationException("Download request install path is required");
        }
    }

    private bool IsDownloadInProgress(string key)
    {
        return _downloads.TryGetValue(key, out Download? existing) && IsActive(existing);
    }

    private async Task ThrowIfGoodFileVersionIsNotAllowedAsync(DownloadStartRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.GoodFileVersion)) return;

        bool isAllowed = await scannerService.IsAllowedGoodFileVersionAsync(request.GoodFileVersion);
        if (!isAllowed)
        {
            throw new InvalidOperationException(
                $"Invalid GoodFileVersion: {request.GoodFileVersion} for {request.ForkName} v{request.BuildVersion}");
        }
    }

    private static Download CreateDownload(DownloadStartRequest request)
    {
        return new Download
        {
            ForkName = request.ForkName,
            BuildVersion = request.BuildVersion,
            DownloadUrl = request.DownloadUrl,
            GoodFileVersion = request.GoodFileVersion,
            InstallPath = request.InstallPath,
            State = DownloadState.InProgress
        };
    }

    private CancellationTokenSource TrackDownload(string key, Download download)
    {
        var cts = new CancellationTokenSource();
        _downloads[key] = download;
        _cancellationTokens[key] = cts;
        return cts;
    }

    public Task CancelDownloadAsync(string forkName, int buildVersion)
    {
        string key = DownloadKey(forkName, buildVersion);

        if (_cancellationTokens.TryRemove(key, out CancellationTokenSource? cts))
        {
            cts.Cancel();
            cts.Dispose();
        }

        if (_downloads.TryGetValue(key, out Download? download))
        {
            download.State = DownloadState.Failed;
            download.ErrorMessage = "Download cancelled by user";
        }

        return Task.CompletedTask;
    }

    public Download? GetDownload(string forkName, int buildVersion)
    {
        _downloads.TryGetValue(DownloadKey(forkName, buildVersion), out var download);
        return download;
    }

    public List<Download> GetActiveDownloads()
    {
        return _downloads.Values
            .Where(IsActive)
            .ToList();
    }

    private static bool IsActive(Download download)
    {
        return download.State is DownloadState.InProgress or DownloadState.Extracting or DownloadState.Scanning;
    }

    private async Task ExecuteDownloadPipelineAsync(
        Download download,
        Func<DownloadedInstallation, CancellationToken, Task> onInstalledAsync,
        CancellationToken ct)
    {
        string key = DownloadKey(download.ForkName, download.BuildVersion);
        string tempZipPath = download.InstallPath + ".zip";

        try
        {
            await DownloadFileAsync(download, tempZipPath, ct);

            download.State = DownloadState.Scanning;
            await PublishStateChangedAsync(download);

            bool scanPassed = await scannerService.InstallBuildAsync(
                tempZipPath, download.InstallPath, download.GoodFileVersion, ct);
            if (!scanPassed)
            {
                download.State = DownloadState.ScanFailed;
                download.ErrorMessage = "Security scan failed. Assemblies contain disallowed code";
                await PublishStateChangedAsync(download);

                CleanupDirectory(download.InstallPath);
                return;
            }

            var downloadedInstallation = new DownloadedInstallation
            {
                ForkName = download.ForkName,
                BuildVersion = download.BuildVersion,
                InstallationPath = download.InstallPath
            };
            await onInstalledAsync(downloadedInstallation, ct);

            download.State = DownloadState.Installed;
            await PublishStateChangedAsync(download);

            logger.LogInformation(
                "Download completed: {ForkName} v{BuildVersion}",
                download.ForkName, download.BuildVersion);
        }
        catch (OperationCanceledException)
        {
            download.State = DownloadState.Failed;
            download.ErrorMessage = "Download cancelled";
            await PublishStateChangedAsync(download);
            CleanupDirectory(download.InstallPath);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Download pipeline failed for {ForkName} v{BuildVersion}",
                download.ForkName, download.BuildVersion);

            download.State = DownloadState.Failed;
            download.ErrorMessage = ex.Message;
            await PublishStateChangedAsync(download);
            CleanupDirectory(download.InstallPath);
        }
        finally
        {
            if (File.Exists(tempZipPath))
            {
                try
                {
                    File.Delete(tempZipPath);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to delete temporary download archive: {Path}", tempZipPath);
                }
            }

            _cancellationTokens.TryRemove(key, out _);
        }
    }

    private async Task DownloadFileAsync(Download download, string tempZipPath, CancellationToken ct)
    {
        using HttpClient client = httpClientFactory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync(
            download.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);

        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? -1;
        download.Size = totalBytes;

        await using Stream responseStream = await response.Content.ReadAsStreamAsync(ct);
        Directory.CreateDirectory(Path.GetDirectoryName(tempZipPath)!);
        await using FileStream fileStream = File.Create(tempZipPath);

        byte[] buffer = new byte[8192];
        long totalRead = 0;
        var progressStopwatch = Stopwatch.StartNew();

        int bytesRead;
        while ((bytesRead = await responseStream.ReadAsync(buffer, ct)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
            totalRead += bytesRead;
            download.Downloaded = totalRead;

            if (totalBytes > 0)
            {
                download.Progress = (int)(totalRead * 100 / totalBytes);
            }

            // Throttle progress events to every 250ms
            if (progressStopwatch.ElapsedMilliseconds >= 250)
            {
                await eventPublisher.PublishAsync(new DownloadProgressEvent
                {
                    ForkName = download.ForkName,
                    BuildVersion = download.BuildVersion,
                    Downloaded = totalRead,
                    Size = totalBytes,
                    Progress = download.Progress
                }, ct);

                progressStopwatch.Restart();
            }
        }

        download.Progress = 100;
        await eventPublisher.PublishAsync(new DownloadProgressEvent
        {
            ForkName = download.ForkName,
            BuildVersion = download.BuildVersion,
            Downloaded = totalRead,
            Size = totalBytes,
            Progress = 100
        }, ct);

        logger.LogInformation("Downloaded {Bytes} bytes for {ForkName} v{BuildVersion}",
            totalRead, download.ForkName, download.BuildVersion);
    }

    private static string DownloadKey(string forkName, int buildVersion)
        => $"{forkName}:{buildVersion}";

    private async Task PublishStateChangedAsync(Download download)
    {
        await eventPublisher.PublishAsync(new DownloadStateChangedEvent
        {
            ForkName = download.ForkName,
            BuildVersion = download.BuildVersion,
            State = download.State,
            ErrorMessage = download.ErrorMessage
        });
    }

    private void CleanupDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to clean up directory: {Path}", path);
        }
    }
}
