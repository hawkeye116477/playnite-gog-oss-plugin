using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CommonPlugin;
using CommonPlugin.Enums;
using GogOssLibraryNS.Enums;
using GogOssLibraryNS.Models;
using GogOssLibraryNS.Services;
using Linguini.Shared.Types.Bundle;
using Playnite.Commands;
using Playnite.Common;
using Playnite.SDK;
using Playnite.SDK.Data;

namespace GogOssLibraryNS
{
    /// <summary>
    /// Interaction logic for GogOssLibrarySettingsView.xaml
    /// </summary>
    public partial class GogOssLibrarySettingsView : UserControl
    {
        private IPlayniteAPI playniteAPI = API.Instance;
        public GogOssTroubleshootingInformation troubleshootingInformation;
        private ILogger logger = LogManager.GetLogger();

        public GogOssLibrarySettingsView()
        {
            InitializeComponent();
            UpdateAuthStatus();
            MaxWorkersNI.MaxValue = GogOss.MaxMaxWorkers;
        }

        private void ChooseGamePathBtn_Click(object sender, RoutedEventArgs e)
        {
            var path = playniteAPI.Dialogs.SelectFolder();
            if (path != "")
            {
                SelectedGamePathTxt.Text = path;
            }
        }

        private void ChooseCometBtn_Click(object sender, RoutedEventArgs e)
        {
            var file = playniteAPI.Dialogs.SelectFile(
                $"{LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteExecutableTitle)}|*.exe");
            if (file != "")
            {
                SelectedCometPathTxt.Text = file;
            }
        }

