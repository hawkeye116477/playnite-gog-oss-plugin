using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web;
using CommonPlugin;
using GogOssLibraryNS.Models;
using Playnite.Common;
using Playnite.SDK;
using Playnite.SDK.Data;
using PlayniteExtensions.Common;

namespace GogOssLibraryNS.Services
{
    public class GogAccountClient
    {
        private ILogger logger = LogManager.GetLogger();
        private readonly static string clientId = "46899977096215655";
        private string clientSecret = "9d85c43b1482497dbbce61f6e4aa173a433796eeae2ca8c5f6129f2dc4de46d9";
        private readonly string tokenUrl = "https://auth.gog.com/token?";
        private static readonly RetryHandler retryHandler = new(new HttpClientHandler());
        private readonly HttpClient httpClient = new(retryHandler);

        public GogAccountClient()
        {
        }

        public async Task<bool> GetIsUserLoggedIn()
        {
            var account = await GetAccountInfo();
            return account?.isLoggedIn ?? false;
        }

        public static Dictionary<string, string> LoginUrlParams
        {
            get
            {
                return new Dictionary<string, string>
                {
                    { "client_id", clientId },
                    { "layout", "galaxy" },
                    { "redirect_uri", "https://embed.gog.com/on_login_success?origin=client" },
                    { "response_type", "code" }
                };
            }
        }

        public static string LoginUrl
        {
            get
            {
                return FormatUrl(LoginUrlParams, "https://auth.gog.com/auth?");
            }
        }
        public static string FormatUrl(IDictionary<string, string> dict, string url)
        {
            var uriBuilder = new UriBuilder(url);
            var query = HttpUtility.ParseQueryString(uriBuilder.Query);
            foreach (var item in dict)
            {
                query.Add(item.Key, item.Value);
            }

            uriBuilder.Query = query.ToString();
            return uriBuilder.Uri.AbsoluteUri;
        }

        public async Task Login(IPlayniteAPI playniteAPI)
        {
            var loggedIn = false;
            var authRedirectUrl = "";

            using var webView = playniteAPI.WebViews.CreateView(new WebViewSettings
            {
                WindowWidth = 580,
                WindowHeight = 700,
            });
            webView.LoadingChanged += (s, e) =>
            {
                var address = webView.GetCurrentAddress();
                if (address.StartsWith(LoginUrlParams["redirect_uri"]))
                {
                    authRedirectUrl = address;
                    loggedIn = true;
                    webView.Close();
                }
            };
            webView.DeleteDomainCookies(".gog.com");
            webView.Navigate(LoginUrl);
            webView.OpenDialog();

            if (loggedIn)
            {
                await AuthenticateUsingAuthCode(authRedirectUrl);
            }
        }

        public async Task AuthenticateUsingAuthCode(string url)
        {
            var redirectUri = new Uri(url);
            string authorizationCode = HttpUtility.ParseQueryString(redirectUri.Query)?.Get("code");
            if (authorizationCode.IsNullOrEmpty())
            {
                logger.Error("Can't get auth code from GOG");
                return;
            }
            var urlParams = new Dictionary<string, string>
            {
                { "client_id", clientId },
                { "client_secret", clientSecret },
                { "grant_type", "authorization_code" },
                { "redirect_uri", "https://embed.gog.com/on_login_success?origin=client" },
                { "code",  authorizationCode }
            };
            var newTokenUrl = FormatUrl(urlParams, tokenUrl);
            try
            {
                using var response = await httpClient.GetAsync(newTokenUrl);
                var responseContent = await response.Content.ReadAsStringAsync();
                var responseJson = Serialization.FromJson<TokenResponse.TokenResponsePart>(responseContent);
                DateTimeOffset now = DateTime.UtcNow;
                responseJson.loginTime = now.ToUnixTimeSeconds();
                var tokenResponse = new TokenResponse
                {
                    client_id = new Dictionary<string, TokenResponse.TokenResponsePart>()
                };
                tokenResponse.client_id.Add(clientId, responseJson);
                var strConf = Serialization.ToJson(tokenResponse.client_id);
                FileSystem.CreateDirectory(Path.GetDirectoryName(GogOss.EncryptedTokensPath));
                Encryption.EncryptToFile(GogOss.EncryptedTokensPath, strConf, Encoding.UTF8,
                    WindowsIdentity.GetCurrent().User.Value);
            }
            catch (Exception ex)
            {
                logger.Error($"Failed to authenticate with GOG. Error: {ex}");
            }
        }

