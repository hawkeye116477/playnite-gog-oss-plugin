using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using CliWrap;
using CommonPlugin;
using CommonPlugin.Enums;
using ComponentAce.Compression.Libs.zlib;
using GogOssLibraryNS.Enums;
using GogOssLibraryNS.Models;
using GogOssLibraryNS.Services;
using Linguini.Shared.Types.Bundle;
using Playnite.Commands;
using Playnite.Common;
using Playnite.SDK;
using Playnite.SDK.Data;
using Playnite.SDK.Models;
using UnifiedDownloadManagerApiNS;
using UnifiedDownloadManagerApiNS.Interfaces;
using UnifiedDownloadManagerApiNS.Models;

namespace GogOssLibraryNS
{
    public class GogOssDownloadLogic : IUnifiedDownloadLogic
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private IPlayniteAPI playniteAPI = API.Instance;
        private static readonly RetryHandler retryHandler = new(new HttpClientHandler());
        private static readonly HttpClient client = new HttpClient(retryHandler);
        public GogDownloadApi gogDownloadApi = new();
        public IProgress<ProgressData> progress { get; set; }
        private long resumeInitialDiskBytes;
        private long resumeInitialNetworkBytes;
        public CancellationTokenSource speedReporterCts { get; set; }
        private Stopwatch speedStopwatch { get; set; }
        private long totalNetworkBytes;
        private long totalDiskBytes;
        private long totalSize;
        private long totalCompressedSize;

        public async Task OnCancelDownload(UnifiedDownload downloadTask)
        {
            var gameID = downloadTask.gameID;

            const int maxRetries = 5;
            int delayMs = 500;
            var tempDir = Path.Combine(downloadTask.fullInstallPath, ".Downloader_temp");
            string resumeStatePath = Path.Combine(tempDir, "resume-state.json");
            var matchingPluginTask = GogOssLibrary.Instance.pluginDownloadData.downloads.FirstOrDefault(t => t.gameID == gameID);
            for (int i = 0; i < maxRetries; i++)
            {
                try
                {
                    if (matchingPluginTask.downloadProperties.downloadAction == DownloadAction.Install)
                    {
                        if (Directory.Exists(downloadTask.fullInstallPath))
                        {
                            Directory.Delete(downloadTask.fullInstallPath, true);
                        }
                    }
                    else
                    {
                        if (File.Exists(resumeStatePath))
                        {
                            File.Delete(resumeStatePath);
                        }
                    }

                    break;
                }
                catch (Exception rex)
                {
                    if (i < maxRetries - 1)
                    {
                        await Task.Delay(delayMs);
                        delayMs *= 2;
                    }
                    else
                    {
                        var itemToRemove = downloadTask.fullInstallPath;
                        if (matchingPluginTask.downloadProperties.downloadAction != DownloadAction.Install)
                        {
                            itemToRemove = resumeStatePath;
                        }

                        logger.Warn(rex, $"Can't remove {itemToRemove}. Please try removing manually.");
                        break;
                    }
                }
            }
        }