        private async void GogOssSettingsUC_Loaded(object sender, RoutedEventArgs e)
        {
            var installedAddons = playniteAPI.Addons.Addons;
            if (installedAddons.Contains("GogLibrary_Builtin"))
            {
                MigrateGogBtn.IsEnabled = true;
                MigrateRevertGogBtn.IsEnabled = true;
            }

            if (GalaxyOverlay.IsInstalled)
            {
                OverlayInstallBtn.Visibility = Visibility.Collapsed;
                OverlayUninstallBtn.Visibility = Visibility.Visible;
            }
            else
            {
                OverlayInstallBtn.Visibility = Visibility.Visible;
                OverlayUninstallBtn.Visibility = Visibility.Collapsed;
            }

            var updatePolicyOptions = new Dictionary<UpdatePolicy, string>
            {
                { UpdatePolicy.PlayniteLaunch, LocalizationManager.Instance.GetString(LOC.CommonCheckUpdatesEveryPlayniteStartup) },
                { UpdatePolicy.Day, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnceADay) },
                { UpdatePolicy.Week, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnceAWeek) },
                { UpdatePolicy.Month, LocalizationManager.Instance.GetString(LOC.CommonOnceAMonth) },
                { UpdatePolicy.ThreeMonths, LocalizationManager.Instance.GetString(LOC.CommonOnceEvery3Months) },
                { UpdatePolicy.SixMonths, LocalizationManager.Instance.GetString(LOC.CommonOnceEvery6Months) },
                { UpdatePolicy.Never, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnlyManually) }
            };
            GamesUpdatesCBo.ItemsSource = updatePolicyOptions;

            var launcherUpdatePolicyOptions = new Dictionary<UpdatePolicy, string>
            {
                { UpdatePolicy.PlayniteLaunch, LocalizationManager.Instance.GetString(LOC.CommonCheckUpdatesEveryPlayniteStartup) },
                { UpdatePolicy.Day, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnceADay) },
                { UpdatePolicy.Week, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnceAWeek) },
                { UpdatePolicy.Month, LocalizationManager.Instance.GetString(LOC.CommonOnceAMonth) },
                { UpdatePolicy.ThreeMonths, LocalizationManager.Instance.GetString(LOC.CommonOnceEvery3Months) },
                { UpdatePolicy.SixMonths, LocalizationManager.Instance.GetString(LOC.CommonOnceEvery6Months) },
                { UpdatePolicy.Never, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnlyManually) }
            };
            LauncherUpdatesCBo.ItemsSource = launcherUpdatePolicyOptions;

            var autoClearOptions = new Dictionary<ClearCacheTime, string>
            {
                { ClearCacheTime.Day, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnceADay) },
                { ClearCacheTime.Week, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOptionOnceAWeek) },
                { ClearCacheTime.Month, LocalizationManager.Instance.GetString(LOC.CommonOnceAMonth) },
                { ClearCacheTime.ThreeMonths, LocalizationManager.Instance.GetString(LOC.CommonOnceEvery3Months) },
                { ClearCacheTime.SixMonths, LocalizationManager.Instance.GetString(LOC.CommonOnceEvery6Months) },
                { ClearCacheTime.Never, LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteSettingsPlaytimeImportModeNever) }
            };
            AutoClearCacheCBo.ItemsSource = autoClearOptions;

            troubleshootingInformation = new GogOssTroubleshootingInformation();
            if (Comet.IsInstalled)
            {
                var cometVersion = await Comet.GetCometVersion();
                if (!cometVersion.IsNullOrEmpty())
                {
                    troubleshootingInformation.CometVersion = cometVersion;
                    CometVersionTxt.Text = troubleshootingInformation.CometVersion;
                    if (new Version(cometVersion) <= new Version(0, 3, 2))
                    {
                        NotifyAchievementChk.Visibility = Visibility.Collapsed;
                    }
                }

                CometBinaryTxt.Text = troubleshootingInformation.CometBinary;
            }
            else
            {
                troubleshootingInformation.CometVersion = "Not%20installed";
                var cometFluentArgs = new Dictionary<string, IFluentType> { ["launcherName"] = (FluentString)"Comet" };
                CometVersionTxt.Text = LocalizationManager.Instance.GetString(LOC.CommonLauncherNotInstalled, cometFluentArgs);
                CometBinaryTxt.Text = LocalizationManager.Instance.GetString(LOC.CommonLauncherNotInstalled, cometFluentArgs);
                CheckForCometUpdatesBtn.Content = LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteInstallGame);
                OpenCometBinaryBtn.IsEnabled = false;
                EnableCometSupportChk.IsEnabled = false;
                CometUpdatesSP.IsEnabled = false;
            }

            troubleshootingInformation.GogdlVersion = "Not%20needed";
            PlayniteVersionTxt.Text = GogOssTroubleshootingInformation.PlayniteVersion;
            PluginVersionTxt.Text = troubleshootingInformation.PluginVersion;
            GamesInstallationPathTxt.Text = troubleshootingInformation.GamesInstallationPath;
            LogFilesPathTxt.Text = playniteAPI.Paths.ConfigurationPath;
            ReportBugHyp.NavigateUri = new Uri(
                $"https://github.com/hawkeye116477/playnite-gog-oss-plugin/issues/new?assignees=&labels=bug&projects=&template=bugs.yml&pluginV={troubleshootingInformation.PluginVersion}&playniteV={GogOssTroubleshootingInformation.PlayniteVersion}&cometV={troubleshootingInformation.CometVersion}&gogdlV={troubleshootingInformation.GogdlVersion}");

            if (playniteAPI.ApplicationSettings.PlaytimeImportMode == PlaytimeImportMode.Never)
            {
                SyncPlaytimeChk.IsEnabled = false;
            }

            var notificationPositionOptions = new Dictionary<string, string>
            {
                { "top_left", LocalizationManager.Instance.GetString(LOC.GogOssTopLeft) },
                { "top_right", LocalizationManager.Instance.GetString(LOC.GogOssTopRight) },
                { "bottom_left", LocalizationManager.Instance.GetString(LOC.GogOssBottomLeft) },
                { "bottom_right", LocalizationManager.Instance.GetString(LOC.GogOssBottomRight) },
            };
            NotificationPositionCBo.ItemsSource = notificationPositionOptions;
            if (!GalaxyOverlay.IsInstalled || !Comet.IsInstalled)
            {
                EnableOverlayChk.IsEnabled = false;
                OverlaySettingsSP.IsEnabled = false;
                OverlayUpdateBtn.Visibility = Visibility.Collapsed;
            }
        }


        private async void CheckForCometUpdatesBtn_Click(object sender, RoutedEventArgs e)
        {
            if (Comet.IsInstalled)
            {
                var versionInfoContent = await Comet.GetVersionInfoContent();
                if (versionInfoContent.Tag_name != null)
                {
                    var newVersion = versionInfoContent.Tag_name.Replace("v", "");
                    if (troubleshootingInformation.CometVersion != newVersion)
                    {
                        var newAsset = versionInfoContent.Assets.FirstOrDefault(a =>
                            a.Browser_download_url ==
                            $"https://github.com/imLinguin/comet/releases/download/{versionInfoContent.Tag_name}/comet-x86_64-pc-windows-msvc.exe");
                        if (newAsset != null)
                        {
                            var appsToUpdate = new Dictionary<string, UpdateInfo>();
                            var appTitle = "Comet";
                            var updateInfo = new UpdateInfo
                            {
                                Install_path = Path.GetDirectoryName(Comet.ClientInstallationPath),
                                Version = newVersion,
                                Download_size = newAsset.Size,
                                Disk_size = newAsset.Size,
                                DownloadItemType = DownloadItemType.Tools,
                                Title = appTitle,
                                OldVersion = troubleshootingInformation.CometVersion
                            };
                            appsToUpdate.Add("comet", updateInfo);
                            if (appsToUpdate.Count > 0)
                            {
                                Window window = playniteAPI.Dialogs.CreateWindow(new WindowCreationOptions
                                {
                                    ShowMaximizeButton = false,
                                });
                                window.DataContext = appsToUpdate;
                                window.Title = $"{LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteExtensionsUpdates)}";
                                window.Content = new GogOssUpdaterView();
                                window.Owner = playniteAPI.Dialogs.GetCurrentAppWindow();
                                window.SizeToContent = SizeToContent.WidthAndHeight;
                                window.MinWidth = 600;
                                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                                window.ShowDialog();
                            }
                        }
                    }
                    else
                    {
                        playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonNoUpdatesAvailable));
                    }
                }
                else
                {
                    playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteUpdateCheckFailMessage),
                        "Comet");
                }
            }
            else
            {
                GlobalCommands.NavigateUrl("https://github.com/hawkeye116477/playnite-gog-oss-plugin/wiki/Installation-of-needed-tools");
            }
        }

        private void CopyRawDataBtn_Click(object sender, RoutedEventArgs e)
        {
            var troubleshootingJSON = Serialization.ToJson(troubleshootingInformation, true);
            Clipboard.SetText(troubleshootingJSON);
        }

        private void OpenGamesInstallationPathBtn_Click(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(troubleshootingInformation.GamesInstallationPath))
            {
                ProcessStarter.StartProcess("explorer.exe", troubleshootingInformation.GamesInstallationPath);
            }
            else
            {
                playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.CommonPathNotExistsError));
            }
        }

        private void OpenCometBinaryBtn_Click(object sender, RoutedEventArgs e)
        {
            Comet.StartClient();
        }

        private void OpenLogFilesPathBtn_Click(object sender, RoutedEventArgs e)
        {
            ProcessStarter.StartProcess("explorer.exe", playniteAPI.Paths.ConfigurationPath);
        }

        private async void UpdateAuthStatus()
        {
            if (GogOssLibrary.GetSettings().ConnectAccount)
            {
                LoginBtn.IsEnabled = false;
                AuthStatusTB.Text = LocalizationManager.Instance.GetString(LOC.ThirdPartyGogLoginChecking);
                var clientApi = new GogAccountClient();
                var userLoggedIn = await clientApi.GetIsUserLoggedIn();
                if (userLoggedIn)
                {
                    var accountInfo = await clientApi.GetAccountInfo();
                    AuthStatusTB.Text = LocalizationManager.Instance.GetString(LOC.CommonSignedInAs,
                        new Dictionary<string, IFluentType> { ["userName"] = (FluentString)accountInfo.username });
                    LoginBtn.Content = LocalizationManager.Instance.GetString(LOC.CommonSignOut);
                    LoginBtn.IsChecked = true;
                    LoginAlternativeBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    AuthStatusTB.Text = LocalizationManager.Instance.GetString(LOC.ThirdPartyGogNotLoggedIn);
                    LoginBtn.Content = LocalizationManager.Instance.GetString(LOC.ThirdPartyGogAuthenticateLabel);
                    LoginBtn.IsChecked = false;
                    LoginAlternativeBtn.Visibility = Visibility.Visible;
                }

                LoginBtn.IsEnabled = true;
            }
            else
            {
                AuthStatusTB.Text = LocalizationManager.Instance.GetString(LOC.ThirdPartyGogNotLoggedIn);
                LoginBtn.IsEnabled = true;
            }
        }

        private async void LoginBtn_Click(object sender, RoutedEventArgs e)
        {
            using var view = playniteAPI.WebViews.CreateView(new WebViewSettings
            {
                WindowWidth = 580,
                WindowHeight = 700,
            });
            var clientApi = new GogAccountClient();
            var userLoggedIn = LoginBtn.IsChecked;
            if (!userLoggedIn == false)
            {
                try
                {
                    await clientApi.Login(view);
                }
                catch (Exception ex) when (!Debugger.IsAttached)
                {
                    playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.ThirdPartyGogNotLoggedInError), "");
                    logger.Error(ex, "Failed to authenticate user.");
                }

                UpdateAuthStatus();
            }
            else
            {
                var answer = playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonSignOutConfirm),
                    LocalizationManager.Instance.GetString(LOC.CommonSignOut), MessageBoxButton.YesNo);
                if (answer == MessageBoxResult.Yes)
                {
                    view.DeleteDomainCookies(".gog.com");
                    if (File.Exists(GogOss.TokensPath))
                    {
                        File.Delete(GogOss.TokensPath);
                    }

                    if (File.Exists(GogOss.EncryptedTokensPath))
                    {
                        File.Delete(GogOss.EncryptedTokensPath);
                    }

                    UpdateAuthStatus();
                }
                else
                {
                    LoginBtn.IsChecked = true;
                }
            }
        }

        private void GOGConnectAccountChk_Checked(object sender, RoutedEventArgs e)
        {
            UpdateAuthStatus();
        }


        private void GamesUpdatesCBo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selectedValue = (KeyValuePair<UpdatePolicy, string>)GamesUpdatesCBo.SelectedItem;
            if (selectedValue.Key == UpdatePolicy.Never)
            {
                AutoUpdateGamesChk.IsEnabled = false;
            }
            else
            {
                AutoUpdateGamesChk.IsEnabled = true;
            }
        }

        private void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
        {
            var result = playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonClearCacheConfirm),
                LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteSettingsClearCacheTitle), MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                GogOss.ClearCache();
            }
        }

        private void SyncGameSavesChk_Click(object sender, RoutedEventArgs e)
        {
            if (SyncGameSavesChk.IsChecked == true)
            {
                playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonSyncGameSavesWarn), "",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void MigrateGogBtn_Click(object sender, RoutedEventArgs e)
        {
            var result = playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationConfirm),
                LocalizationManager.Instance.GetString(LOC.CommonMigrateGamesOriginal), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.No)
            {
                return;
            }

            var originalPluginId = Guid.Parse("AEBE8B7C-6DC3-4A66-AF31-E7375C6B5E9E");
            GlobalProgressOptions globalProgressOptions =
                new GlobalProgressOptions(LocalizationManager.Instance.GetString(LOC.CommonMigratingGamesOriginal), false)
                { IsIndeterminate = false };
            playniteAPI.Dialogs.ActivateGlobalProgress(a =>
            {
                using (playniteAPI.Database.BufferedUpdate())
                {
                    var gamesToMigrate = playniteAPI.Database.Games
                                                    .Where(i => i.PluginId == originalPluginId && i.Source.Name == "GOG")
                                                    .ToList();
                    var migratedGames = 0;
                    var notMigratedGames = 0;
                    if (gamesToMigrate.Count > 0)
                    {
                        var iterator = 0;
                        a.ProgressMaxValue = gamesToMigrate.Count() + 1;
                        a.CurrentProgressValue = 0;
                        foreach (var game in gamesToMigrate.ToList())
                        {
                            iterator++;
                            var alreadyExists = playniteAPI.Database.Games.FirstOrDefault(i =>
                                i.GameId == game.GameId && i.PluginId == GogOssLibrary.Instance.Id);
                            if (alreadyExists == null)
                            {
                                game.PluginId = GogOssLibrary.Instance.Id;
                                playniteAPI.Database.Games.Update(game);
                                migratedGames += 1;
                                a.CurrentProgressValue = iterator;
                            }
                            else
                            {
                                notMigratedGames += 1;
                            }
                        }

                        a.CurrentProgressValue = gamesToMigrate.Count() + 1;
                        if (migratedGames > 0)
                        {
                            playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationCompleted),
                                LocalizationManager.Instance.GetString(LOC.CommonMigrateGamesOriginal), MessageBoxButton.OK,
                                MessageBoxImage.Information);
                            logger.Info($"Successfully migrated {migratedGames} game(s) from GOG to GOG OSS.");
                        }

                        if (notMigratedGames > 0)
                        {
                            logger.Warn($"{notMigratedGames} games were skipped, cuz already exist at GOG OSS plugin.");
                        }

                        if (migratedGames == 0)
                        {
                            playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationNoGames));
                        }
                    }
                    else
                    {
                        a.ProgressMaxValue = 1;
                        a.CurrentProgressValue = 1;
                        playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationNoGames));
                    }
                }
            }, globalProgressOptions);
        }

        private void MigrateRevertGogBtn_Click(object sender, RoutedEventArgs e)
        {
            var commonFluentArgs = new Dictionary<string, IFluentType>
            {
                { "pluginShortName", (FluentString)"GOG" },
                { "originalPluginShortName", (FluentString)"GOG OSS" },
            };

            var result = playniteAPI.Dialogs.ShowMessage(
                LocalizationManager.Instance.GetString(LOC.CommonMigrationConfirm, commonFluentArgs),
                LocalizationManager.Instance.GetString(LOC.CommonRevertMigrateGames), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.No)
            {
                return;
            }
            var originalPluginId = Guid.Parse("AEBE8B7C-6DC3-4A66-AF31-E7375C6B5E9E");
            GlobalProgressOptions globalProgressOptions =
                new GlobalProgressOptions(LocalizationManager.Instance.GetString(LOC.CommonRevertMigratingGames), false)
                { IsIndeterminate = false };
            playniteAPI.Dialogs.ActivateGlobalProgress(a =>
            {
                using (playniteAPI.Database.BufferedUpdate())
                {
                    var gamesToMigrate = playniteAPI.Database.Games.Where(i => i.PluginId == GogOssLibrary.Instance.Id).ToList();
                    var migratedGames = 0;
                    var notMigratedGames = 0;
                    if (gamesToMigrate.Count > 0)
                    {
                        var iterator = 0;
                        a.ProgressMaxValue = gamesToMigrate.Count() + 1;
                        a.CurrentProgressValue = 0;
                        foreach (var game in gamesToMigrate.ToList())
                        {
                            iterator++;
                            var alreadyExists = playniteAPI.Database.Games.FirstOrDefault(i =>
                                i.GameId == game.GameId && i.PluginId == originalPluginId);
                            if (alreadyExists == null)
                            {
                                game.PluginId = originalPluginId;
                                playniteAPI.Database.Games.Update(game);
                                migratedGames += 1;
                                a.CurrentProgressValue = iterator;
                            }
                            else
                            {
                                notMigratedGames += 1;
                            }
                        }

                        a.CurrentProgressValue = gamesToMigrate.Count() + 1;
                        if (migratedGames > 0)
                        {
                            playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationCompleted),
                                LocalizationManager.Instance.GetString(LOC.CommonRevertMigrateGames), MessageBoxButton.OK,
                                MessageBoxImage.Information);
                            logger.Info($"Successfully migrated {migratedGames} game(s) from GOG OSS to GOG.");
                        }
                        if (notMigratedGames > 0)
                        {
                            logger.Warn($"{notMigratedGames} games were skipped, cuz already exist at original GOG plugin.");
                        }

                        if (migratedGames == 0)
                        {
                            playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationNoGames));
                        }
                    }
                    else
                    {
                        a.ProgressMaxValue = 1;
                        a.CurrentProgressValue = 1;
                        playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.CommonMigrationNoGames));
                    }
                }
            }, globalProgressOptions);
        }

        private void OverlayInstallBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!Comet.IsInstalled)
            {
                var playniteAPI = API.Instance;
                var options = new List<MessageBoxOption>
                {
                    new MessageBoxOption(LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteInstallGame)),
                    new MessageBoxOption(LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteOkLabel)),
                };
                var cometFluentArgs = new Dictionary<string, IFluentType> { ["launcherName"] = (FluentString)"Comet" };
                var result = playniteAPI.Dialogs.ShowMessage(
                    LocalizationManager.Instance.GetString(LOC.CommonLauncherNotInstalled, cometFluentArgs), "GOG OSS library integration",
                    MessageBoxImage.Information, options);
                if (result == options[0])
                {
                    GlobalCommands.NavigateUrl(
                        "https://github.com/hawkeye116477/playnite-gog-oss-plugin/wiki/Installation-of-needed-tools#comet-needed-for-leaderboards-multiplayer-and-achievements");
                }
            }

            var window = playniteAPI.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMaximizeButton = false
            });
            var overlayFluentArgs = new Dictionary<string, IFluentType> { ["overlayName"] = (FluentString)"Galaxy" };
            var overlayFullName = LocalizationManager.Instance.GetString(LOC.CommonOverlay, overlayFluentArgs);
            window.Title = overlayFullName;
            var installProperties = new DownloadProperties { downloadAction = DownloadAction.Install, os = "windows" };
            var installData = new DownloadManagerData.Download
            {
                name = overlayFullName,
                gameID = "galaxy-overlay",
                downloadProperties = installProperties,
                downloadItemType = DownloadItemType.Overlay
            };
            var installDataList = new List<DownloadManagerData.Download>
            {
                installData
            };
            window.DataContext = installDataList;
            window.Content = new GogOssGameInstallerView();
            window.Owner = playniteAPI.Dialogs.GetCurrentAppWindow();
            window.SizeToContent = SizeToContent.Height;
            window.Width = 600;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowDialog();
        }

        private void OverlayUninstallBtn_Click(object sender, RoutedEventArgs e)
        {
            var playniteAPI = API.Instance;
            var overlayName = LocalizationManager.Instance.GetString(LOC.CommonOverlay,
                new Dictionary<string, IFluentType> { ["overlayName"] = (FluentString)"Galaxy" });
            var result = MessageCheckBoxDialog.ShowMessage(LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteUninstallGame),
                LocalizationManager.Instance.GetString(LOC.CommonUninstallGameConfirm,
                    new Dictionary<string, IFluentType> { ["gameTitle"] = (FluentString)overlayName }),
                LocalizationManager.Instance.GetString(LOC.CommonRemoveGameLaunchSettings), MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result.Result)
            {
                GlobalProgressOptions globalProgressOptions =
                    new GlobalProgressOptions($"{LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteUninstalling)}... ", false);
                bool uninstalled = false;

                playniteAPI.Dialogs.ActivateGlobalProgress(a =>
                {
                    a.IsIndeterminate = false;
                    a.ProgressMaxValue = 1;
                    a.CurrentProgressValue = 0;
                    try
                    {
                        var overlayInfo = GalaxyOverlay.GetInstalledInfo();
                        var overlayInstallPath = overlayInfo.install_path;
                        if (Directory.Exists(overlayInstallPath))
                        {
                            Directory.Delete(overlayInstallPath, true);
                        }

                        var overlayInstalledFilePath =
                            Path.Combine(GogOssLibrary.Instance.GetPluginUserDataPath(), "overlay_installed.json");
                        if (File.Exists(overlayInstalledFilePath))
                        {
                            File.Delete(overlayInstalledFilePath);
                        }

                        uninstalled = true;
                    }
                    catch (Exception ex)
                    {
                        logger.Error(ex, "An error occured during uninstalling Galaxy Overlay");
                        uninstalled = false;
                    }

                    a.CurrentProgressValue = 1;
                }, globalProgressOptions);

                if (uninstalled)
                {
                    playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonUninstallSuccess,
                        new Dictionary<string, IFluentType> { ["appName"] = (FluentString)overlayName }));
                }

                OverlayUninstallBtn.Visibility = Visibility.Collapsed;
                OverlayInstallBtn.Visibility = Visibility.Visible;
                OverlayUpdateBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void OverlayUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            var appsToUpdate = new Dictionary<string, UpdateInfo>();
            GlobalProgressOptions updateCheckProgressOptions =
                new(LocalizationManager.Instance.GetString(LOC.CommonCheckingForUpdates), false)
                { IsIndeterminate = true };
            playniteAPI.Dialogs.ActivateGlobalProgress(async a =>
            {
                try
                {
                    var overlayInstalledInfo = GalaxyOverlay.GetInstalledInfo();
                    var oldOverlayVersion = overlayInstalledInfo.overlay_version;
                    var oldWebVersion = overlayInstalledInfo.web_version;
                    var overlayManifest = await GogOss.GetOverlayManifest();
                    if (oldOverlayVersion != overlayManifest.overlayVersion || oldWebVersion != overlayManifest.webVersion)
                    {
                        double downloadSizeNumber = 0;
                        foreach (var file in overlayManifest.files)
                        {
                            downloadSizeNumber += file.size;
                        }

                        var updateInfo = new UpdateInfo
                        {
                            Os = overlayInstalledInfo.platform,
                            Install_path = overlayInstalledInfo.install_path,
                            Version = overlayManifest.overlayVersion,
                            Download_size = downloadSizeNumber,
                            DownloadItemType = DownloadItemType.Overlay,
                            Title = $"{LocalizationManager.Instance.GetString(LOC.CommonOverlay)}",
                            OldVersion = oldOverlayVersion
                        };
                        appsToUpdate.Add("galaxy-overlay", updateInfo);
                    }
                }
                catch (Exception ex)
                {
                    logger.Error(ex, "An error occured during checking for overlay update");
                }
            }, updateCheckProgressOptions);
            if (appsToUpdate.Count > 0)
            {
                Window window = playniteAPI.Dialogs.CreateWindow(new WindowCreationOptions
                {
                    ShowMaximizeButton = false,
                });
                window.DataContext = appsToUpdate;
                window.Title = $"{LocalizationManager.Instance.GetString(LOC.ThirdPartyPlayniteExtensionsUpdates)}";
                window.Content = new GogOssUpdaterView();
                window.Owner = playniteAPI.Dialogs.GetCurrentAppWindow();
                window.SizeToContent = SizeToContent.WidthAndHeight;
                window.MinWidth = 600;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                window.ShowDialog();
            }
            else
            {
                playniteAPI.Dialogs.ShowMessage(LocalizationManager.Instance.GetString(LOC.CommonNoUpdatesAvailable));
            }
        }

        private void CdnOrderBtn_Click(object sender, RoutedEventArgs e)
        {
            var cdnView = new GogOssCdnOrderView();

            Window window = playniteAPI.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMaximizeButton = false,
            });
            window.Title = $"{LocalizationManager.Instance.GetString(LOC.GogOssCdnOrder)}";
            window.Content = cdnView;
            window.Owner = playniteAPI.Dialogs.GetCurrentAppWindow();
            window.SizeToContent = SizeToContent.WidthAndHeight;
            window.MinWidth = 600;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            bool? cdnSettingsApplied = window.ShowDialog();
            if (cdnSettingsApplied == true)
            {
                CdnOrderTxt.Text = string.Join(", ", cdnView.CdnOrder);
            }
        }

        private void LoginAlternativeBtn_Click(object sender, RoutedEventArgs e)
        {
            var window = playniteAPI.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMaximizeButton = false
            });
            window.Title = LocalizationManager.Instance.GetString(LOC.CommonAuthenticateAlternativeLabel);
            window.Content = new GogOssAlternativeAuthView();
            window.Owner = playniteAPI.Dialogs.GetCurrentAppWindow();
            window.SizeToContent = SizeToContent.Height;
            window.Width = 600;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var result = window.ShowDialog();
            if (result == true)
            {
                UpdateAuthStatus();
            }
        }
    }
}