        public async Task<bool> RenewTokens(string refreshToken)
        {
            httpClient.DefaultRequestHeaders.Clear();

            var urlParams = new Dictionary<string, string>
            {
                { "client_id", clientId },
                { "client_secret", clientSecret },
                { "grant_type", "refresh_token" },
                { "refresh_token", refreshToken }
            };
            var newTokenUrl = FormatUrl(urlParams, tokenUrl);

            try
            {
                using var response = await httpClient.GetAsync(newTokenUrl);
                response.EnsureSuccessStatusCode();
                var responseContent = await response.Content.ReadAsStringAsync();
                var responseJson = Serialization.FromJson<TokenResponse.TokenResponsePart>(responseContent);
                DateTimeOffset now = DateTime.UtcNow;
                responseJson.loginTime = now.ToUnixTimeSeconds();
                var tokenResponse = new TokenResponse
                {
                    client_id = new Dictionary<string, TokenResponse.TokenResponsePart>()
                };
                tokenResponse.client_id.Add(clientId, responseJson);
                var strConf = Serialization.ToJson(tokenResponse.client_id);
                var tokenFullPath = Path.GetDirectoryName(GogOss.EncryptedTokensPath);
                if (!Directory.Exists(tokenFullPath))
                {
                    FileSystem.CreateDirectory(tokenFullPath);
                }

                Encryption.EncryptToFile(GogOss.EncryptedTokensPath, strConf, Encoding.UTF8,
                    WindowsIdentity.GetCurrent().User.Value);
                return true;
            }
            catch (Exception ex)
            {
                logger.Error($"Failed to renew tokens: {ex}.");
                return false;
            }
        }

        public async Task<AccountBasicResponse> GetAccountInfo()
        {
            var accountInfo = new AccountBasicResponse();
            var tokens = LoadTokens();
            if (tokens == null)
            {
                return accountInfo;
            }
            var tokenLastUpdateTime = File.GetLastWriteTimeUtc(GogOss.EncryptedTokensPath);
            if (File.Exists(GogOss.TokensPath))
            {
                tokenLastUpdateTime = File.GetLastWriteTimeUtc(GogOss.TokensPath);
            }

            var tokenExpirySeconds = tokens.expires_in;
            DateTime tokenExpiryTime = tokenLastUpdateTime.AddSeconds(tokenExpirySeconds);
            if (DateTime.UtcNow > tokenExpiryTime && !tokens.refresh_token.IsNullOrEmpty())
            {
                var renewSuccess = await RenewTokens(tokens.refresh_token);
                if (renewSuccess)
                {
                    tokens = LoadTokens();
                }
                else
                {
                    return accountInfo;
                }
            }

            httpClient.DefaultRequestHeaders.Clear();
            httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {tokens.access_token}");
            try
            {
                using var response = await httpClient.GetAsync(@"https://menu.gog.com/v1/account/basic");
                if (!response.IsSuccessStatusCode && response.StatusCode == HttpStatusCode.Unauthorized && !tokens.refresh_token.IsNullOrEmpty())
                {
                    var renewSuccess = await RenewTokens(tokens.refresh_token);
                    if (renewSuccess)
                    {
                        return await GetAccountInfo();
                    }
                }
                else if (!response.IsSuccessStatusCode)
                {
                    throw new Exception(await response.Content.ReadAsStringAsync());
                }
                var stringInfo = await response.Content.ReadAsStringAsync();
                accountInfo = Serialization.FromJson<AccountBasicResponse>(stringInfo);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Can't get GOG account info");
            }

            return accountInfo;
        }

        public TokenResponse.TokenResponsePart LoadTokens()
        {
            if (File.Exists(GogOss.TokensPath))
            {
                var tokensTxt = File.ReadAllText(GogOss.TokensPath);
                Encryption.EncryptToFile(GogOss.EncryptedTokensPath, tokensTxt, Encoding.UTF8,
                    WindowsIdentity.GetCurrent().User.Value);
                File.Delete(GogOss.TokensPath);
            }

            if (File.Exists(GogOss.EncryptedTokensPath))
            {
                try
                {
                    var jsonResponse = Serialization.FromJson<Dictionary<string, TokenResponse.TokenResponsePart>>(
                        Encryption.DecryptFromFile(GogOss.EncryptedTokensPath, Encoding.UTF8,
                            WindowsIdentity.GetCurrent().User.Value));
                    var firstKey = jsonResponse.First().Value;
                    return firstKey;
                }
                catch (Exception e)
                {
                    logger.Error(e, "Failed to load saved tokens.");
                }
            }

            return null;
        }

        public async Task<List<LibraryGameResponse>> GetOwnedGames(AccountBasicResponse account)
        {
            var baseUrl = @"https://www.gog.com/u/{0}/games/stats?sort=recent_playtime&order=desc&page={1}";
            var stringLibContent = string.Empty;
            var games = new List<LibraryGameResponse>();

            var tokens = LoadTokens();
            httpClient.DefaultRequestHeaders.Clear();
            httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {tokens.access_token}");
            try
            {
                var url = string.Format(baseUrl, account.username, 1);
                using var response = await httpClient.GetAsync(url);
                if (response.IsSuccessStatusCode)
                {
                    stringLibContent = await response.Content.ReadAsStringAsync();
                    var libraryData = Serialization.FromJson<PagedResponse<LibraryGameResponse>>(stringLibContent);
                    if (libraryData == null)
                    {
                        logger.Error("GOG library content is empty.");
                        return null;
                    }

                    games.AddRange(libraryData._embedded.items);
                    if (libraryData.pages > 1)
                    {
                        for (int i = 2; i <= libraryData.pages; i++)
                        {
                            using var nextResponse = await httpClient.GetAsync(url);
                            if (nextResponse.IsSuccessStatusCode)
                            {
                                stringLibContent = await nextResponse.Content.ReadAsStringAsync();
                                var pageData = Serialization.FromJson<PagedResponse<LibraryGameResponse>>(stringLibContent);
                                games.AddRange(pageData._embedded.items);
                            }
                        }
                    }
                }

                return games;
            }
            catch (Exception e)
            {
                logger.Error(e, $"Failed to library from new API for account {account.username}, falling back to legacy.");
                logger.Debug(stringLibContent);
                return await GetOwnedGames();
            }
        }

