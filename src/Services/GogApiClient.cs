using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using CommonPlugin;
using GogOssLibraryNS.Models;
using Linguini.Shared.Types.Bundle;
using Playnite.Common.Web;
using Playnite.SDK;
using Playnite.SDK.Data;

namespace GogOssLibraryNS.Services
{
    public class GogApiClient
    {
        private ILogger logger = LogManager.GetLogger();
        private IPlayniteAPI playniteAPI = API.Instance;
        private static readonly RetryHandler retryHandler = new(new HttpClientHandler());
        private readonly HttpClient httpClient = new(retryHandler);

        public StorePageResult.ProductDetails GetGameStoreData(string gameUrl)
        {
            string[] data;

            try
            {
                data = HttpDownloader.DownloadString(gameUrl, new List<Cookie> { new Cookie("gog_lc", GogOss.EnStoreLocaleString) })
                                     .Split('\n');
            }
            catch (WebException)
            {
                return null;
            }

            var dataStarted = false;
            var stringData = string.Empty;
            foreach (var line in data)
            {
                var trimmed = line.TrimStart();
                if (line.TrimStart().StartsWith("window.productcardData"))
                {
                    dataStarted = true;
                    stringData = trimmed.Substring(25).TrimEnd(';');
                    continue;
                }

                if (line.TrimStart().StartsWith("window.activeFeatures"))
                {
                    var desData = Serialization.FromJson<StorePageResult>(stringData.TrimEnd(';'));
                    if (desData.cardProduct == null)
                    {
                        return null;
                    }

                    return desData.cardProduct;
                }

                if (dataStarted)
                {
                    stringData += trimmed;
                }
            }

            logger.Warn("Failed to get store data from page, no data found. " + gameUrl);
            return null;
        }

        public ProductApiDetail GetGameDetails(string id, string locale = "en")
        {
            var baseUrl = @"https://api.gog.com/products/{0}?expand=description&locale={1}";

            try
            {
                var stringData = HttpDownloader.DownloadString(string.Format(baseUrl, id, locale),
                    new List<Cookie> { new Cookie("gog_lc", GogOss.EnStoreLocaleString) });
                return Serialization.FromJson<ProductApiDetail>(stringData);
            }
            catch (WebException exc)
            {
                logger.Warn(exc, "Failed to download GOG game details for " + id);
                return null;
            }
        }

        public List<StoreGamesFilteredListResponse.Product> GetStoreSearch(string searchTerm)
        {
            var baseUrl = @"https://www.gog.com/games/ajax/filtered?limit=20&search={0}";
            var url = string.Format(baseUrl, WebUtility.UrlEncode(searchTerm));

            try
            {
                var stringData = HttpDownloader.DownloadString(url);
                return Serialization.FromJson<StoreGamesFilteredListResponse>(stringData)?.products;
            }
            catch (WebException exc)
            {
                logger.Warn(exc, "Failed to get GOG store search data for " + searchTerm);
                return null;
            }
        }

        public bool UploadPlaytime(double sessionLength, string gameId, string gameTitle)
        {
            GlobalProgressOptions globalProgressOptions = new GlobalProgressOptions(
                       LocalizationManager.Instance.GetString(LOC.CommonUploadingPlaytime,
                           new Dictionary<string, IFluentType> { ["gameTitle"] = (FluentString)gameTitle }), false);
            bool canUploadPlaytime = false;
            playniteAPI.Dialogs.ActivateGlobalProgress(async a =>
            {
                a.IsIndeterminate = true;

                PlaytimePayload playtimePayload = new();
                DateTimeOffset now = DateTime.UtcNow;
                var totalSeconds = sessionLength;
                var startTime = now.AddSeconds(-totalSeconds);
                playtimePayload.session_date = startTime.ToUnixTimeSeconds();
                TimeSpan totalTimeSpan = TimeSpan.FromSeconds(totalSeconds);
                playtimePayload.time = totalTimeSpan.Minutes;

                var gogAccountClient = new GogAccountClient();
                var accountInfo = await gogAccountClient.GetAccountInfo();
                if (playtimePayload.time > 0)
                {
                    if (accountInfo.isLoggedIn)
                    {
                        var tokens = gogAccountClient.LoadTokens();
                        var uri = $"https://gameplay.gog.com/games/{gameId}/users/{tokens.user_id}/sessions";
                        var playtimeJson = Serialization.ToJson(playtimePayload);
                        var content = new StringContent(playtimeJson, Encoding.UTF8, "application/json");

                        var request = new HttpRequestMessage(HttpMethod.Post, uri)
                        {
                            Content = content
                        };
                        request.Headers.Add("Authorization", $"Bearer {tokens.access_token}");
                        request.Headers.Add("User-Agent", GogOssCloud.UserAgent);
                        try
                        {
                            using var response = await httpClient.SendAsync(request);
                            response.EnsureSuccessStatusCode();
                            canUploadPlaytime = true;
                        }
                        catch (Exception ex)
                        {
                            playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(
                                LOC.CommonUploadPlaytimeError,
                                new Dictionary<string, IFluentType> { ["gameTitle"] = (FluentString)gameTitle }));
                            logger.Error(ex, "An error occured during uploading playtime to the cloud.");
                        }

                    }
                    else
                    {
                        playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.ThirdPartyGogNotLoggedInError),
                            "");
                        logger.Error("Can't upload playtime, because user is not authenticated.");
                    }
                    if (!canUploadPlaytime)
                    {
                        var pendingPlaytimeData = GogOssPendingPlaytime.LoadPendingPlaytime();
                        pendingPlaytimeData.Sessions ??= new();
                        if (!pendingPlaytimeData.Sessions.ContainsKey(gameId))
                        {
                            pendingPlaytimeData.Sessions.Add(gameId, new List<PlaytimePayload>());
                        }
                        var currentGameSessions = pendingPlaytimeData.Sessions[gameId];
                        var session = playtimePayload;
                        currentGameSessions.AddMissing(session);
                        pendingPlaytimeData.Games ??= new();
                        if (!pendingPlaytimeData.Games.ContainsKey(gameId))
                        {
                            pendingPlaytimeData.Games.Add(gameId, gameTitle);
                        }
                        GogOssPendingPlaytime.SavePendingPlaytime(pendingPlaytimeData);
                    }
                }
            }, globalProgressOptions);
            return canUploadPlaytime;
        }
    }
}