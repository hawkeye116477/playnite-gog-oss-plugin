using GogOssLibraryNS.Models;
using GogOssLibraryNS.Services;
using Playnite.Common;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CommonPlugin;

namespace GogOssLibraryNS
{
    public class PendingPlaytimeData
    {
        public Dictionary<string, string> Games { get; set; }
        public Dictionary<string, List<PlaytimePayload>> Sessions { get; set; }
    }

    public static class GogOssPendingPlaytime
    {
        public static CommonHelpers commonHelpers { get; set; } = new CommonHelpers(GogOssLibrary.Instance);

        public static PendingPlaytimeData LoadPendingPlaytime()
        {
            return PendingPlaytime.LoadPendingPlaytime<PendingPlaytimeData>(GogOssLibrary.Instance.GetPluginUserDataPath());
        }

        public static void SavePendingPlaytime(PendingPlaytimeData pendingPlaytimeData)
        {
            PendingPlaytime.SavePendingPlaytime(pendingPlaytimeData, GogOssLibrary.Instance.GetPluginUserDataPath());
        }

        public static async Task UploadPendingPlaytime()
        {
            var accountApi = new GogAccountClient();
            var clientApi = new GogApiClient();

            if (!GogOssLibrary.Instance.uploadPendingPlaytimeActive && await accountApi.GetIsUserLoggedIn())
            {
                GogOssLibrary.Instance.uploadPendingPlaytimeActive = true;
                bool changesDone = false;
                var pendingPlaytimeData = LoadPendingPlaytime();
                if (pendingPlaytimeData.Sessions?.Count > 0)
                {
                    foreach (var gameSessions in pendingPlaytimeData.Sessions.ToDictionary(e => e.Key, e => e.Value))
                    {
                        if (gameSessions.Value != null)
                        {
                            foreach (var gameSession in gameSessions.Value)
                            {
                                var uploaded = clientApi.UploadPlaytime(gameSession.time, gameSessions.Key, pendingPlaytimeData.Games[gameSessions.Key]);
                                if (uploaded)
                                {
                                    pendingPlaytimeData.Sessions[gameSessions.Key].Remove(gameSession);
                                    changesDone = true;
                                }
                            }
                            if (gameSessions.Value == null || gameSessions.Value.Count == 0)
                            {
                                pendingPlaytimeData.Sessions.Remove(gameSessions.Key);
                                pendingPlaytimeData.Games.Remove(gameSessions.Key);
                                changesDone = true;
                            }
                        }
                    }
                    if (changesDone)
                    {
                        SavePendingPlaytime(pendingPlaytimeData);
                    }
                }
            }
        }

    }
}
