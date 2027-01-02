using CliWrap;
using GogOssLibraryNS.Enums;
using GogOssLibraryNS.Models;
using GogOssLibraryNS.Services;
using Playnite.Common;
using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using WindowsShortcutFactory;

namespace GogOssLibraryNS
{
    public class GogOss
    {
        public const string EnStoreLocaleString = "US_USD_en-US";
        public static string TokensPath = Path.Combine(GogOssLibrary.Instance.GetPluginUserDataPath(), "tokens.json");
        public static string EncryptedTokensPath = Path.Combine(GogOssLibrary.Instance.GetPluginUserDataPath(), "tokens_encrypted.json");

        public static string Icon =>
            Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), @"Resources\gogicon.png");

        public static string UserAgent =>
            @"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36";

        private static readonly ILogger logger = LogManager.GetLogger();

        public static Installed GetInstalledInfo(string gameId)
        {
            var installedAppList = GogOssLibrary.GetInstalledAppList();
            var installedInfo = new Installed();
            if (installedAppList.ContainsKey(gameId))
            {
                installedInfo = installedAppList[gameId];
            }
            else
            {
                installedInfo.is_fully_installed = true;
            }

            return installedInfo;
        }

        public static async Task CompleteInstallation(string gameId)
        {
            var gogDownloadApi = new GogDownloadApi();
            var installedInfo = GetInstalledInfo(gameId);
            var metaManifest = await gogDownloadApi.GetGameMetaManifest(gameId, installedInfo);
            var shortLang = installedInfo.language.Split('-')[0];
            var langInEnglish = "";
            if (!shortLang.IsNullOrEmpty())
            {
                try
                {
                    langInEnglish = new CultureInfo(shortLang).EnglishName;
                }
                catch (Exception ex)
                {
                    logger.Warn(ex, $"Unrecognized language: {shortLang}.");
                    langInEnglish = shortLang;
                }
            }
            else
            {
                langInEnglish = "English";
            }

            if (installedInfo.language.IsNullOrEmpty())
            {
                installedInfo.language = "en-US";
            }

            if (metaManifest.version == 1)
            {
                if (metaManifest.product.support_commands.Count > 0)
                {
                    foreach (var support_command in metaManifest.product.support_commands)
                    {
                        if (!support_command.executable.IsNullOrEmpty())
                        {
                            var supportPath = Path.Combine(installedInfo.install_path, "gog-support", support_command.gameID);
                            var supportExe = Path.GetFullPath(Path.Combine(supportPath, support_command.executable.TrimStart('/')));
                            var supportArgs = new List<string>
                            {
                                "/VERYSILENT",
                                $"/DIR={installedInfo.install_path}",
                                $"/ProductId={gameId}",
                                $"/buildId={metaManifest.product.timestamp}",
                                $"/versionName={installedInfo.version}",
                                $"/Language={langInEnglish}",
                                $"/LANG={langInEnglish}",
                                "/galaxyclient",
                                "/nodesktopshortcut",
                                "/nodesktopshorctut", // Yes, they made a typo
                            };
                            if (File.Exists(supportExe))
                            {
                                await Cli.Wrap(supportExe)
                                         .WithArguments(supportArgs)
                                         .WithWorkingDirectory(supportPath)
                                         .AddCommandToLog()
                                         .ExecuteAsync();
                            }
                        }
                    }
                }
            }
            else if (metaManifest.scriptInterpreter)
            {
                var isiInstallPath = Path.Combine(DependenciesInstallationPath, "__redist", "ISI");
                if (isiInstallPath != "" && Directory.Exists(isiInstallPath))
                {
                    foreach (var product in metaManifest.products)
                    {
                        if (product.productId != gameId && !installedInfo.installed_DLCs.Contains(product.productId))
                        {
                            continue;
                        }

                        var args = new List<string>
                        {
                            "/VERYSILENT",
                            $"/DIR={installedInfo.install_path}",
                            $"/ProductId={product.productId}",
                            $"/buildId={installedInfo.build_id}",
                            $"/versionName={installedInfo.version}",
                            $"/Language={langInEnglish}",
                            $"/LANG={langInEnglish}",
                            $"/lang-code={installedInfo.language}",
                            "/galaxyclient",
                            "/nodesktopshortcut",
                            "/nodesktopshorctut", // Yes, they made a typo
                        };
                        var supportPath = Path.Combine(installedInfo.install_path, "gog-support");
                        if (Directory.Exists(supportPath))
                        {
                            args.Add($"/supportDir={supportPath}");
                        }

                        var isiExe = Path.Combine(isiInstallPath, "scriptinterpreter.exe");
                        if (File.Exists(isiExe))
                        {
                            await Cli.Wrap(isiExe)
                                     .WithArguments(args)
                                     .WithWorkingDirectory(isiInstallPath)
                                     .AddCommandToLog()
                                     .ExecuteAsync();
                        }
                    }
                }
            }
            else
            {
                var product = metaManifest.products.FirstOrDefault(i => i.productId == gameId);
                if (product != null && !product.temp_executable.IsNullOrEmpty())
                {
                    var supportPath = Path.Combine(installedInfo.install_path, "gog-support", gameId);
                    var tempExe = Path.GetFullPath(Path.Combine(supportPath, product.temp_executable.TrimStart('/')));
                    var tempArgs = new List<string>
                    {
                        "/VERYSILENT",
                        $"/DIR={installedInfo.install_path}",
                        $"/ProductId={gameId}",
                        $"/buildId={installedInfo.build_id}",
                        $"/versionName={installedInfo.version}",
                        $"/Language={langInEnglish}",
                        $"/LANG={langInEnglish}",
                        $"/lang-code={installedInfo.language}",
                        "/galaxyclient",
                        "/nodesktopshortcut",
                        "/nodesktopshorctut", // Yes, they made a typo
                    };
                    if (File.Exists(tempExe))
                    {
                        await Cli.Wrap(tempExe)
                                 .WithArguments(tempArgs)
                                 .WithWorkingDirectory(supportPath)
                                 .AddCommandToLog()
                                 .ExecuteAsync();
                    }
                }
            }

            var folderName = Path.GetFileName(installedInfo.install_path);
            var startMenuFolderName = $"{folderName} [GOG.com]";
            var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs",
                startMenuFolderName);
            var startMenuShortcut = Path.Combine(startMenuDir, $"{folderName}.lnk");
            if (File.Exists(startMenuShortcut))
            {
                File.Delete(startMenuShortcut);
            }

            var tasks = GogOssLibrary.GetPlayTasks(gameId, installedInfo.install_path);
            var gameExe = tasks[0].Path;
            using var shortcut = new WindowsShortcut
            {
                Path = gameExe,
                WorkingDirectory = installedInfo.install_path
            };
            startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", startMenuFolderName);
            if (!Directory.Exists(startMenuDir))
            {
                Directory.CreateDirectory(startMenuDir);
            }

            shortcut.Save(Path.Combine(startMenuDir, $"{folderName}.lnk"));

            // Install dependencies
            var depends = installedInfo.Dependencies.ToList();
            if (depends.Count > 0)
            {
                bool installedDependsModified = false;
                var installedDepends = GetInstalledDepends();
                foreach (var depend in depends)
                {
                    if (!installedDepends.Contains(depend))
                    {
                        var dependManifest = await GogDownloadApi.GetRedistInfo(depend);
                        if (dependManifest.executable.path != "")
                        {
                            var dependExe = Path.GetFullPath(Path.Combine(DependenciesInstallationPath, dependManifest.executable.path));
                            if (File.Exists(dependExe))
                            {
                                var process = ProcessStarter.StartProcess(dependExe, dependManifest.executable.arguments, true);
                                process.WaitForExit();
                            }
                        }

                        installedInfo.Dependencies.Remove(depend);
                        installedDepends.Add(depend);
                        installedDependsModified = true;
                    }
                }

                if (installedDependsModified)
                {
                    var installedDependsManifest = new InstalledDepends();
                    installedDependsManifest.InstalledDependsList = installedDepends;
                    var commonHelpers = GogOssLibrary.Instance.commonHelpers;
                    commonHelpers.SaveJsonSettingsToFile(installedDependsManifest, "", "installedDepends", true);
                }
            }

            installedInfo.is_fully_installed = true;
            GogOssLibrary.Instance.installedAppListModified = true;
        }

        public static GogGameActionInfo GetGogGameInfoFromFile(string manifestFilePath)
        {
            var gameInfo = new GogGameActionInfo();
            if (File.Exists(manifestFilePath))
            {
                var content = FileSystem.ReadFileAsStringSafe(manifestFilePath);
                if (!content.IsNullOrWhiteSpace())
                {
                    try
                    {
                        gameInfo = Serialization.FromJson<GogGameActionInfo>(content);
                    }
                    catch (Exception e)
                    {
                        logger.Error(e, $"Failed to read install gog game manifest: {manifestFilePath}.");
                    }
                }
            }

            return gameInfo;
        }

        public static GogGameActionInfo GetGogGameInfo(string gameId, string installPath)
        {
            var manifestFile = Path.Combine(installPath, $"goggame-{gameId}.info");
            return GetGogGameInfoFromFile(manifestFile);
        }

        public static List<string> GetInstalledDlcs(string gameId, string gamePath)
        {
            var dlcs = new List<string>();
            string[] files = Directory.GetFiles(gamePath, "goggame-*.info", SearchOption.AllDirectories);
            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.Contains(gameId))
                {
                    var dlcInfo = GetGogGameInfoFromFile(file);
                    dlcs.Add(dlcInfo.gameId);
                }
            }

            return dlcs;
        }

        public static void ClearCache()
        {
            var dataDir = GogOssLibrary.Instance.GetPluginUserDataPath();
            var cacheDir = Path.Combine(dataDir, "cache");
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, true);
            }
        }

        public static bool DefaultPlaytimeSyncEnabled
        {
            get
            {
                var playniteAPI = API.Instance;
                var playtimeSyncEnabled = false;
                if (playniteAPI.ApplicationSettings.PlaytimeImportMode != PlaytimeImportMode.Never)
                {
                    playtimeSyncEnabled = true;
                }

                return playtimeSyncEnabled;
            }
        }

        public static int DefaultConnectionTimeout = 10;
        public static int MaxMaxWorkers = 40;

        public static async Task<GogGameMetaManifest.SizeType> CalculateGameSize(
            string gameId, Installed installedInfo, string version = "", string buildId = "")
        {
            var downloadProperties = new DownloadProperties
            {
                buildId = installedInfo.build_id,
                extraContent = installedInfo.installed_DLCs,
                language = installedInfo.language,
                version = installedInfo.version,
                os = installedInfo.platform
            };
            if (buildId != "")
            {
                downloadProperties.buildId = buildId;
            }

            if (version != "")
            {
                downloadProperties.version = version;
            }

            var downloadData = new DownloadManagerData.Download
            {
                gameID = gameId,
                name = installedInfo.title,
                downloadProperties = downloadProperties
            };
            return await CalculateGameSize(downloadData);
        }

        public static async Task<GogGameMetaManifest.SizeType> CalculateGameSize(DownloadManagerData.Download installData)
        {
            var gogDownloadApi = new GogDownloadApi();

            var size = new GogGameMetaManifest.SizeType
            {
                download_size = 0,
                disk_size = 0
            };

            if (installData.downloadItemType == DownloadItemType.Game)
            {
                var manifest = await gogDownloadApi.GetGameMetaManifest(installData);
                if (manifest.size.ContainsKey("*"))
                {
                    size.download_size += manifest.size["*"].download_size;
                    size.disk_size += manifest.size["*"].disk_size;
                }

                if (installData.downloadItemType == DownloadItemType.Dependency)
                {
                    return size;
                }

                var selectedLanguage = installData.downloadProperties.language;
                if (manifest.size.Count == 2)
                {
                    selectedLanguage = manifest.size.ElementAt(1).Key;
                }

                if (manifest.size.ContainsKey(selectedLanguage))
                {
                    size.download_size += manifest.size[selectedLanguage].download_size;
                    size.disk_size += manifest.size[selectedLanguage].disk_size;
                }

                var selectedDlcs = installData.downloadProperties.extraContent;
                if (selectedDlcs.Count() > 0)
                {
                    foreach (var dlc in manifest.dlcs)
                    {
                        if (selectedDlcs.Contains(dlc.Key))
                        {
                            if (dlc.Value.size.ContainsKey("*"))
                            {
                                size.download_size += dlc.Value.size["*"].download_size;
                                size.disk_size += dlc.Value.size["*"].disk_size;
                            }

                            if (dlc.Value.size.ContainsKey(selectedLanguage))
                            {
                                size.download_size += dlc.Value.size[selectedLanguage].download_size;
                                size.disk_size += dlc.Value.size[selectedLanguage].disk_size;
                            }
                        }
                    }
                }
            }
            else
            {
                var dependManifest = await GogDownloadApi.GetRedistInfo(installData.gameID);
                size.download_size = dependManifest.compressedSize;
                size.disk_size = dependManifest.size;
            }

            return size;
        }

        public static List<string> GetInstalledDepends()
        {
            var depends = new List<string>();
            var dataDir = GogOssLibrary.Instance.GetPluginUserDataPath();
            var installedFile = Path.Combine(dataDir, "installedDepends.json");
            if (File.Exists(installedFile))
            {
                var installedDependsManifest = Serialization.FromJson<InstalledDepends>(File.ReadAllText(installedFile));
                if (installedDependsManifest != null)
                {
                    depends = installedDependsManifest.InstalledDependsList;
                }
            }

            return depends;
        }

        public static string DependenciesInstallationPath
        {
            get
            {
                var dataDir = GogOssLibrary.Instance.GetPluginUserDataPath();
                var dependPath = Path.Combine(dataDir, ".gogRedist");
                return dependPath;
            }
        }

        public static string GamesInstallationPath
        {
            get
            {
                var installPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
                var playniteAPI = API.Instance;
                if (playniteAPI.ApplicationInfo.IsPortable)
                {
                    var playniteDirectoryVariable = ExpandableVariables.PlayniteDirectory;
                    installPath = Path.Combine(playniteDirectoryVariable, "Games");
                }

                var savedSettings = GogOssLibrary.GetSettings();
                if (savedSettings != null)
                {
                    var savedGamesInstallationPath = savedSettings.GamesInstallationPath;
                    if (savedGamesInstallationPath != "")
                    {
                        installPath = savedGamesInstallationPath;
                    }
                }

                return installPath;
            }
        }

        public static string ExtrasInstallationPath
        {
            get
            {
                var installPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "GameExtras");
                var playniteAPI = API.Instance;
                if (playniteAPI.ApplicationInfo.IsPortable)
                {
                    var playniteDirectoryVariable = ExpandableVariables.PlayniteDirectory;
                    installPath = Path.Combine(playniteDirectoryVariable, "GameExtras");
                }

                return installPath;
            }
        }

        public static BigDepot ConvertOldBigDepot(OldBigDepot.Depot oldBigDepot)
        {
            BigDepot bigDepot = new()
            {
                entries = new(),
                overlayVersion = oldBigDepot.overlayVersion,
                webVersion = oldBigDepot.webVersion,
                sfcContainers = new()
            };
            foreach (var sfcContainerByHash in oldBigDepot.sfcContainersByHash)
            {
                var sfcEntry = new BigDepot.SmallFilesContainer
                {
                    chunks = new(),
                    depotHash = sfcContainerByHash.Key,
                    productId = sfcContainerByHash.Value.product_id,
                };
                foreach (var sfcChunk in sfcContainerByHash.Value.chunks)
                {
                    sfcEntry.chunks.Add(new BigDepot.Chunk
                    {
                        compressedChecksum = sfcChunk.compressedMd5,
                        checksum = sfcChunk.md5,
                        size = sfcChunk.size,
                        compressedSize = sfcChunk.compressedSize,
                    });
                }
                sfcEntry.totalCompressedSize = sfcContainerByHash.Value.chunks.Sum(i => i.compressedSize);
                sfcEntry.totalSize = sfcContainerByHash.Value.chunks.Sum(i => i.size);
                bigDepot.sfcContainers.Add(sfcEntry);
            }
            var oldFiles = oldBigDepot.files;
            if (oldFiles?.Count > 0)
            {
                foreach (var oldFile in oldFiles)
                {
                    var eType = BigDepot.EntryType.File;
                    if (oldFile.directory == true)
                    {
                        eType = BigDepot.EntryType.Directory;
                    }
                    var entry = new BigDepot.Entry
                    {
                        checksum = oldFile.hash,
                        chunks = null,
                        flags = new List<string>(),
                        path = oldFile.path.TrimStart('/', '\\'),
                        productId = oldFile.product_id,
                        totalCompressedSize = oldFile.size,
                        totalSize = oldFile.size,
                        v1FileInfo = new()
                        {
                            offset = oldFile.offset,
                            url = oldFile.url
                        },
                        type = eType
                    };
                    if (oldFile.support)
                    {
                        entry.flags.Add("support");
                    }
                    if (oldFile.executable)
                    {
                        entry.flags.Add("executable");
                    }
                    bigDepot.entries.Add(entry);
                }
            }
            var oldItems = oldBigDepot.items;
            if (oldItems?.Count > 0)
            {
                foreach (var oldItem in oldItems)
                {
                    var entry = new BigDepot.Entry
                    {
                        redistTargetDir = oldItem.redistTargetDir,
                        flags = oldItem.flags,
                        path = oldItem.path.TrimStart('/', '\\'),
                        productId = oldItem.product_id
                    };

                    var checksum = oldItem.md5;
                    var checksumType = BigDepot.ChecksumAlgorithm.md5;
                    if (string.IsNullOrEmpty(checksum))
                    {
                        checksum = oldItem.sha256;
                        checksumType = BigDepot.ChecksumAlgorithm.sha256;
                    }
                    if (string.IsNullOrEmpty(checksum) && oldItem.chunks.Count == 1)
                    {
                        entry.checksum = entry.chunks[0].checksum;
                        entry.checksumAlgorithm = entry.chunks[0].checksumAlgorithm;
                    }

                    entry.checksum = checksum;
                    entry.checksumAlgorithm = checksumType;
                    var eType = BigDepot.EntryType.File;
                    if (string.Equals(oldItem.type ?? "", "DepotDiff", StringComparison.OrdinalIgnoreCase))
                    {
                        eType = BigDepot.EntryType.Patch;
                        entry.patchInfo = new BigDepot.PatchInfo
                        {
                            source = new BigDepot.PatchInfo.PatchSource
                            {
                                path = oldItem.path_source,
                                checksum = oldItem.md5_source,
                            },
                            target = new BigDepot.PatchInfo.PatchTarget()
                            {
                                path = oldItem.path_target,
                                checksum = oldItem.md5_target,
                            },
                        };
                    }
                    else if (string.Equals(oldItem.type ?? "", "DepotDirectory", StringComparison.OrdinalIgnoreCase))
                    {
                        eType = BigDepot.EntryType.Directory;
                    }
                    entry.type = eType;
                    entry.totalCompressedSize = oldItem.chunks.Sum(i => i.compressedSize);
                    entry.totalSize = oldItem.chunks.Sum(i => i.size);
                    entry.chunks = new();

                    foreach (var oldChunk in oldItem.chunks)
                    {
                        var newChunk = new BigDepot.Chunk
                        {
                            compressedChecksum = oldChunk.compressedMd5,
                            compressedSize = oldChunk.compressedSize,
                            checksum = oldChunk.md5,
                            size = oldChunk.size
                        };
                        entry.chunks.Add(newChunk);
                    }

                    if (oldItem.sfcRef != null)
                    {
                        entry.sfcRef = new()
                        {
                            depotHash = oldItem.sfcRef.depotHash,
                            offset = oldItem.sfcRef.offset,
                            size = oldItem.sfcRef.size
                        };
                    }
                    bigDepot.entries.Add(entry);
                }
            }
            return bigDepot;
        }


        public static async Task<BigDepot> GetInstalledBigDepot(Installed installedInfo, string gameId)
        {
            BigDepot bigDepot = new();
            var installedDepotPath = Path.Combine(installedInfo.install_path, ".manifest_oss");
            var installedDepotFile = Path.Combine(installedDepotPath, "bigDepot.json");
            bool correctJson = false;

            if (File.Exists(installedDepotFile))
            {
                var content = FileSystem.ReadFileAsStringSafe(installedDepotFile);
                if (!content.IsNullOrWhiteSpace() && Serialization.TryFromJson(content, out BigDepot newBigDepot))
                {
                    if (newBigDepot != null && bigDepot.bigDepotVersion == 2 && bigDepot.entries.Count > 0)
                    {
                        correctJson = true;
                        bigDepot = newBigDepot;
                    }
                    else if (Serialization.TryFromJson(content, out OldBigDepot.Depot oldBigDepot) && (oldBigDepot.files.Count > 0 || oldBigDepot.items.Count > 0))
                    {
                        if (oldBigDepot != null)
                        {
                            correctJson = true;
                            bigDepot = ConvertOldBigDepot(oldBigDepot);
                        }
                    }
                }
            }


            if (!correctJson)
            {
                var taskProperties = new DownloadProperties
                {
                    buildId = installedInfo.build_id,
                    extraContent = installedInfo.installed_DLCs,
                    language = installedInfo.language,
                    os = installedInfo.platform,
                    version = installedInfo.version
                };
                var taskData = new DownloadManagerData.Download
                {
                    gameID = gameId,
                    name = installedInfo.title,
                    downloadProperties = taskProperties,
                };
                bigDepot = await CreateNewBigDepot(taskData);
            }

            return bigDepot;
        }

        public static BigDepot.Entry CreateBigDepotEntry(GogDepot.Item depotItem, string depotHash, string productId, long targetSize = 0)
        {
            if (depotItem.sfcRef != null)
            {
                depotItem.sfcRef.depotHash = depotHash;
            }

            var entry = new BigDepot.Entry();
            var checksum = depotItem.md5;
            var checksumType = BigDepot.ChecksumAlgorithm.md5;
            if (string.IsNullOrEmpty(checksum))
            {
                checksum = depotItem.sha256;
                checksumType = BigDepot.ChecksumAlgorithm.sha256;
            }

            entry.checksum = checksum;
            entry.checksumAlgorithm = checksumType;

            if (depotItem.chunks?.Count > 0)
            {
                entry.chunks = new();
                foreach (var chunk in depotItem.chunks)
                {
                    var bigDepotChunk = new BigDepot.Chunk();
                    entry.chunks.Add(new BigDepot.Chunk
                    {
                        checksum = chunk.md5,
                        compressedChecksum = chunk.compressedMd5,
                        compressedSize = chunk.compressedSize,
                        size = chunk.size
                    });
                }
            }
            entry.flags = depotItem.flags;
            entry.path = depotItem.path.TrimStart('/', '\\');
            entry.productId = productId;

            var eType = BigDepot.EntryType.File;
            if (string.Equals(depotItem.type ?? "", "DepotDiff", StringComparison.OrdinalIgnoreCase))
            {
                eType = BigDepot.EntryType.Patch;
                entry.patchInfo = new BigDepot.PatchInfo
                {
                    source = new BigDepot.PatchInfo.PatchSource
                    {
                        path = depotItem.path_source,
                        checksum = depotItem.md5_source,
                    },
                    target = new BigDepot.PatchInfo.PatchTarget()
                    {
                        path = depotItem.path_target,
                        checksum = depotItem.md5_target,
                        size = targetSize
                    },
                };
            }
            else if (string.Equals(depotItem.type ?? "", "DepotDirectory", StringComparison.OrdinalIgnoreCase))
            {
                eType = BigDepot.EntryType.Directory;
            }

            var knownTypes = new List<string> { "DepotDirectory", "DepotFile", "DepotDiff" };
            if (!knownTypes.Contains(depotItem.type))
            {
                logger.Warn($"Depot type {depotItem.type} isn't supported. Please report that.");
            }

            if (depotItem.sfcRef != null)
            {
                entry.sfcRef = new GogDepot.sfcRef
                {
                    depotHash = depotHash,
                    size = depotItem.sfcRef.size,
                    offset = depotItem.sfcRef.offset,
                };
            }

            entry.type = eType;
            if (depotItem.chunks?.Count > 0)
            {
                entry.totalCompressedSize = depotItem.chunks.Sum(i => i.compressedSize);
                entry.totalSize = depotItem.chunks.Sum(i => i.size);
                if (entry.checksum.IsNullOrEmpty() && depotItem.chunks.Count == 1)
                {
                    entry.checksum = entry.chunks[0].checksum;
                    entry.checksumAlgorithm = BigDepot.ChecksumAlgorithm.md5;
                }
            }
            return entry;
        }

        public static async Task<BigDepot> CreateNewBigDepot(DownloadManagerData.Download taskData)
        {
            GogDownloadApi gogDownloadApi = new();
            Dictionary<string, List<string>> depotHashes = new();
            if (taskData.downloadItemType == DownloadItemType.Game)
            {
                depotHashes = await gogDownloadApi.GetNeededDepotManifestHashes(taskData);
            }
            else if (taskData.downloadItemType == DownloadItemType.Dependency)
            {
                var dependManifest = await GogDownloadApi.GetRedistInfo(taskData.gameID);
                var dependHashes = new List<string>
                {
                    dependManifest.manifest
                };
                if (!depotHashes.ContainsKey(taskData.gameID))
                {
                    depotHashes.Add(taskData.gameID, dependHashes);
                }
            }

            BigDepot bigDepot = new()
            {
                bigDepotVersion = 2
            };

            var metaManifest = new GogGameMetaManifest();
            if (taskData.downloadItemType is DownloadItemType.Game or DownloadItemType.Dependency)
            {
                metaManifest = await gogDownloadApi.GetGameMetaManifest(taskData);
            }

            foreach (var depotHash in depotHashes)
            {
                foreach (var singleDepotHash in depotHash.Value)
                {
                    var depotManifest = await gogDownloadApi.GetDepotInfo(singleDepotHash, taskData, metaManifest.version);
                    if (depotManifest.depot.items?.Count > 0)
                    {
                        foreach (var depotItem in depotManifest.depot.items)
                        {
                            var entry = CreateBigDepotEntry(depotItem, singleDepotHash, depotHash.Key);
                            bigDepot.entries.Add(entry);
                        }
                    }

                    if (depotManifest.depot.smallFilesContainer?.chunks.Count > 0)
                    {
                        bigDepot.sfcContainers ??= new List<BigDepot.SmallFilesContainer>();
                        var sfcEntry = new BigDepot.SmallFilesContainer
                        {
                            depotHash = singleDepotHash,
                            productId = depotHash.Key,
                            totalCompressedSize = depotManifest.depot.smallFilesContainer.chunks.Sum(i => i.compressedSize),
                            totalSize = depotManifest.depot.smallFilesContainer.chunks.Sum(i => i.size),
                            chunks = new()
                        };
                        foreach (var chunk in depotManifest.depot.smallFilesContainer.chunks)
                        {
                            var bigDepotChunk = new BigDepot.Chunk();
                            sfcEntry.chunks.Add(new BigDepot.Chunk
                            {
                                checksum = chunk.md5,
                                compressedChecksum = chunk.compressedMd5,
                                compressedSize = chunk.compressedSize,
                                size = chunk.size
                            });
                        }
                        bigDepot.sfcContainers.Add(sfcEntry);
                    }

                    if (depotManifest.depot.files?.Count > 0)
                    {
                        foreach (var depotFile in depotManifest.depot.files)
                        {
                            var entry = new BigDepot.Entry
                            {
                                productId = depotHash.Key,
                                checksum = depotFile.hash,
                                checksumAlgorithm = BigDepot.ChecksumAlgorithm.md5,
                                path = depotFile.path.TrimStart('/', '\\'),
                                v1FileInfo = new BigDepot.Entry.BigDepotFilev1
                                {
                                    offset = depotFile.offset,
                                    url = depotFile.url
                                },
                                totalCompressedSize = depotFile.size,
                                totalSize = depotFile.size,
                            };
                            var flags = new List<string>();
                            if (depotFile.support == true)
                            {
                                flags.Add("support");
                            }
                            if (depotFile.executable == true)
                            {
                                flags.Add("executable");
                            }

                            entry.flags = flags;

                            var eType = BigDepot.EntryType.File;
                            if (depotFile.directory == true)
                            {
                                eType = BigDepot.EntryType.Directory;
                            }

                            entry.type = eType;
                            bigDepot.entries.Add(entry);
                        }
                    }
                }
            }

            if (taskData.downloadItemType is DownloadItemType.Game or DownloadItemType.Dependency)
            {
                var depots = metaManifest.depots;
                if (metaManifest.version == 1)
                {
                    depots = metaManifest.product.depots;
                }

                foreach (var depot in depots)
                {
                    if (!depot.redist.IsNullOrEmpty() && !depot.targetDir.IsNullOrEmpty())
                    {
                        var dependManifest = await GogDownloadApi.GetRedistInfo(depot.redist);
                        var dependData = new DownloadManagerData.Download
                        {
                            gameID = depot.redist,
                            downloadItemType = DownloadItemType.Dependency,
                            downloadProperties = new DownloadProperties
                            {
                                os = taskData.downloadProperties.os,
                            }
                        };

                        var depotManifest = await gogDownloadApi.GetDepotInfo(dependManifest.manifest, dependData);
                        if (depotManifest.depot.items?.Count > 0)
                        {
                            foreach (var depotItem in depotManifest.depot.items)
                            {
                                var entry = CreateBigDepotEntry(depotItem, depot.manifest, depot.productId);
                                entry.redistTargetDir = depot.targetDir;
                                bigDepot.entries.Add(entry);
                            }
                        }
                    }
                }
            }
            else if (taskData.downloadItemType == DownloadItemType.Overlay)
            {
                bigDepot = await GetOverlayManifest();
            }
            else if (taskData.downloadItemType == DownloadItemType.Extra)
            {
                var extrasManifest = await GetExtras(taskData.gameID.Split('_')[0]);
                var extraId = taskData.gameID.Split('_')[1];
                var matchingExtra = extrasManifest.FirstOrDefault(e => e.ManualUrl.Contains(extraId));
                var entry = new BigDepot.Entry
                {
                    type = BigDepot.EntryType.File,
                    productId = taskData.gameID,
                    path = "/",
                    v1FileInfo = new BigDepot.Entry.BigDepotFilev1
                    {
                        url = $"https://www.gog.com{matchingExtra.ManualUrl}"
                    },
                    totalCompressedSize = (long)taskData.downloadSizeNumber
                };
                bigDepot.entries.Add(entry);
            }
            else if (taskData.downloadItemType == DownloadItemType.Tools)
            {
                if (taskData.gameID == "comet")
                {
                    var versionInfoContent = await Comet.GetVersionInfoContent();
                    if (versionInfoContent.Tag_name != null)
                    {
                        var assetUrl =
                            $"https://github.com/imLinguin/comet/releases/download/{versionInfoContent.Tag_name}/comet-x86_64-pc-windows-msvc.exe";
                        var newAsset = versionInfoContent.Assets.FirstOrDefault(a => a.Browser_download_url == assetUrl);
                        if (newAsset != null)
                        {
                            var entry = new BigDepot.Entry
                            {
                                type = BigDepot.EntryType.File,
                                productId = taskData.gameID,
                                path = "/",
                                v1FileInfo = new BigDepot.Entry.BigDepotFilev1
                                {
                                    url = assetUrl
                                },
                                checksumAlgorithm = BigDepot.ChecksumAlgorithm.sha256,
                                checksum = newAsset.Digest.Replace("sha256:", ""),
                                totalCompressedSize = (long)taskData.downloadSizeNumber,
                            };
                            bigDepot.entries.Add(entry);
                        }
                    }
                }
            }

            return bigDepot;
        }

        public static async Task<List<Extra>> GetExtras(string gameId)
        {
            List<Extra> gogExtras = new();
            var dataDir = GogOssLibrary.Instance.GetPluginUserDataPath();
            LibraryGameDetailsResponse gameDetailsInfo = new();
            var extrasDir = Path.Combine(dataDir, "cache", "extras");
            var extrasFilePath = Path.Combine(extrasDir, $"{gameId}.json");
            Directory.CreateDirectory(extrasDir);
            bool correctJson = false;
            if (File.Exists(extrasFilePath))
            {
                var extrasFileContent = File.ReadAllText(extrasFilePath);
                if (extrasFileContent != null)
                {
                    if (Serialization.TryFromJson(extrasFileContent, out LibraryGameDetailsResponse newGameDetailsInfo))
                    {
                        if (!newGameDetailsInfo.Title.IsNullOrEmpty())
                        {
                            gameDetailsInfo = newGameDetailsInfo;
                            correctJson = true;
                        }
                    }
                }
            }

            if (!correctJson)
            {
                var gogApi = new GogAccountClient();
                gameDetailsInfo = await gogApi.GetOwnedGameDetails(gameId);
                if (!gameDetailsInfo.Title.IsNullOrEmpty())
                {
                    correctJson = true;
                    File.WriteAllText(extrasFilePath, Serialization.ToJson(gameDetailsInfo));
                }
            }

            gogExtras = gameDetailsInfo.Extras;
            var dlcs = gameDetailsInfo.Dlcs;
            if (dlcs.Count > 0)
            {
                foreach (var dlc in dlcs)
                {
                    gogExtras.AddRange(dlc.Extras);
                }
            }

            return gogExtras;
        }

        public static async Task<BigDepot> GetOverlayManifest()
        {
            var depotManifest = new BigDepot();
            bool correctJson = false;

            var cacheInfoFileName = "galaxy-overlay.json";
            var cachePath = GogOssLibrary.Instance.GetCachePath("overlay");
            var cacheInfoFile = Path.Combine(cachePath, cacheInfoFileName);
            if (File.Exists(cacheInfoFile))
            {
                if (File.GetLastWriteTime(cacheInfoFile) < DateTime.Now.AddDays(-7))
                {
                    File.Delete(cacheInfoFile);
                }
            }

            if (File.Exists(cacheInfoFile))
            {
                var content = File.ReadAllText(cacheInfoFile);
                if (!string.IsNullOrWhiteSpace(content) && Serialization.TryFromJson(content, out BigDepot newManifest))
                {
                    if (newManifest != null)
                    {
                        correctJson = true;
                        depotManifest = newManifest;
                    }
                }
            }

            if (!correctJson)
            {
                List<ComponentChoice> components = new()
                {
                    ComponentChoice.Web,
                    ComponentChoice.Overlay
                };
                var gogDownloadApi = new GogDownloadApi();
                foreach (var component in components)
                {
                    var componentManifest = await gogDownloadApi.GetComponentManifest(component);
                    if (component == ComponentChoice.Overlay)
                    {
                        depotManifest.overlayVersion = componentManifest.version;
                    }

                    if (component == ComponentChoice.Web)
                    {
                        depotManifest.webVersion = componentManifest.version;
                    }

                    foreach (var file in componentManifest.files)
                    {
                        var entry = new BigDepot.Entry
                        {
                            checksum = file.hash,
                            checksumAlgorithm = BigDepot.ChecksumAlgorithm.md5,
                            path = file.path,
                            productId = "galaxy-overlay"
                        };
                        entry.totalCompressedSize = entry.totalSize = file.size;
                        entry.v1FileInfo = new BigDepot.Entry.BigDepotFilev1
                        {
                            url = $"{componentManifest.baseURI}/{file.resource}"
                        };
                        depotManifest.entries ??= new List<BigDepot.Entry>();
                        depotManifest.entries.Add(entry);
                    }
                }

                if (!Directory.Exists(cachePath))
                {
                    Directory.CreateDirectory(cachePath);
                }

                File.WriteAllText(cacheInfoFile, Serialization.ToJson(depotManifest));
            }

            return depotManifest;
        }
    }
}