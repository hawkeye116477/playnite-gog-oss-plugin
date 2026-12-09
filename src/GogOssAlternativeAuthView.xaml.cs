using CommonPlugin;
using GogOssLibraryNS.Services;
using Playnite.Common;
using Playnite.SDK;
using System;
using System.Web;
using System.Windows;
using System.Windows.Controls;

namespace GogOssLibraryNS
{
    /// <summary>
    /// Logika interakcji dla klasy GogOssAlternativeAuthView.xaml
    /// </summary>
    public partial class GogOssAlternativeAuthView : UserControl
    {
        private IPlayniteAPI playniteAPI = API.Instance;
        private ILogger logger = LogManager.GetLogger();
        public Window AlternativeAuthWindow => Window.GetWindow(this);
        public GogOssAlternativeAuthView()
        {
            InitializeComponent();
        }

        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            CommonHelpers.SetControlBackground(this);
            AuthLinkTxt.Text = GogAccountClient.LoginUrl;
        }

        private void CopyBtn_Click(object sender, RoutedEventArgs e)
        {
            AuthLinkTxt.Focus();
            AuthLinkTxt.SelectAll();
            Clipboard.SetText(AuthLinkTxt.Text);
        }

        private void OpenBtn_Click(object sender, RoutedEventArgs e)
        {
            ProcessStarter.StartUrl(GogAccountClient.LoginUrl);
        }

        private async void AuthBtn_Click(object sender, RoutedEventArgs e)
        {
            var clientApi = new GogAccountClient();
            if (AuthCodeTxt.Text != "")
            {
                try
                {
                    var authRedirectUri = new Uri(AuthCodeTxt.Text);
                    var code = HttpUtility.ParseQueryString(authRedirectUri.Query).Get("code");
                    if (code.IsNullOrEmpty())
                    {
                        throw new Exception("Can't get auth code from GOG");
                    }
                    await clientApi.AuthenticateUsingAuthCode(code);
                    AlternativeAuthWindow.DialogResult = true;
                }
                catch (Exception ex)
                {
                    playniteAPI.Dialogs.ShowErrorMessage(LocalizationManager.Instance.GetString(LOC.ThirdPartyGogNotLoggedInError), "");
                    logger.Error(ex, "Failed to authenticate user.");
                    AlternativeAuthWindow.DialogResult = false;
                }

               AlternativeAuthWindow.Close();
            }
        }
    }
}