        public static bool CheckIfUdmInstalled()
        {
            var playniteAPI = API.Instance;
            bool installed = playniteAPI.Addons.Plugins.Any(plugin => plugin.Id.Equals(UnifiedDownloadManagerSharedProperties.Id));
            if (!installed)
            {
                var options = new List<MessageBoxOption>
                {
                    new MessageBoxOption(LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteInstallGame)),
                    new MessageBoxOption(LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOkLabel)),
                };
                var result = playniteAPI.Dialogs.ShowMessage(
                    LocalizationManager.Instance.GetString(LOC.CommonLauncherNotInstalled,
                        new Dictionary<string, IFluentType> { ["launcherName"] = (FluentString)"Unified Download Manager" }),
                    "GOG OSS library integration", MessageBoxImage.Information, options);
                if (result == options[0])
                {
                    GlobalCommands.NavigateUrl("playnite://playnite/installaddon/UnifiedDownloadManager");
                }
            }

            return installed;
        }

        public Task OnRemoveDownloadEntry(UnifiedDownload downloadTask)
        {
            var matchingPluginTask =
                GogOssLibrary.Instance.pluginDownloadData.downloads.FirstOrDefault(t => t.gameID == downloadTask.gameID);
            if (matchingPluginTask != null)
            {
                GogOssLibrary.Instance.pluginDownloadData.downloads.Remove(matchingPluginTask);
                GogOssLibrary.Instance.SaveDownloadData();
            }

            return Task.CompletedTask;
        }

        public void OpenDownloadPropertiesWindow(UnifiedDownload selectedEntry)
        {
            var window = playniteAPI.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMaximizeButton = false,
            });
            var matchingPluginTask =
                GogOssLibrary.Instance.pluginDownloadData.downloads.FirstOrDefault(t => t.gameID == selectedEntry.gameID);
            window.Title = selectedEntry.name + " — " + LocalizationManager.Instance.GetString(LOC.CommonDownloadProperties);
            window.DataContext = matchingPluginTask;
            window.Content = new GogOssDownloadPropertiesView();
            window.Owner = playniteAPI.Dialogs.GetCurrentAppWindow();
            window.SizeToContent = SizeToContent.WidthAndHeight;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowDialog();
        }

        private async Task RentAndUsePool(int size, Func<byte[], Task> action)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                await action(buffer).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
                catch
                {
                }
            }
        }

        public async Task AddTasks(List<DownloadManagerData.Download> downloadTasks, bool silently = false)
        {
            var unifiedTasks = new List<UnifiedDownload>();
            UnifiedDownloadManagerApi unifiedDownloadManagerApi = new();
            var allDownloads = unifiedDownloadManagerApi.GetAllDownloads();
            List<string> downloadItemsAlreadyAdded = new();
            foreach (var downloadTask in downloadTasks)
            {
                bool completedDownload = true;
                var wantedUnifiedItem = unifiedDownloadManagerApi.GetTask(downloadTask.gameID, GogOssLibrary.Instance.Id.ToString());
                if (wantedUnifiedItem != null)
                {
                    if (wantedUnifiedItem.status != UnifiedDownloadStatus.Completed)
                    {
                        completedDownload = false;
                    }
                }

                if (completedDownload)
                {
                    var wantedPluginItem =
                        GogOssLibrary.Instance.pluginDownloadData.downloads.FirstOrDefault(item => item.gameID == downloadTask.gameID);
                    if (wantedPluginItem != null)
                    {
                        GogOssLibrary.Instance.pluginDownloadData.downloads.Remove(wantedPluginItem);
                        wantedPluginItem =
                            GogOssLibrary.Instance.pluginDownloadData.downloads.FirstOrDefault(item => item.gameID == downloadTask.gameID);
                    }

                    if (wantedUnifiedItem != null)
                    {
                        unifiedDownloadManagerApi.RemoveTask(wantedUnifiedItem);
                        wantedUnifiedItem = unifiedDownloadManagerApi.GetTask(downloadTask.gameID, GogOssLibrary.Instance.Id.ToString());
                    }
                }

                if (wantedUnifiedItem != null)
                {
                    downloadItemsAlreadyAdded.Add(wantedUnifiedItem.name);
                    continue;
                }

                // Search for depends
                var matchingPluginTask = downloadTask;
                if (matchingPluginTask.downloadItemType == DownloadItemType.Game &&
                    (matchingPluginTask.depends == null || matchingPluginTask.depends.Count == 0))
                {
                    var depends = new List<string>();
                    var gameMetaManifest = await gogDownloadApi.GetGameMetaManifest(matchingPluginTask);
                    if (gameMetaManifest.scriptInterpreter)
                    {
                        depends.Add("ISI");
                    }

                    if (gameMetaManifest.dependencies?.Count > 0)
                    {
                        foreach (var dependv2 in gameMetaManifest.dependencies)
                        {
                            var redistManifest = await GogDownloadApi.GetRedistInfo(dependv2);
                            if (!redistManifest._internal)
                            {
                                depends.AddMissing(dependv2);
                            }
                        }
                    }

                    if (gameMetaManifest.version == 1)
                    {
                        foreach (var dependv1 in gameMetaManifest.depots)
                        {
                            if (!dependv1.redist.IsNullOrEmpty() && dependv1.targetDir.IsNullOrEmpty())
                            {
                                depends.AddMissing(dependv1.redist);
                            }
                        }
                    }

                    if (depends.Count > 1)
                    {
                        var nonInstallableDepends = new List<string>
                        {
                            "ISI"
                        };
                        matchingPluginTask.depends = depends.Except(nonInstallableDepends).ToList();
                    }

                    if (depends.Count > 0)
                    {
                        foreach (var depend in depends.ToList())
                        {
                            var dependManifest = await GogDownloadApi.GetRedistInfo(depend);
                            var dependInstallData = new DownloadManagerData.Download
                            {
                                gameID = depend,
                                downloadItemType = DownloadItemType.Dependency,
                                name = dependManifest.readableName,
                            };
                            var dependDownloadPath = Path.Combine(GogOss.DependenciesInstallationPath, "__redist", depend);
                            if (Directory.Exists(dependDownloadPath))
                            {
                                var dependExePath = Path.Combine(GogOss.DependenciesInstallationPath, dependManifest.executable.path);
                                if (File.Exists(dependExePath))
                                {
                                    depends.Remove(depend);
                                    continue;
                                }
                            }

                            var dependInfo = await gogDownloadApi.GetGameMetaManifest(dependInstallData);
                            if (dependInfo.executable.path.IsNullOrEmpty())
                            {
                                depends.Remove(depend);
                                continue;
                            }

                            var dependSize = await GogOss.CalculateGameSize(dependInstallData);
                            dependInstallData.downloadSizeNumber = dependSize.download_size;
                            dependInstallData.installSizeNumber = dependSize.disk_size;
                            dependInstallData.downloadProperties = new();
                            dependInstallData.downloadProperties.maxWorkers = matchingPluginTask.downloadProperties.maxWorkers;
                            dependInstallData.downloadProperties.os = matchingPluginTask.downloadProperties.os;
                            dependInstallData.downloadProperties.installPath = GogOss.DependenciesInstallationPath;
                            dependInstallData.fullInstallPath = Path.Combine(GogOss.DependenciesInstallationPath, "__redist", depend);

                            if (dependInstallData.downloadSizeNumber != 0)
                            {
                                GogOssLibrary.Instance.pluginDownloadData.downloads.Add(dependInstallData);
                                var wantedDependItem = allDownloads.FirstOrDefault(item => item.gameID == depend);
                                var wantedUnifiedTask = unifiedTasks.FirstOrDefault(item => item.gameID == depend);
                                if (wantedDependItem == null && wantedUnifiedTask == null)
                                {
                                    var unifiedDependTask = new UnifiedDownload
                                    {
                                        gameID = dependInstallData.gameID,
                                        name = dependInstallData.name,
                                        downloadSizeBytes = dependInstallData.downloadSizeNumber,
                                        installSizeBytes = dependInstallData.installSizeNumber,
                                        fullInstallPath = dependInstallData.fullInstallPath,
                                        pluginId = GogOssLibrary.Instance.Id.ToString(),
                                        sourceName = "GOG",
                                        addedTime = downloadTask.addedTime,
                                    };
                                    unifiedTasks.Add(unifiedDependTask);
                                }
                            }
                        }
                    }
                }

                // Add main tasks
                GogOssLibrary.Instance.pluginDownloadData.downloads.Add(downloadTask);
                var unifiedTask = new UnifiedDownload
                {
                    gameID = downloadTask.gameID,
                    name = downloadTask.name,
                    downloadSizeBytes = downloadTask.downloadSizeNumber,
                    installSizeBytes = downloadTask.installSizeNumber,
                    fullInstallPath = downloadTask.fullInstallPath,
                    pluginId = GogOssLibrary.Instance.Id.ToString(),
                    sourceName = "GOG",
                    addedTime = downloadTask.addedTime,
                };
                unifiedTasks.Add(unifiedTask);
            }

            await unifiedDownloadManagerApi.AddTasks(unifiedTasks);
            GogOssLibrary.Instance.SaveDownloadData();

            if (!silently && unifiedTasks.Count == 0)
            {
                if (downloadItemsAlreadyAdded.Count > 0)
                {
                    string downloadItemsAlreadyAddedCombined = downloadItemsAlreadyAdded[0];
                    if (downloadItemsAlreadyAdded.Count > 1)
                    {
                        downloadItemsAlreadyAddedCombined = string.Join(", ", downloadItemsAlreadyAdded.Select(item => item.ToString()));
                    }

                    playniteAPI.Dialogs.ShowMessage(
                        LocalizationManager.Instance.GetString(LOC.CommonDownloadAlreadyExists,
                            new Dictionary<string, IFluentType>
                            {
                                ["appName"] = (FluentString)downloadItemsAlreadyAddedCombined,
                                ["count"] = (FluentNumber)downloadItemsAlreadyAdded.Count,
                                ["pluginShortName"] = (FluentString)"Unified Download Manager"
                            }), "", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void UpdateSmoothQueue(Queue<double> queue, double rawValue, int max)
        {
            queue.Enqueue(rawValue);
            if (queue.Count > max)
            {
                queue.Dequeue();
            }
        }

        private void ReportProgress()
        {
            _ = Task.Run(async () =>
            {
                TimeSpan lastStopwatchElapsed = TimeSpan.Zero;
                speedStopwatch = Stopwatch.StartNew();

                int maxSamples = 15;
                long lastNetworkBytes = Interlocked.Read(ref totalNetworkBytes);
                long lastDiskBytes = Interlocked.Read(ref totalDiskBytes);
                if (lastDiskBytes == 0)
                {
                    lastDiskBytes = Interlocked.Read(ref totalNetworkBytes);
                }

                Queue<double> netSpeedSamples = new();
                Queue<double> diskSpeedSamples = new();

                try
                {
                    while (!speedReporterCts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(900, speedReporterCts.Token);
                        var elapsed = speedStopwatch.Elapsed;
                        double dt = (elapsed - lastStopwatchElapsed).TotalSeconds;
                        if (dt <= 0)
                        {
                            continue;
                        }

                        var diskBytes = Interlocked.Read(ref totalDiskBytes);
                        var networkBytes = Interlocked.Read(ref totalNetworkBytes);

                        double initialNet = resumeInitialNetworkBytes;
                        double initialDisk = resumeInitialDiskBytes;

                        if (totalSize == 0)
                        {
                            totalSize = totalCompressedSize;
                        }

                        if (diskBytes == 0)
                        {
                            diskBytes = networkBytes;
                            initialDisk = resumeInitialNetworkBytes;
                        }

                        double rawNetSpeed = Math.Max(0, (networkBytes - lastNetworkBytes) / dt);
                        double rawDiskSpeed = Math.Max(0, (diskBytes - lastDiskBytes) / dt);

                        UpdateSmoothQueue(netSpeedSamples, rawNetSpeed, maxSamples);
                        UpdateSmoothQueue(diskSpeedSamples, rawDiskSpeed, maxSamples);

                        double smoothNetSpeed = netSpeedSamples.Average();
                        double smoothDiskSpeed = diskSpeedSamples.Average();

                        if (rawNetSpeed <= 0)
                        {
                            smoothNetSpeed = 0;
                        }

                        if (rawDiskSpeed <= 0)
                        {
                            smoothDiskSpeed = 0;
                        }

                        double avgNetSpeed = (networkBytes - initialNet) / elapsed.TotalSeconds;
                        double avgDiskSpeed = (diskBytes - initialDisk) / elapsed.TotalSeconds;

                        double speedForEta = Math.Max(1, Math.Max(avgNetSpeed, avgDiskSpeed));
                        double remaining = totalSize - diskBytes;

                        double eta = remaining / speedForEta;

                        lastStopwatchElapsed = elapsed;
                        lastNetworkBytes = networkBytes;
                        lastDiskBytes = diskBytes;

                        progress?.Report(new ProgressData
                        {
                            TotalBytes = totalSize,
                            TotalCompressedBytes = totalCompressedSize,
                            NetworkBytes = networkBytes,
                            DiskBytes = diskBytes,
                            Eta = eta,
                            DownloadSpeed = smoothNetSpeed,
                            DiskSpeed = smoothDiskSpeed,
                        });
                    }
                }
                catch
                {
                }
            }, speedReporterCts.Token);
        }

        private void DoFinalProgressReport(UnifiedDownload downloadTask, TimeSpan elapsedTs)
        {
            if (totalSize == 0)
            {
                totalSize = totalCompressedSize;
            }

            var finalNetworkBytes = Interlocked.Read(ref totalNetworkBytes);
            var finalDiskBytes = Interlocked.Read(ref totalDiskBytes);
            if (finalDiskBytes == 0)
            {
                finalDiskBytes = finalNetworkBytes;
            }

            downloadTask.downloadSizeBytes = totalCompressedSize;
            downloadTask.installSizeBytes = totalSize;
            downloadTask.downloadSpeedBytes = 0;
            downloadTask.diskWriteSpeedBytes = 0;
            downloadTask.eta = TimeSpan.FromSeconds(0);
            downloadTask.elapsed = elapsedTs;
            downloadTask.downloadedBytes = finalNetworkBytes;
            var currentPercentProgress = totalSize > 0 ? (double)finalDiskBytes / finalNetworkBytes * 100 : 0;
            downloadTask.progress = currentPercentProgress;
        }

        private async Task DownloadNonGames(
            CancellationToken token,
            BigDepot bigDepot,
            string fullInstallPath,
            int maxParallel,
            DownloadItemType downloadItemType,
            string appId = "",
            int bufferSize = 512 * 1024)
        {
            // STEP 0: Initial Setup
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, maxParallel * 2);

            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", GogDownloadApi.UserAgent);

            var gogAccountClient = new GogAccountClient();
            var tokens = new TokenResponse.TokenResponsePart();
            if (downloadItemType == DownloadItemType.Extra && await gogAccountClient.GetIsUserLoggedIn())
            {
                tokens = gogAccountClient.LoadTokens();
            }

            var downloadWorkerCount = maxParallel;
            var downloadChannel = Channel.CreateUnbounded<(string filePath, long size, string url, string hash)>(new UnboundedChannelOptions()
            {
                SingleReader = false,
                SingleWriter = false,
            });
            var jobs = new List<(string filePath, long size, string url, string hash)>();

            // Producer-consumer ioChannel
            var ioChannel = Channel
               .CreateUnbounded<(string filePath, long length, string tempFilePath, long allocatedBytes, bool isCompressed, string hash)>(
                );

            totalCompressedSize = 0;
            long initialNetworkBytesLocal = 0;
            var fileExpectedSizes = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            var tempDir = Path.Combine(fullInstallPath, ".Downloader_temp");
            if (!Directory.Exists(tempDir))
            {
                if (!CommonHelpers.IsDirectoryWritable(tempDir))
                {
                    var tempFolderName = $"{appId}_GogOss";
                    tempDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "temp",
                        tempFolderName);
                }

                Directory.CreateDirectory(tempDir);
            }

            var resumeState = new ResumeState();
            string resumeStatePath = Path.Combine(tempDir, "resume-state.json");
            resumeState.Load(resumeStatePath);

            //
            // STEP 1: JOB CREATION
            //
            foreach (var file in bigDepot.entries)
            {
                var depotFilePath = file.path.TrimStart('/', '\\');

                if (downloadItemType is DownloadItemType.Extra or DownloadItemType.Tools)
                {
                    using var headRequest = new HttpRequestMessage(HttpMethod.Head, file.v1FileInfo.url);
                    if (downloadItemType == DownloadItemType.Extra)
                    {
                        headRequest.Headers.Add("Authorization", $"Bearer {tokens.access_token}");
                    }

                    using var headResponse = await client.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, token)
                                                         .ConfigureAwait(false);
                    headResponse.EnsureSuccessStatusCode();
                    var contentDisposition = headResponse.Content.Headers.ContentDisposition;
                    var serverFileName =
                        contentDisposition?.FileNameStar ??
                        contentDisposition?.FileName;
                    if (serverFileName.IsNullOrEmpty())
                    {
                        var finalUrl = headResponse.RequestMessage.RequestUri;
                        serverFileName = Path.GetFileName(finalUrl.LocalPath);
                    }

                    if (downloadItemType is DownloadItemType.Extra && headResponse.Content.Headers.ContentLength.HasValue)
                    {
                        long contentSize = headResponse.Content.Headers.ContentLength.Value;
                        file.totalSize = contentSize;
                        totalCompressedSize += contentSize;
                    }

                    if (!string.IsNullOrWhiteSpace(serverFileName))
                    {
                        depotFilePath = serverFileName.Trim('"');
                    }
                }

                var filePath = Path.Combine(fullInstallPath, depotFilePath);
                var targetDirectory = Path.GetDirectoryName(filePath);
                if (!Directory.Exists(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                long expectedFileSize = file.totalSize;

                if (downloadItemType is not DownloadItemType.Extra)
                {
                    totalCompressedSize += expectedFileSize;
                }

                if (expectedFileSize == 0)
                {
                    if (!File.Exists(filePath) || new FileInfo(filePath).Length != 0)
                    {
                        File.WriteAllBytes(filePath, Array.Empty<byte>());
                    }

                    fileExpectedSizes.TryAdd(filePath, 0);
                    continue;
                }

                if (!resumeState.IsCompleted(filePath, file.checksum))
                {
                    jobs.Add((depotFilePath, file.totalSize, file.v1FileInfo.url, file.checksum));
                    var chunkTempPath = Path.Combine(tempDir, depotFilePath);
                    if (File.Exists(chunkTempPath))
                    {
                        initialNetworkBytesLocal += Math.Min(new FileInfo(chunkTempPath).Length, expectedFileSize);
                    }
                }
                else
                {
                    initialNetworkBytesLocal += expectedFileSize;
                }

                fileExpectedSizes.TryAdd(depotFilePath, expectedFileSize);
            }

            jobs = jobs.OrderBy(job => job.size).ToList();

            Interlocked.Exchange(ref resumeInitialNetworkBytes, initialNetworkBytesLocal);

            totalNetworkBytes = initialNetworkBytesLocal;

            ReportProgress();

            //
            // STEP 2: Producer – Downloader (Fetch and Decompress to Channel)
            //
            var downloadWorkers = Enumerable.Range(0, downloadWorkerCount)
                .Select(async workerId =>
                {
                    await foreach (var job in downloadChannel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        await DownloadFile(job).ConfigureAwait(false);
                    }
                }).ToArray();


            foreach (var downloadJob in jobs)
            {
                await downloadChannel.Writer.WriteAsync(downloadJob).ConfigureAwait(false);
            }
            downloadChannel.Writer.Complete();
            jobs = null;

            async Task DownloadFile((string filePath, long size, string url, string hash) job)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
                long allocatedBytes = 0;
                string tempFilePath = null;

                long compressedSize = job.size;

                bool isCompressed = false;
                if (downloadItemType == DownloadItemType.Overlay)
                {
                    isCompressed = true;
                }

                string effectiveFilePath = job.filePath;
                try
                {
                    long resumeStartByte = 0;
                    if (downloadItemType == DownloadItemType.Overlay && job.url.Contains(".zip"))
                    {
                        tempFilePath = Path.Combine(tempDir, job.filePath + ".zip");
                    }
                    else
                    {
                        tempFilePath = Path.Combine(tempDir, effectiveFilePath);
                    }

                    using var request = new HttpRequestMessage(HttpMethod.Get, job.url);
                    request.Headers.Add("Authorization", $"Bearer {tokens.access_token}");

                    if (File.Exists(tempFilePath))
                    {
                        resumeStartByte = new FileInfo(tempFilePath).Length;
                        if (resumeStartByte >= compressedSize)
                        {
                            await ioChannel.Writer
                                         .WriteAsync(
                                              (job.filePath, resumeStartByte, tempFilePath, 0, isCompressed,
                                               job.hash), token)
                                         .ConfigureAwait(false);
                            return;
                        }
                        else if (resumeStartByte > 0)
                        {
                            request.Headers.Range = new RangeHeaderValue(resumeStartByte, compressedSize - 1);
                        }
                    }

                    var tempFileDir = Path.GetDirectoryName(tempFilePath);
                    if (!string.IsNullOrEmpty(tempFileDir))
                    {
                        Directory.CreateDirectory(tempFileDir);
                    }

                    using var response = await client
                                              .SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                                                   token)
                                              .ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();

                    long actualFileSize = 0;
                    await RentAndUsePool(bufferSize, async buffer =>
                    {
                        using var networkStream =
                            await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        FileMode fileMode = resumeStartByte > 0 ? FileMode.Append : FileMode.Create;

                        using (var tempFs = new FileStream(tempFilePath, fileMode, FileAccess.Write,
                                   FileShare.None, bufferSize,
                                   FileOptions.Asynchronous | FileOptions.SequentialScan))
                        {
                            int bytesRead;
                            while ((bytesRead = await networkStream.ReadAsync(buffer, 0, bufferSize, token)
                                      .ConfigureAwait(false)) > 0)
                            {
                                Interlocked.Add(ref totalNetworkBytes, bytesRead);
                                await tempFs.WriteAsync(buffer, 0, bytesRead, token).ConfigureAwait(false);
                            }

                            actualFileSize = tempFs.Length;
                        }
                    }).ConfigureAwait(false);

                    await ioChannel.Writer.WriteAsync(
                                      (effectiveFilePath, actualFileSize, tempFilePath, 0, isCompressed,
                                       job.hash), token)
                                 .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (ObjectDisposedException ex) when (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Download canceled (stream closed)", ex, token);
                }
                catch (Exception ex)
                {
                    if (allocatedBytes > 0)
                    {
                        allocatedBytes = 0;
                    }

                    tempFilePath = null;
                    throw new Exception($"Failed to download file {effectiveFilePath}.", ex);
                }
            }

            //
            // STEP 3: Consumer – Writer (Decompress and write to final file)
            //
            int ioWorkerCount = Math.Min(maxParallel, Environment.ProcessorCount * 2);
            var ioWorkers = Enumerable.Range(0, ioWorkerCount)
                                      .Select(_ => Task.Run(async () =>
                                       {
                                           await RentAndUsePool(bufferSize, async consumerBuffer =>
                                               {
                                                   while (await ioChannel.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                                                   {
                                                       while (ioChannel.Reader.TryRead(out var item))
                                                       {
                                                           token.ThrowIfCancellationRequested();
                                                           try
                                                           {
                                                               var finalPath = Path.Combine(fullInstallPath, item.filePath);
                                                               if (item.isCompressed)
                                                               {
                                                                   var tempExtractedPath = Path.Combine(tempDir, item.filePath);
                                                                   Directory.CreateDirectory(Path.GetDirectoryName(tempExtractedPath));
                                                                   using (var outFs = new FileStream(tempExtractedPath, FileMode.Create,
                                                                              FileAccess.Write, FileShare.None,
                                                                              bufferSize, FileOptions.Asynchronous))
                                                                   {
                                                                       using Stream sourceStream = new FileStream(item.tempFilePath!,
                                                                           FileMode.Open,
                                                                           FileAccess.Read, FileShare.Read, bufferSize,
                                                                           FileOptions.SequentialScan);
                                                                       using (var zip = new ZipArchive(sourceStream, ZipArchiveMode.Read))
                                                                       {
                                                                           var entry = zip.Entries.FirstOrDefault(e => !string.IsNullOrEmpty(e.Name));
                                                                           if (entry != null)
                                                                           {
                                                                               using (var entryStream = entry.Open())
                                                                               {
                                                                                   await entryStream.CopyToAsync(outFs, bufferSize, token)
                                                                                      .ConfigureAwait(false);
                                                                               }
                                                                           }
                                                                       }
                                                                   }

                                                                   try
                                                                   {
                                                                       if (File.Exists(item.tempFilePath))
                                                                       {
                                                                           File.Delete(item.tempFilePath);
                                                                       }
                                                                   }
                                                                   catch (Exception ex)
                                                                   {
                                                                       logger.Warn(ex,
                                                                           $"Couldn't delete original zip file {item.tempFilePath} after extraction.");
                                                                   }

                                                                   item.tempFilePath = tempExtractedPath;
                                                               }

                                                               if (!CommonHelpers.IsDirectoryWritable(
                                                                       Path.GetFileName(Path.GetDirectoryName(finalPath))))
                                                               {
                                                                   var roboCopyArgs = new List<string>
                                                                   {
                                                                       Path.GetDirectoryName(item.tempFilePath),
                                                                       Path.GetDirectoryName(finalPath),
                                                                       Path.GetFileName(item.tempFilePath),
                                                                       "/R:3",
                                                                       "/COPYALL"
                                                                   };
                                                                   var roboCopyCmd = Cli.Wrap("robocopy")
                                                                                        .WithArguments(roboCopyArgs);
                                                                   var proc = ProcessStarter.StartProcess("robocopy", roboCopyCmd.Arguments,
                                                                       true);
                                                                   proc.WaitForExit();
                                                               }
                                                               else
                                                               {
                                                                   using var sourceStream = new FileStream(item.tempFilePath!,
                                                                       FileMode.Open, FileAccess.Read,
                                                                       FileShare.Read, bufferSize, FileOptions.SequentialScan);
                                                                   using (var outFs = new FileStream(finalPath, FileMode.Create,
                                                                              FileAccess.Write, FileShare.None,
                                                                              bufferSize, FileOptions.Asynchronous))
                                                                   {
                                                                       int bytesRead;
                                                                       long totalWritten = 0;
                                                                       while ((bytesRead = await sourceStream
                                                                                 .ReadAsync(consumerBuffer, 0, consumerBuffer.Length, token)
                                                                                 .ConfigureAwait(false)) > 0)
                                                                       {
                                                                           await outFs.WriteAsync(consumerBuffer, 0, bytesRead, token)
                                                                                      .ConfigureAwait(false);
                                                                           totalWritten += bytesRead;
                                                                       }

                                                                       if (!item.isCompressed &&
                                                                           fileExpectedSizes.TryGetValue(item.filePath,
                                                                               out long expectedSize) && outFs.Length != expectedSize)
                                                                       {
                                                                           totalWritten -= outFs.Length;
                                                                           outFs.SetLength(0);
                                                                           sourceStream.SetLength(0);
                                                                           throw new Exception($"File {item.filePath} has invalid size.");
                                                                       }

                                                                       resumeState.MarkCompleted(finalPath, item.hash);
                                                                   }
                                                               }

                                                               if (File.Exists(item.tempFilePath))
                                                               {
                                                                   try
                                                                   {
                                                                       File.Delete(item.tempFilePath);
                                                                   }
                                                                   catch (Exception ex)
                                                                   {
                                                                       logger.Warn(ex, $"Couldn't delete temp file {item.tempFilePath}.");
                                                                   }
                                                               }
                                                           }
                                                           catch (OperationCanceledException)
                                                           {
                                                               throw;
                                                           }
                                                           catch (Exception ex)
                                                           {
                                                               logger.Error(ex, $"Error occurred during writing to file {item.filePath}.");
                                                               throw;
                                                           }
                                                       }
                                                   }
                                               })
                                              .ConfigureAwait(false);
                                       }, token))
                                      .ToList();


            try
            {
                await Task.WhenAll(downloadWorkers).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ioChannel.Writer.TryComplete();
                throw;
            }
            finally
            {
                ioChannel.Writer.TryComplete();
                try
                {
                    await Task.WhenAll(ioWorkers).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }

                try
                {
                    resumeState.Save(resumeStatePath);
                }
                catch (Exception)
                {
                }
            }

            token.ThrowIfCancellationRequested();

            //
            // STEP 4: Cleanup
            //
            try
            {
                if (Directory.Exists(tempDir))
                {
                    if (!token.IsCancellationRequested)
                    {
                        try
                        {
                            Directory.Delete(tempDir, true);
                        }
                        catch (Exception ex)
                        {
                            logger.Warn(ex, $"Failed to recursively delete temporary directory {tempDir} after successful download.");
                        }
                    }
                    else
                    {
                        logger.Info($"Download was canceled. Retaining temporary directory: {tempDir} for resume.");
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "An error occurred during final cleanup.");
            }
        }

        private async Task DownloadGamesAndDepends(
            CancellationToken token,
            BigDepot bigDepot,
            string fullInstallPath,
            GogSecureLinks allSecureLinks,
            int maxParallel,
            int bufferSize = 512 * 1024,
            ObservableCollection<string> cdnOrder = default)
        {
            // STEP 0: Initial Setup
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, maxParallel * 2);
            var secureLinks = allSecureLinks.mainSecureLinks;
            var dependencyLinks = allSecureLinks.inGameDependsSecureLinks;
            var patchesLinks = allSecureLinks.patchSecureLinks;

            client.DefaultRequestHeaders.Clear();
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", GogDownloadApi.UserAgent);

            var downloadWorkerCount = maxParallel;
            var patchesWorkerCount = Math.Min(maxParallel, Environment.ProcessorCount);
            const string sfcContainerBaseName = "smallFilesContainer";
            const string chunkTempBaseName = "temp_chunk_";
            var sfcFilePathsByHash = new ConcurrentDictionary<string, string>();
            var sfcExtractionJobs = new ConcurrentDictionary<string, List<(string filePath, GogDepot.sfcRef sfcRef)>>();

            var sfcFiles = new List<BigDepot.Entry>();

            var sfcHashesToDownload = new HashSet<string>();

            var downloadJobs = new List<GamesDownloadJob>();

            var downloadChannel = Channel.CreateUnbounded<GamesDownloadJob>(new UnboundedChannelOptions()
            {
                SingleReader = false,
                SingleWriter = false,
            });

            totalSize = 0;
            totalCompressedSize = 0;
            long initialDiskBytesLocal = 0;
            long initialNetworkBytesLocal = 0;

            var tempDir = Path.Combine(fullInstallPath, ".Downloader_temp");
            if (!Directory.Exists(tempDir))
            {
                Directory.CreateDirectory(tempDir);
            }

            var resumeState = new ResumeState();
            string resumeStatePath = Path.Combine(tempDir, "resume-state.json");
            resumeState.Load(resumeStatePath);

            //
            // STEP 1.1 / 1.2 / 1.3 - Create jobs
            //

            // --- V1 and V2 logic
            bool shouldDownloadSfc = false;
            if (bigDepot.entries.Any())
            {
                //
                // STEP 1.1: SFC Files Separation and Filtering (V2 only)
                //
                var sfcItemsToCheck = bigDepot.entries.Where(d => d.sfcRef is { size: > 0 }).ToList();
                foreach (var depotItem in sfcItemsToCheck)
                {
                    depotItem.path = depotItem.path;
                    string fullSmallFilePath = Path.Combine(fullInstallPath, depotItem.path);
                    if (depotItem.flags?.Count > 0 && depotItem.flags.Contains("support"))
                    {
                        fullSmallFilePath = Path.Combine(fullInstallPath, "gog-support", depotItem.productId, depotItem.path);
                    }

                    string depotHash = depotItem.sfcRef.depotHash;

                    if (!File.Exists(fullSmallFilePath) || new FileInfo(fullSmallFilePath).Length != depotItem.sfcRef.size)
                    {
                        sfcHashesToDownload.Add(depotHash);

                        sfcExtractionJobs.GetOrAdd(depotHash, new List<(string filePath, GogDepot.sfcRef sfcRef)>())
                                         .Add((fullSmallFilePath, depotItem.sfcRef));

                        Directory.CreateDirectory(Path.GetDirectoryName(fullSmallFilePath)!);
                    }
                    else
                    {
                        initialDiskBytesLocal += depotItem.sfcRef.size;
                    }
                }

                shouldDownloadSfc = sfcHashesToDownload.Any();

                //
                // STEP 1.2: SFC Container Initialization
                //
                if (shouldDownloadSfc)
                {
                    DepotFileType depotFileType = DepotFileType.Game;
                    foreach (var sfc in bigDepot.sfcContainers.Where(sfc => sfcHashesToDownload.Contains(sfc.depotHash)))
                    {
                        string depotHash = sfc.depotHash;
                        List<BigDepot.Chunk> chunks = sfc.chunks;

                        string sfcFilePath = Path.Combine(tempDir, $"{sfcContainerBaseName}_{depotHash}.bin");
                        sfcFilePathsByHash.TryAdd(depotHash, sfcFilePath);

                        long sfcTotalDecSize = sfc.totalSize;

                        long currentSfcSize = File.Exists(sfcFilePath) ? new FileInfo(sfcFilePath).Length : 0;

                        long sfcPos = 0;
                        bool foundFirstIncompleteChunk = false;

                        foreach (var chunk in chunks)
                        {
                            long chunkSize = chunk.size;
                            long compressedSize = chunk.compressedSize;

                            totalSize += chunkSize;
                            totalCompressedSize += compressedSize;

                            if (foundFirstIncompleteChunk)
                            {
                                if (!resumeState.IsCompleted(sfcFilePath, chunk.compressedChecksum))
                                {
                                    downloadJobs.Add(new GamesDownloadJob(sfcFilePath, sfcPos, chunk, depotFileType, sfc.productId, 2, sfcTotalDecSize, chunks.Count, ""));
                                }
                            }
                            else if (sfcPos + chunkSize <= currentSfcSize)
                            {
                                initialDiskBytesLocal += chunkSize;
                                initialNetworkBytesLocal += compressedSize;
                            }
                            else
                            {
                                if (!resumeState.IsCompleted(sfcFilePath, chunk.compressedChecksum))
                                {
                                    downloadJobs.Add(new GamesDownloadJob(sfcFilePath, sfcPos, chunk, depotFileType, sfc.productId, 2, sfcTotalDecSize, chunks.Count, ""));
                                }
                                else
                                {
                                    initialDiskBytesLocal += chunkSize;
                                    initialNetworkBytesLocal += compressedSize;
                                }

                                foundFirstIncompleteChunk = true;
                            }

                            sfcPos += chunkSize;
                        }
                    }
                }

                //
                // STEP 1.3: Job creatiom
                //
                foreach (var entry in bigDepot.entries)
                {
                    var depotFilePath = entry.path;
                    var filePath = "";
                    DepotFileType depotFileType = DepotFileType.Game;
                    if (entry.type == BigDepot.EntryType.Patch)
                    {
                        string md5part = entry.checksum ?? Guid.NewGuid().ToString();
                        string patchFileName = $"{md5part}.patch";
                        filePath = Path.Combine(tempDir, patchFileName);
                    }
                    else
                    {
                        if (entry.flags?.Count > 0 && entry.flags.Contains("support"))
                        {
                            if (entry.chunks?.Count > 0)
                            {
                                filePath = Path.Combine(fullInstallPath, "gog-support", entry.productId, entry.path);
                            }
                            else
                            {
                                filePath = Path.Combine(fullInstallPath, "gog-support", depotFilePath);
                            }
                        }
                        else if (filePath.Contains("__redist"))
                        {
                            filePath = Path.Combine(GogOss.DependenciesInstallationPath, depotFilePath);
                        }
                        else if (!entry.redistTargetDir.IsNullOrEmpty())
                        {
                            filePath = Path.Combine(fullInstallPath, depotFilePath);
                            depotFileType = DepotFileType.Redist;
                        }
                        else
                        {
                            filePath = Path.Combine(fullInstallPath, depotFilePath);
                        }
                    }

                    if (entry.type == BigDepot.EntryType.Patch)
                    {
                        depotFileType = DepotFileType.Patch;
                    }

                    var targetDirectory = Path.GetDirectoryName(filePath);
                    if (entry.type == BigDepot.EntryType.Directory)
                    {
                        targetDirectory = filePath;
                    }

                    Directory.CreateDirectory(targetDirectory);

                    if (entry.type == BigDepot.EntryType.Directory)
                    {
                        continue;
                    }

                    long expectedFileSize = 0;
                    if (entry.sfcRef != null && shouldDownloadSfc)
                    {
                        expectedFileSize = entry.sfcRef.size;
                    }
                    else if (entry.chunks != null)
                    {
                        expectedFileSize = entry.chunks.Sum(c => c.size);
                    }
                    else
                    {
                        expectedFileSize = entry.totalSize;
                    }

                    if (expectedFileSize == 0)
                    {
                        if (!File.Exists(filePath) || new FileInfo(filePath).Length != 0)
                        {
                            File.WriteAllBytes(filePath, Array.Empty<byte>());
                        }
                        continue;
                    }

                    long expectedFileCompressedSize = 0;
                    if (entry.sfcRef != null && shouldDownloadSfc)
                    {
                        expectedFileCompressedSize = 0;
                    }
                    else if (entry.chunks != null)
                    {
                        expectedFileCompressedSize = entry.chunks.Sum(c => c.compressedSize);
                    }
                    else
                    {
                        expectedFileCompressedSize = entry.totalCompressedSize;
                    }

                    totalSize += expectedFileSize;

                    if (entry.sfcRef == null || !shouldDownloadSfc)
                    {
                        totalCompressedSize += expectedFileCompressedSize;
                    }

                    var chunksCount = 1;
                    if (entry.chunks?.Count > 0)
                    {
                        chunksCount = entry.chunks.Count;
                    }

                    long currentFileSize = File.Exists(filePath) ? new FileInfo(filePath).Length : 0;
                    long pos = 0;
                    bool foundFirstIncompleteChunk = false;

                    if (File.Exists(filePath))
                    {
                        if (currentFileSize > expectedFileSize)
                        {
                            File.Delete(filePath);
                        }
                    }

                    if (entry.sfcRef == null || !shouldDownloadSfc)
                    {
                        if (entry.chunks != null)
                        {
                            foreach (var chunk in entry.chunks)
                            {
                                long chunkSize = chunk.size;
                                long compressedSize = chunk.compressedSize;

                                if (foundFirstIncompleteChunk)
                                {
                                    if (!resumeState.IsCompleted(filePath, chunk.compressedChecksum))
                                    {
                                        downloadJobs.Add(new GamesDownloadJob(
                                            filePath, pos, chunk, depotFileType, entry.productId, 2, expectedFileSize, chunksCount, ""));
                                    }
                                    else
                                    {
                                        initialDiskBytesLocal += chunkSize;
                                        initialNetworkBytesLocal += compressedSize;
                                    }
                                }
                                else if (pos + chunkSize <= currentFileSize)
                                {
                                    initialDiskBytesLocal += chunkSize;
                                    initialNetworkBytesLocal += compressedSize;
                                }
                                else
                                {
                                    if (!resumeState.IsCompleted(filePath, chunk.compressedChecksum))
                                    {
                                        downloadJobs.Add(new GamesDownloadJob(
                                            filePath, pos, chunk, depotFileType, entry.productId, 2, expectedFileSize, chunksCount, ""));
                                    }
                                    else
                                    {
                                        initialDiskBytesLocal += chunkSize;
                                        initialNetworkBytesLocal += compressedSize;
                                    }

                                    foundFirstIncompleteChunk = true;
                                }

                                pos += chunkSize;

                                string chunkTempPath = Path.Combine(tempDir, $"{chunkTempBaseName}{chunk.compressedChecksum}");
                                if (File.Exists(chunkTempPath))
                                {
                                    initialNetworkBytesLocal += Math.Min(new FileInfo(chunkTempPath).Length, compressedSize);
                                }
                            }
                        }
                    }

                    if (entry.chunks == null || entry.chunks.Count == 0)
                    {
                        var v1Chunk = new BigDepot.Chunk
                        {
                            size = expectedFileSize,
                            compressedSize = expectedFileSize,
                            compressedChecksum = entry.checksum,
                        };
                        if (currentFileSize != expectedFileSize && !resumeState.IsCompleted(filePath, v1Chunk.compressedChecksum))
                        {
                            downloadJobs.Add(new GamesDownloadJob(filePath, entry.v1FileInfo.offset, v1Chunk, depotFileType, entry.productId, 1, expectedFileSize, 1, entry.v1FileInfo.url));
                        }
                        else
                        {
                            initialDiskBytesLocal += expectedFileSize;
                            initialNetworkBytesLocal += expectedFileSize;
                        }
                    }
                }
            }

            downloadJobs = downloadJobs.OrderBy(job => job.offset).ToList();

            Interlocked.Exchange(ref resumeInitialDiskBytes, initialDiskBytesLocal);
            Interlocked.Exchange(ref resumeInitialNetworkBytes, initialNetworkBytesLocal);

            totalNetworkBytes = initialNetworkBytesLocal;
            totalDiskBytes = initialDiskBytesLocal;

            // Report speed
            ReportProgress();

            // STEP 2: Producer – Downloader (Fetch and Decompress to Channel)
            //
            var downloadWorkers = Enumerable.Range(0, downloadWorkerCount)
                .Select(async workerId =>
                {
                    await foreach (var job in downloadChannel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                    {
                        await DownloadChunk(job).ConfigureAwait(false);
                    }
                }).ToArray();


            await Task.Run(async () =>
            {
                foreach (var downloadJob in downloadJobs)
                {
                    var preallocFile = downloadJob.filePath + ".download";
                    if (!File.Exists(preallocFile))
                    {
                        using var fs = new FileStream(preallocFile, FileMode.Create, FileAccess.Write, FileShare.None);
                        fs.SetLength(downloadJob.fileSize);
                    }
                    await downloadChannel.Writer.WriteAsync(downloadJob).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
            downloadChannel.Writer.Complete();
            downloadJobs = null;


            async Task DownloadChunk(GamesDownloadJob job)
            {
                var chunk = job.chunk;

                string chunkTempPath = Path.Combine(tempDir, $"{chunkTempBaseName}{chunk.compressedChecksum}");

                try
                {
                    long compressedSize = chunk.compressedSize;

                    bool isV1 = job.manifestVersion == 1;

                    bool isCompressed = !isV1 || job.depotFileType == DepotFileType.Redist;

                    var currentSecureLinksDict = new Dictionary<string, List<GogSecureLinks.FinalUrl>>();

                    if (job.depotFileType == DepotFileType.Patch)
                    {
                        currentSecureLinksDict = patchesLinks;
                    }
                    else if (job.depotFileType == DepotFileType.Redist)
                    {
                        currentSecureLinksDict = dependencyLinks;
                    }
                    else
                    {
                        currentSecureLinksDict = secureLinks;
                    }

                    var productId = job.productId;
                    if (job.depotFileType == DepotFileType.Redist)
                    {
                        productId = "redist_v2";
                    }

                    var currentSecureLinks = currentSecureLinksDict[productId];
                    var availableCdns = new List<GogSecureLinks.FinalUrl>(currentSecureLinks);

                    if (cdnOrder?.Count > 0)
                    {
                        var cdnOrderDict = cdnOrder.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i);
                        availableCdns = availableCdns
                                       .OrderBy(a => cdnOrderDict.TryGetValue(a.endpoint_name, out var i) ?
                                            i :
                                            int.MaxValue)
                                       .ToList();
                    }

                    foreach (var currentSecureLink in availableCdns)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            string url;
                            if (isV1 && job.depotFileType != DepotFileType.Redist)
                            {
                                url = currentSecureLink.formatted_url.Replace("{GALAXY_PATH}",
                                    Path.GetFileName(job.url));
                            }
                            else
                            {
                                url = currentSecureLink.formatted_url.Replace("{GALAXY_PATH}",
                                    gogDownloadApi.GetGalaxyPath(chunk.compressedChecksum));
                            }

                            using var request = new HttpRequestMessage(HttpMethod.Get, url);

                            if (isV1)
                            {
                                long start = job.offset;
                                long end = job.offset + job.chunk.size - 1;
                                request.Headers.Range = new RangeHeaderValue(start, end);
                            }

                            bool isSfcContainer = job.filePath.Contains(sfcContainerBaseName) && job.filePath.StartsWith(tempDir) && job.manifestVersion == 2;
                            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                               token).ConfigureAwait(false);
                            response.EnsureSuccessStatusCode();

                            using (var networkStream = await response.Content.ReadAsStreamAsync()
                                                                            .ConfigureAwait(false))
                            {
                                await RentAndUsePool(bufferSize, async buffer =>
                                {
                                    using (var countingStream = new CountingStream(networkStream, bytes =>
                                    {
                                        Interlocked.Add(ref totalNetworkBytes, bytes);
                                    }))
                                    using (Stream inputStream = isCompressed ? new ZInputStream(countingStream) : countingStream)
                                    {
                                        token.ThrowIfCancellationRequested();

                                        using (var outFs = new FileStream(job.filePath + ".download", FileMode.Open,
                                            FileAccess.Write, FileShare.ReadWrite,
                                            bufferSize, FileOptions.Asynchronous | FileOptions.RandomAccess))
                                        {
                                            if (job.manifestVersion == 1)
                                            {
                                                outFs.Seek(0, SeekOrigin.Begin);
                                            }
                                            else
                                            {
                                                outFs.Seek(job.offset, SeekOrigin.Begin);
                                            }
                                            int bufferLength = buffer.Length;
                                            int bytesRead;
                                            while ((bytesRead = await inputStream
                                                      .ReadAsync(buffer, 0, bufferLength, token)
                                                      .ConfigureAwait(false)) > 0)
                                            {
                                                if (!isSfcContainer && job.depotFileType != DepotFileType.Patch)
                                                {
                                                    Interlocked.Add(ref totalDiskBytes, bytesRead);
                                                }
                                                await outFs.WriteAsync(buffer, 0, bytesRead, token)
                                                            .ConfigureAwait(false);
                                            }
                                        }

                                    }
                                    resumeState.MarkCompleted(job.filePath, chunk.compressedChecksum);

                                }).ConfigureAwait(false);
                                if (job.totalChunks == resumeState.State.Files[job.filePath].Values.Count)
                                {
                                    File.Move($"{job.filePath}.download", job.filePath);

                                    // SFC File Extraction
                                    if (isSfcContainer && job.fileSize == new FileInfo(job.filePath).Length)
                                    {
                                        var sfcDepot = Path.GetFileName(job.filePath).Replace($"{sfcContainerBaseName}_", "").Replace(".bin", "");
                                        var matchingSfcJobs = sfcExtractionJobs.Where(kvp => kvp.Key == sfcDepot);

                                        using (var inFs = new FileStream(job.filePath, FileMode.Open,
                                                              FileAccess.Read, FileShare.None, bufferSize,
                                                              FileOptions.SequentialScan))
                                        {
                                            foreach (var matchingSfcJob in matchingSfcJobs)
                                            {
                                                foreach (var sfcFile in matchingSfcJob.Value)
                                                {
                                                    var sfcRef = sfcFile.sfcRef;
                                                    using (var outFs = new FileStream(sfcFile.filePath, FileMode.Create,
                                                        FileAccess.Write, FileShare.None, bufferSize,
                                                        FileOptions.Asynchronous))
                                                    {
                                                        inFs.Seek(sfcRef.offset, SeekOrigin.Begin);

                                                        long expectedSize = (long)sfcRef.size;
                                                        long remaining = expectedSize;

                                                        await RentAndUsePool(bufferSize, async consumerBuffer =>
                                                        {
                                                            while (remaining > 0)
                                                            {
                                                                int read = await inFs.ReadAsync(consumerBuffer, 0,
                                                                        (int)Math.Min(remaining,
                                                                            consumerBuffer.Length),
                                                                        token)
                                                                   .ConfigureAwait(false);

                                                                if (read == 0)
                                                                {
                                                                    throw new EndOfStreamException(
                                                                        "Unexpected end of container file: Premature EOF encountered.");
                                                                }

                                                                await outFs.WriteAsync(consumerBuffer, 0, read, token)
                                                                   .ConfigureAwait(false);

                                                                Interlocked.Add(ref totalDiskBytes, read);
                                                                remaining -= read;
                                                            }
                                                        })
                                                           .ConfigureAwait(false);
                                                    }
                                                }
                                            }
                                        }
                                        File.Delete(job.filePath);
                                    }
                                }
                                return;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (ObjectDisposedException ex) when (token.IsCancellationRequested)
                        {
                            throw new OperationCanceledException("Download canceled (stream closed)", ex, token);
                        }
                        catch (Exception ex)
                        {
                            if (token.IsCancellationRequested)
                            {
                                return;
                            }

                            logger.Warn(ex,
                                $"Download failed for chunk {job.chunk.compressedChecksum} using {currentSecureLink.endpoint_name} CDN. Trying next CDN...");
                        }
                    }

                    throw new Exception(
                        $"Failed to download chunk {job.chunk.compressedChecksum} of file {job.filePath} after trying all available CDNs.");
                }
                catch (Exception)
                {
                    throw;
                }
            }

            try
            {
                await Task.WhenAll(downloadWorkers).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            finally
            {
                try
                {
                    resumeState.Save(resumeStatePath);
                }
                catch (Exception)
                {
                }
            }

            // STEP 3: Patching
            var allItems = bigDepot.entries.ToList();
            if (allItems is { Count: > 0 })
            {
                var depotDiffItems = allItems.Where(i => i.type == BigDepot.EntryType.Patch).ToList();
                if (depotDiffItems is { Count: > 0 })
                {
                    logger.Info(
                        $"Found {depotDiffItems.Count} patches to apply concurrently (max {patchesWorkerCount} at a time).");
                    var targetFileSemaphores = new ConcurrentDictionary<string, SemaphoreSlim>();

                    var patchesChannel = Channel.CreateUnbounded<BigDepot.Entry>(new UnboundedChannelOptions()
                    {
                        SingleReader = false,
                        SingleWriter = false,
                    });

                    foreach (var diff in depotDiffItems)
                    {
                        token.ThrowIfCancellationRequested();
                        var expectedPatchSize = diff.chunks.Sum(c => (long)c.size);
                        totalSize -= expectedPatchSize;
                        totalSize += (long)diff.patchInfo.target.size;
                        await patchesChannel.Writer.WriteAsync(diff).ConfigureAwait(false);
                    }
                    patchesChannel.Writer.Complete();

                    var patchesWorkers = Enumerable.Range(0, patchesWorkerCount)
                    .Select(async workerId =>
                    {
                        await foreach (var diff in patchesChannel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                        {
                            token.ThrowIfCancellationRequested();
                            string sourceRel = diff.patchInfo.source.path ?? "";
                            string targetRel = diff.patchInfo.target.path ?? diff.path ?? sourceRel;

                            string sourcePath = Path.Combine(fullInstallPath, sourceRel.TrimStart('\\', '/'));
                            string finalTargetPath = Path.Combine(fullInstallPath, targetRel.TrimStart('\\', '/'));

                            var targetLock = targetFileSemaphores.GetOrAdd(finalTargetPath, _ => new SemaphoreSlim(1, 1));

                            string patchedTempPath = "";

                            await targetLock.WaitAsync(token).ConfigureAwait(false);

                            try
                            {
                                string md5part = diff.checksum ?? Guid.NewGuid().ToString();
                                string deltaTempPath = Path.Combine(tempDir, $"{md5part}.patch");

                                if (!File.Exists(deltaTempPath))
                                {
                                    throw new FileNotFoundException($"Expected delta not found in temp: {deltaTempPath}");
                                }

                                var expectedPatchSize = diff.chunks.Sum(c => (long)c.size);
                                if (new FileInfo(deltaTempPath).Length != expectedPatchSize)
                                {
                                    File.Delete(deltaTempPath);
                                    throw new Exception($"{deltaTempPath} patch file hasn't expected size, so it was removed. Please restart downloading.");
                                }

                                if (!File.Exists(sourcePath))
                                {
                                    throw new FileNotFoundException(
                                        $"Source file required for DepotDiff patch not found: {sourcePath}");
                                }

                                patchedTempPath = Path.Combine(tempDir, Guid.NewGuid() + ".patched");

                                try
                                {
                                    ulong previousWritten = 0;

                                    VcdiffPatch.ProgressCallback patchCallback = (writtenBytes, totalBytes) =>
                                    {
                                        ulong delta = writtenBytes - previousWritten;
                                        previousWritten = writtenBytes;
                                        Interlocked.Add(ref totalDiskBytes, (long)delta);
                                    };

                                    var patchingResult = VcdiffPatch.start_patching(sourcePath, deltaTempPath, patchedTempPath,
                                        (UIntPtr)(64 * 1024 * 1024), patchCallback);
                                    if (patchingResult != 0)
                                    {
                                        throw new Exception(
                                            $"Failed to apply xdelta3 patch for delta '{deltaTempPath}'. Error code: {patchingResult}.");
                                    }

                                    if (File.Exists(patchedTempPath))
                                    {
                                        Directory.CreateDirectory(Path.GetDirectoryName(finalTargetPath) ?? fullInstallPath);
                                        if (File.Exists(finalTargetPath))
                                        {
                                            await Helpers.WaitForFileRelease(finalTargetPath);
                                            File.Delete(finalTargetPath);
                                        }
                                        await Helpers.WaitForFileRelease(patchedTempPath);
                                        File.Move(patchedTempPath, finalTargetPath);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    logger.Error(ex, $"Failed to apply xdelta3 patch for delta '{deltaTempPath}'.");
                                    throw;
                                }
                            }
                            finally
                            {
                                try
                                {
                                    if (File.Exists(patchedTempPath))
                                    {
                                        File.Delete(patchedTempPath);
                                    }
                                }
                                catch
                                {
                                }
                                targetLock.Release();
                            }
                        }
                    }).ToArray();

                    try
                    {
                        await Task.WhenAll(patchesWorkers).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    finally
                    {
                        foreach (var s in targetFileSemaphores.Values)
                        {
                            try
                            {
                                s.Dispose();
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }

            token.ThrowIfCancellationRequested();


            //
            // STEP 4: Cleanup
            //
            try
            {
                if (Directory.Exists(tempDir))
                {
                    if (!token.IsCancellationRequested)
                    {
                        try
                        {
                            Directory.Delete(tempDir, true);
                        }
                        catch (Exception ex)
                        {
                            logger.Warn(ex, $"Failed to recursively delete temporary directory {tempDir} after successful download.");
                        }
                    }
                    else
                    {
                        logger.Info($"Download was canceled. Retaining temporary directory: {tempDir} for resume.");
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "An error occurred during final cleanup.");
            }
        }

        public async Task StartDownload(UnifiedDownload downloadTask)
        {
            UnifiedDownloadManagerApi unifiedDownloadManagerApi = new();
            var matchingPluginTask =
                GogOssLibrary.Instance.pluginDownloadData.downloads.FirstOrDefault(t => t.gameID == downloadTask.gameID);
            var wantedUnifiedTask = unifiedDownloadManagerApi.GetTask(downloadTask.gameID, GogOssLibrary.Instance.Id.ToString());
            var userCancelCTS = downloadTask.gracefulCts;
            var linkedCTS = CancellationTokenSource.CreateLinkedTokenSource(
                downloadTask.forcefulCts.Token,
                userCancelCTS.Token
            );

            var sw = Stopwatch.StartNew();
            var gameTitle = downloadTask.name;
            downloadTask.activity = $"{LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteLoadingLabel)}";
            downloadTask.status = UnifiedDownloadStatus.Running;

            var tempReporterCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCTS.Token);
            var tempReporter = Task.Run(async () =>
            {
                while (!tempReporterCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(500, tempReporterCts.Token);
                        if (!tempReporterCts.Token.IsCancellationRequested)
                        {
                            _ = Application.Current.Dispatcher?.BeginInvoke((Action)(() => { downloadTask.elapsed = sw.Elapsed; }));
                        }
                    }
                    catch (TaskCanceledException)
                    {
                        break;
                    }
                }
            }, tempReporterCts.Token);

            var settings = GogOssLibrary.GetSettings();
            var gameID = downloadTask.gameID;
            var downloadProperties = matchingPluginTask.downloadProperties;

            var allSecureLinks = new GogSecureLinks
            {
                mainSecureLinks = new(),
                inGameDependsSecureLinks = new()
            };

            if (matchingPluginTask.downloadItemType == DownloadItemType.Game ||
                matchingPluginTask.downloadItemType == DownloadItemType.Dependency)
            {
                allSecureLinks.mainSecureLinks = await gogDownloadApi.GetSecureLinksForAllProducts(matchingPluginTask);
            }

            var bigDepot = await GogOss.CreateNewBigDepot(matchingPluginTask);
            var dependFoundInDepot = bigDepot.entries.FirstOrDefault(i => !i.redistTargetDir.IsNullOrEmpty());
            if (dependFoundInDepot != null)
            {
                var dependData = new DownloadManagerData.Download
                {
                    gameID = "redist_v2",
                    downloadItemType = DownloadItemType.Dependency,
                    downloadProperties = new DownloadProperties
                    {
                        os = matchingPluginTask.downloadProperties.os,
                    }
                };
                var dependsSecureLinks = await gogDownloadApi.GetSecureLinks(dependData);
                if (allSecureLinks.inGameDependsSecureLinks.Count == 0)
                {
                    if (dependsSecureLinks.Count > 0)
                    {
                        if (!allSecureLinks.inGameDependsSecureLinks.ContainsKey("redist_v2"))
                        {
                            allSecureLinks.inGameDependsSecureLinks.Add("redist_v2", dependsSecureLinks);
                        }
                    }
                }
            }

            var originalDepotJson = Serialization.ToJson(bigDepot);

            bool foundPatch = false;
            Dictionary<string, GogDepot.Depot> patchesDepots = new();
            if (matchingPluginTask.downloadProperties.downloadAction != DownloadAction.Install &&
                matchingPluginTask.downloadItemType == DownloadItemType.Game && VcdiffPatch.CanLoad())
            {
                var metaManifest = await gogDownloadApi.GetGameMetaManifest(matchingPluginTask);
                var installedAppList = GogOssLibrary.GetInstalledAppList();
                if (installedAppList.ContainsKey(gameID))
                {
                    var oldBuild = installedAppList[gameID].build_id;
                    var newBuild = matchingPluginTask.downloadProperties.buildId;
                    if (oldBuild != newBuild)
                    {
                        var patchManifest = await gogDownloadApi.GetGogPatchMetaManifest(gameID, oldBuild, newBuild);
                        if (!patchManifest.errorDisplayed)
                        {
                            foundPatch = true;
                            var productIds = new List<string> { matchingPluginTask.gameID };
                            if (matchingPluginTask.downloadProperties.extraContent is { Count: > 0 })
                            {
                                productIds.AddRange(matchingPluginTask.downloadProperties.extraContent);
                            }

                            var chosenlanguage = matchingPluginTask.downloadProperties.language;
                            if (string.IsNullOrEmpty(chosenlanguage))
                            {
                                chosenlanguage = patchManifest.languages.FirstOrDefault();
                            }

                            foreach (var depot in patchManifest.depots)
                            {
                                if (depot.languages.Count == 0 || depot.languages.Contains(chosenlanguage) || depot.languages.Contains("*"))
                                {
                                    if (productIds.Contains(depot.productId))
                                    {
                                        var depotManifest = await gogDownloadApi.GetDepotInfo(depot.manifest, matchingPluginTask,
                                            metaManifest.version,
                                            true);
                                        if (depotManifest.depot.items.Count > 0)
                                        {
                                            foreach (var depotItem in depotManifest.depot.items)
                                            {
                                                var searchedItem = bigDepot.entries.FirstOrDefault(i => i.path == depotItem.path_target);
                                                if (searchedItem != null)
                                                {
                                                    long targetSize = 0;
                                                    foreach (var chunk in searchedItem.chunks)
                                                    {
                                                        targetSize += chunk.size;
                                                    }
                                                    var entry = GogOss.CreateBigDepotEntry(depotItem, depot.manifest, depot.productId, targetSize);
                                                    if (File.Exists(RelativePath.Get(wantedUnifiedTask.fullInstallPath, entry.patchInfo.source.path)))
                                                    {
                                                        bigDepot.entries.Add(entry);
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (foundPatch)
            {
                allSecureLinks.patchSecureLinks = await gogDownloadApi.GetSecureLinksForAllProducts(matchingPluginTask, true);
            }

            long lastNetworkBytes = Interlocked.Read(ref resumeInitialNetworkBytes);
            long lastDiskBytes = Interlocked.Read(ref resumeInitialDiskBytes);
            TimeSpan lastStopwatchElapsed = TimeSpan.Zero;


            // Remove duplicates (sometimes can appear with dlcs, but who knows if accidently can happen...)
            if (bigDepot.entries.Count > 0)
            {
                var seenPathsItems = new HashSet<string>();
                bigDepot.entries.RemoveAll(i => !string.IsNullOrEmpty(i.path) && !seenPathsItems.Add(i.path));
            }


            // Remove old files not available in new update
            string tempPath = Path.Combine(matchingPluginTask.fullInstallPath, ".Downloader_temp");
            string resumeStatePath = Path.Combine(tempPath, "resume-state.json");
            if (Directory.Exists(matchingPluginTask.fullInstallPath) && !foundPatch &&
                matchingPluginTask.downloadProperties.downloadAction == DownloadAction.Update && !File.Exists(resumeStatePath))
            {
                var installedAppList = GogOssLibrary.GetInstalledAppList();
                if (installedAppList.ContainsKey(gameID))
                {
                    var oldBigDepot = await GogOss.GetInstalledBigDepot(installedAppList[gameID], gameID);

                    var allGameFiles = Directory.EnumerateFiles(matchingPluginTask.fullInstallPath, "*.*", SearchOption.AllDirectories);

                    var newItemsMap = bigDepot.entries
                                              .Where(i => !string.IsNullOrEmpty(i.path))
                                              .ToDictionary(i => i.path, i => i);

                    var oldItemsMap = oldBigDepot.entries
                                                 .Where(i => !string.IsNullOrEmpty(i.path))
                                                 .ToDictionary(i => i.path, i => i);

                    var options = new ParallelOptions { MaxDegreeOfParallelism = CommonHelpers.CpuThreadsNumber - 1 };

                    Parallel.ForEach(allGameFiles, options, gameFile =>
                    {
                        var newGameFile = gameFile;
                        if (matchingPluginTask.downloadItemType == DownloadItemType.Overlay)
                        {
                            newGameFile = gameFile + ".zip";
                        }

                        string relativePath = RelativePath.Get(matchingPluginTask.fullInstallPath, newGameFile);
                        if (oldItemsMap.ContainsKey(relativePath) && !newItemsMap.ContainsKey(relativePath))
                        {
                            if (File.Exists(gameFile))
                            {
                                File.Delete(gameFile);
                            }
                        }
                    });
                }
            }

            if (matchingPluginTask.downloadProperties.downloadAction == DownloadAction.Repair)
            {
                if (File.Exists(resumeStatePath))
                {
                    File.Delete(resumeStatePath);
                }
            }

            tempReporterCts.Cancel();
            try
            {
                await tempReporter;
            }
            catch (OperationCanceledException)
            {
            }

            wantedUnifiedTask.activity = "";


            bool stopContinue = false;
            // Stop continuing if no links or files
            if (matchingPluginTask.downloadItemType == DownloadItemType.Game ||
                matchingPluginTask.downloadItemType == DownloadItemType.Dependency)
            {
                if (allSecureLinks.mainSecureLinks.Count == 0
                    || (foundPatch && allSecureLinks.patchSecureLinks.Count == 0)
                    || (dependFoundInDepot != null && allSecureLinks.inGameDependsSecureLinks.Count == 0))
                {
                    stopContinue = true;
                }
            }

            if (bigDepot.entries.Count == 0)
            {
                stopContinue = true;
            }

            if (stopContinue)
            {
                logger.Error("No files to download.");
                wantedUnifiedTask.status = UnifiedDownloadStatus.Error;
                return;
            }

            // Verify and repair files
            if (Directory.Exists(matchingPluginTask.fullInstallPath) && !File.Exists(resumeStatePath) &&
                matchingPluginTask.downloadItemType == DownloadItemType.Game)
            {
                var reporterCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCTS.Token);
                if (matchingPluginTask.downloadProperties.downloadAction != DownloadAction.Install)
                {
                    var allFiles = Directory.EnumerateFiles(matchingPluginTask.fullInstallPath, "*.*", SearchOption.AllDirectories);
                    int countFiles = allFiles.Count();

                    if (countFiles > 0)
                    {
                        wantedUnifiedTask.activity = LocalizationManager.Instance.GetString(LOC.CommonVerifying);
                        long verifiedFiles = 0;
                        long totalBytesRead = 0;


                        if (bigDepot.entries.Count > 0)
                        {
                            var itemsMap = bigDepot.entries.Where(i => !string.IsNullOrEmpty(i.path) && i.type != BigDepot.EntryType.Patch && (i.chunks?.Sum(c => c.size) > 0 || i.totalSize > 0)).ToDictionary(i => i.path, i => i);
                            var patchesMap = bigDepot.entries.Where(p => p.type == BigDepot.EntryType.Patch)
                                                         .ToDictionary(p => p.patchInfo.source.path, p => p);

                            var swDelta = new Stopwatch();
                            _ = Task.Run(async () =>
                            {
                                long lastUiUpdate = 0;
                                long previousBytes = 0;
                                swDelta = Stopwatch.StartNew();

                                try
                                {
                                    while (!reporterCts.Token.IsCancellationRequested)
                                    {
                                        await Task.Delay(500, reporterCts.Token);

                                        long currentBytes = Interlocked.Read(ref totalBytesRead);
                                        long deltaBytes = currentBytes - previousBytes;
                                        previousBytes = currentBytes;

                                        double elapsedSec = swDelta.Elapsed.TotalSeconds;
                                        swDelta.Restart();

                                        long currentVerified = Interlocked.Read(ref verifiedFiles);
                                        long now = Stopwatch.GetTimestamp();

                                        if (now - lastUiUpdate >= TimeSpan.FromMilliseconds(500).Ticks)
                                        {
                                            lastUiUpdate = now;
                                            _ = Application.Current.Dispatcher?.BeginInvoke((Action)(() =>
                                            {
                                                wantedUnifiedTask.activity =
                                                    $"{LocalizationManager.Instance.GetString(LOC.CommonVerifying)} ({verifiedFiles}/{countFiles})";
                                                wantedUnifiedTask.elapsed = sw.Elapsed;
                                                wantedUnifiedTask.diskWriteSpeedBytes = deltaBytes / elapsedSec;
                                                double filesPerSecond = currentVerified / sw.Elapsed.TotalSeconds;
                                                double remainingFiles = countFiles - currentVerified;
                                                wantedUnifiedTask.eta = TimeSpan.FromSeconds(remainingFiles / filesPerSecond);
                                            }));
                                        }
                                    }
                                }
                                catch
                                {
                                }
                            }, reporterCts.Token);

                            try
                            {
                                await Task.Run(() =>
                                {
                                    var perFileProgress = new Progress<int>(bytes => { Interlocked.Add(ref totalBytesRead, bytes); });
                                    foreach (var file in allFiles)
                                    {
                                        linkedCTS.Token.ThrowIfCancellationRequested();

                                        try
                                        {
                                            var newFile = file;
                                            string relativePath = RelativePath.Get(wantedUnifiedTask.fullInstallPath, newFile);

                                            if (patchesMap.TryGetValue(relativePath, out var searchedPatchItem))
                                            {
                                                string correctChecksum = searchedPatchItem.patchInfo.source.checksum;
                                                string calculatedChecksum = Helpers.GetMD5(file, perFileProgress);
                                                if (calculatedChecksum != null &&
                                                    !string.Equals(calculatedChecksum, correctChecksum,
                                                        StringComparison.OrdinalIgnoreCase))
                                                {
                                                    try
                                                    {
                                                        File.Delete(file);
                                                    }
                                                    catch (Exception)
                                                    {
                                                    }
                                                    bigDepot.entries.Remove(searchedPatchItem);
                                                }
                                                else
                                                {
                                                    var nonPatch = bigDepot.entries.FirstOrDefault(i => i.path == searchedPatchItem.patchInfo.target.path);
                                                    if (nonPatch != null)
                                                    {
                                                        bigDepot.entries.Remove(nonPatch);
                                                    }
                                                }
                                            }
                                            if (itemsMap.TryGetValue(relativePath, out var searchedItem))
                                            {
                                                var checksumType = searchedItem.checksumAlgorithm;
                                                string correctChecksum = "";

                                                if (searchedItem.chunks is { Count: 1 })
                                                {
                                                    correctChecksum = searchedItem.chunks[0].checksum;
                                                }

                                                if (correctChecksum.IsNullOrEmpty())
                                                {
                                                    correctChecksum = searchedItem.checksum;
                                                }

                                                if (!string.IsNullOrEmpty(correctChecksum))
                                                {
                                                    try
                                                    {
                                                        string calculatedChecksum = checksumType switch
                                                        {
                                                            BigDepot.ChecksumAlgorithm.md5 => Helpers.GetMD5(file, perFileProgress),
                                                            BigDepot.ChecksumAlgorithm.sha256 => Helpers.GetSHA256(file, perFileProgress),
                                                            _ => null
                                                        };

                                                        if (calculatedChecksum != null &&
                                                            !string.Equals(calculatedChecksum, correctChecksum,
                                                                StringComparison.OrdinalIgnoreCase))
                                                        {
                                                            try
                                                            {
                                                                File.Delete(file);
                                                            }
                                                            catch (Exception)
                                                            {
                                                            }
                                                        }
                                                        else
                                                        {
                                                            bigDepot.entries.Remove(searchedItem);
                                                        }
                                                    }
                                                    catch (Exception hashEx)
                                                    {
                                                        logger.Warn(hashEx, "");
                                                    }
                                                }
                                            }
                                            Interlocked.Increment(ref verifiedFiles);
                                        }
                                        catch (OperationCanceledException)
                                        {
                                            throw;
                                        }
                                        catch (Exception)
                                        {
                                            Interlocked.Increment(ref verifiedFiles);
                                        }
                                    }
                                }, linkedCTS.Token);
                            }
                            catch (OperationCanceledException)
                            {
                            }
                            finally
                            {
                                reporterCts?.Cancel();
                                swDelta?.Stop();
                                Interlocked.Exchange(ref verifiedFiles, countFiles);
                                Application.Current.Dispatcher?.Invoke(() =>
                                {
                                    wantedUnifiedTask.activity =
                                        $"{LocalizationManager.Instance.GetString(LOC.CommonVerifying)} ({verifiedFiles}/{countFiles})";
                                    wantedUnifiedTask.elapsed = sw.Elapsed;
                                    if (verifiedFiles == countFiles)
                                    {
                                        wantedUnifiedTask.progress = 100.0;
                                    }
                                });
                            }
                        }
                    }
                }
            }

            wantedUnifiedTask.activity = "";

            progress = new Progress<ProgressData>(p =>
            {
                if (wantedUnifiedTask != null)
                {
                    wantedUnifiedTask.downloadSizeBytes = p.TotalCompressedBytes;
                    wantedUnifiedTask.installSizeBytes = p.TotalBytes;
                    wantedUnifiedTask.downloadSpeedBytes = p.DownloadSpeed;
                    wantedUnifiedTask.diskWriteSpeedBytes = p.DiskSpeed;
                    wantedUnifiedTask.eta = TimeSpan.FromSeconds(p.Eta);
                    wantedUnifiedTask.elapsed = sw.Elapsed;
                    var currentPercentProgress = p.TotalBytes > 0 ? (double)p.DiskBytes / p.TotalBytes * 100 : 0;
                    wantedUnifiedTask.progress = currentPercentProgress;
                    if (p.TotalCompressedBytes == p.NetworkBytes)
                    {
                        switch (downloadProperties.downloadAction)
                        {
                            case DownloadAction.Install:
                                wantedUnifiedTask.activity = LocalizationManager.Instance.GetString(LOC.CommonFinishingInstallation);
                                break;
                            case DownloadAction.Update:
                                wantedUnifiedTask.activity = LocalizationManager.Instance.GetString(LOC.CommonFinishingUpdate);
                                break;
                            case DownloadAction.Repair:
                                wantedUnifiedTask.activity = LocalizationManager.Instance.GetString(LOC.CommonFinishingRepair);
                                break;
                        }
                    }

                    wantedUnifiedTask.downloadedBytes = p.NetworkBytes;
                }
            });
            try
            {
                var maxWorkers = downloadProperties.maxWorkers;
                if (downloadProperties.maxWorkers == 0)
                {
                    maxWorkers = CommonHelpers.CpuThreadsNumber;
                }

                var cdnOrder = settings.CdnOrder;
                if (downloadProperties.downloadAction != DownloadAction.Update)
                {
                    wantedUnifiedTask.activity = LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteDownloadingLabel);
                }
                else
                {
                    wantedUnifiedTask.activity = LocalizationManager.Instance.GetString(LOC.CommonDownloadingUpdate);
                }

                logger.Debug(
                    $"Downloading {wantedUnifiedTask.name} ({wantedUnifiedTask.gameID}) to {matchingPluginTask.downloadProperties.installPath} ...");

                speedReporterCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCTS.Token);
                if (matchingPluginTask.downloadItemType == DownloadItemType.Game ||
                    matchingPluginTask.downloadItemType == DownloadItemType.Dependency)
                {
                    await DownloadGamesAndDepends(linkedCTS.Token, bigDepot, wantedUnifiedTask.fullInstallPath, allSecureLinks, maxWorkers, cdnOrder: cdnOrder);
                }
                else
                {
                    await DownloadNonGames(linkedCTS.Token, bigDepot, wantedUnifiedTask.fullInstallPath, maxWorkers,
                        matchingPluginTask.downloadItemType, matchingPluginTask.gameID);
                }

                DoFinalProgressReport(wantedUnifiedTask, sw.Elapsed);


                if (matchingPluginTask.downloadItemType == DownloadItemType.Game)
                {
                    var installedAppList = GogOssLibrary.GetInstalledAppList();
                    var installedGameInfo = new Installed
                    {
                        build_id = downloadProperties.buildId,
                        version = downloadProperties.version,
                        title = gameTitle,
                        platform = downloadProperties.os,
                        install_path = wantedUnifiedTask.fullInstallPath,
                        language = downloadProperties.language,
                        installed_DLCs = downloadProperties.extraContent
                    };
                    if (matchingPluginTask.depends?.Count > 0)
                    {
                        installedGameInfo.Dependencies = matchingPluginTask.depends;
                    }

                    if (installedAppList.ContainsKey(gameID))
                    {
                        installedAppList.Remove(gameID);
                    }

                    Game game = new();
                    {
                        game = playniteAPI.Database.Games.FirstOrDefault(item => item.PluginId == GogOssLibrary.Instance.Id
                                                                                 && item.GameId == gameID);
                        game.InstallDirectory = installedGameInfo.install_path;
                        game.Version = installedGameInfo.version;
                        game.IsInstalled = true;
                        ObservableCollection<GameAction> gameActions =
                            new ObservableCollection<GameAction>(GogOssLibrary.GetOtherTasks(game.GameId, game.InstallDirectory));
                        game.GameActions = gameActions;
                        playniteAPI.Database.Games.Update(game);
                    }
                    installedAppList.Add(gameID, installedGameInfo);
                    var installedDepotPath = Path.Combine(installedGameInfo.install_path, ".manifest_oss");
                    DirectoryInfo installedDepotPathInfo = Directory.CreateDirectory(installedDepotPath);
                    installedDepotPathInfo.Attributes = FileAttributes.Directory | FileAttributes.Hidden;
                    var installedDepotFile = Path.Combine(installedDepotPath, "bigDepot.json");
                    if (File.Exists(installedDepotFile))
                    {
                        File.Delete(installedDepotFile);
                    }

                    File.WriteAllText(installedDepotFile, originalDepotJson);
                    GogOssLibrary.Instance.installedAppListModified = true;
                }
                else if (matchingPluginTask.downloadItemType == DownloadItemType.Overlay)
                {
                    var overlayInstalledInfo = new OverlayInstalled
                    {
                        install_path = wantedUnifiedTask.fullInstallPath,
                        platform = downloadProperties.os,
                        overlay_version = bigDepot.overlayVersion,
                        web_version = bigDepot.webVersion
                    };
                    var installedDepotPath = Path.Combine(overlayInstalledInfo.install_path, ".manifest_oss");
                    DirectoryInfo installedDepotPathInfo = Directory.CreateDirectory(installedDepotPath);
                    installedDepotPathInfo.Attributes = FileAttributes.Directory | FileAttributes.Hidden;
                    var installedDepotFile = Path.Combine(installedDepotPath, "bigDepot.json");
                    if (File.Exists(installedDepotFile))
                    {
                        File.Delete(installedDepotFile);
                    }

                    File.WriteAllText(installedDepotFile, originalDepotJson);
                    var overlayInstalledFilePath = Path.Combine(GogOssLibrary.Instance.GetPluginUserDataPath(), "overlay_installed.json");
                    File.WriteAllText(overlayInstalledFilePath, Serialization.ToJson(overlayInstalledInfo, true));
                }

                wantedUnifiedTask.activity = "";
                wantedUnifiedTask.status = UnifiedDownloadStatus.Completed;
                wantedUnifiedTask.progress = 100.0;
                DateTimeOffset now = DateTime.UtcNow;
                wantedUnifiedTask.completedTime = now.ToUnixTimeSeconds();
            }
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException)
                {
                    logger.Error(ex, "");
                    wantedUnifiedTask.status = UnifiedDownloadStatus.Error;
                    wantedUnifiedTask.activity = "";
                }
            }
            finally
            {
                wantedUnifiedTask.activity = "";
                speedStopwatch?.Stop();
                speedReporterCts?.Cancel();
                speedReporterCts?.Dispose();
                sw.Stop();
            }
        }
    }
}