        public async Task<List<LibraryGameResponse>> GetOwnedGames()
        {
            var games = new List<LibraryGameResponse>();
            bool includeHiddenGames = GogOssLibrary.GetSettings().ImportHiddenGames;
            var hiddenFlag = "hiddenFlag=0&";
            if (includeHiddenGames)
            {
                hiddenFlag = "";
            }

            var baseUrl = $"https://www.gog.com/account/getFilteredProducts?{hiddenFlag}mediaType=1&page={{0}}&sortBy=title";

            var tokens = LoadTokens();
            httpClient.DefaultRequestHeaders.Clear();
            httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {tokens.access_token}");
            using var response = await httpClient.GetAsync(string.Format(baseUrl, 1));

            if (response.IsSuccessStatusCode)
            {
                var gamesList = await response.Content.ReadAsStringAsync();
                var libraryData = new GetOwnedGamesResult();
                if (!gamesList.IsNullOrWhiteSpace() && Serialization.TryFromJson(gamesList, out GetOwnedGamesResult newLibraryData))
                {
                    libraryData = newLibraryData;
                }
                else
                {
                    logger.Error("GOG library content is empty.");
                    return null;
                }

                games.AddRange(libraryData.products.Select(a => new LibraryGameResponse
                {
                    game = new LibraryGameResponse.Game
                    {
                        id = a.id.ToString(),
                        title = a.title,
                        url = a.url,
                        image = a.image,
                        isHidden = a.isHidden,
                    }
                }));

                if (libraryData.totalPages > 1)
                {
                    for (int i = 2; i <= libraryData.totalPages; i++)
                    {
                        using var nextResponse = await httpClient.GetAsync(string.Format(baseUrl, i));
                        if (nextResponse.IsSuccessStatusCode)
                        {
                            gamesList = await nextResponse.Content.ReadAsStringAsync();
                            var pageData = libraryData = Serialization.FromJson<GetOwnedGamesResult>(gamesList);
                            games.AddRange(pageData.products.Select(a => new LibraryGameResponse
                            {
                                game = new LibraryGameResponse.Game
                                {
                                    id = a.id.ToString(),
                                    title = a.title,
                                    url = a.url,
                                    image = a.image,
                                    isHidden = a.isHidden,
                                }
                            }));
                        }
                    }
                }
            }

            bool excludeGoodie = true;
            if (excludeGoodie)
            {
                games.RemoveAll(a => a.game.title.Contains("goodie", StringComparison.OrdinalIgnoreCase));
            }

            return games;
        }

        public async Task<List<int>> GetOwnedIds()
        {
            var ownedItems = new GogOwned();
            var ownedList = ownedItems.owned;
            if (await GetIsUserLoggedIn())
            {
                var tokens = LoadTokens();
                var request = new HttpRequestMessage(HttpMethod.Get, @"https://embed.gog.com/user/data/games");
                request.Headers.Add("Authorization", $"Bearer {tokens.access_token}");
                request.Headers.Add("User-Agent", GogDownloadApi.UserAgent);
                using var response = await httpClient.SendAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    var content = await response.Content.ReadAsStringAsync();
                    if (!string.IsNullOrWhiteSpace(content))
                    {
                        var responseJson = Serialization.FromJson<GogOwned>(content);
                        if (responseJson.owned != null && responseJson.owned.Count > 0)
                        {
                            ownedList = responseJson.owned;
                        }
                    }
                }
            }

            return ownedList;
        }

        public async Task<LibraryGameDetailsResponse> GetOwnedGameDetails(string gameId)
        {
            try
            {
                var tokens = LoadTokens();
                httpClient.DefaultRequestHeaders.Clear();
                httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {tokens.access_token}");
                using var response = await httpClient.GetAsync($@"https://www.gog.com/account/gameDetails/{gameId}.json");
                response.EnsureSuccessStatusCode();
                var stringInfo = await response.Content.ReadAsStringAsync();
                return Serialization.FromJson<LibraryGameDetailsResponse>(stringInfo);
            }
            catch (Exception ex)
            {
                logger.Error($"An error occurred when fetching owned game details: {ex}");
            }

            return new LibraryGameDetailsResponse();
        }
    }
}