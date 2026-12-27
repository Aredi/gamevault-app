using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using gamevault.Windows;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Timers;
using GameVault.Core;

namespace gamevault.Helper
{
    public enum LoginState
    {
        Success,
        Error,
        Unauthorized,
        Forbidden,
        NotActivated
    }
    internal class LoginManager
    {
        #region Singleton
        private static LoginManager instance = null;
        private static readonly object padlock = new object();

        public static LoginManager Instance
        {
            get
            {
                lock (padlock)
                {
                    if (instance == null)
                    {
                        instance = new LoginManager();
                    }
                    return instance;
                }
            }
        }
        #endregion
        private UserProfile userProfile { get; set; }
        private User? m_User { get; set; }
        private LoginState m_LoginState { get; set; }
        private string m_LoginMessage { get; set; }
        private Timer onlineTimer { get; set; }
        public User? GetCurrentUser()
        {
            return m_User;
        }
        public bool IsLoggedIn()
        {
            return m_User != null;
        }
        public LoginState GetState()
        {
            return m_LoginState;
        }
        public string GetServerLoginResponseMessage()
        {
            return m_LoginMessage;
        }
        /// <summary>Raised when the server can be reached again after offline mode.</summary>
        public event EventHandler? BackOnline;
        /// <summary>Back to the sign-in window: the background checks (remote installs, requests...) wait for the next sign-in.</summary>
        public void SignOut()
        {
            m_User = null;
        }
        public void SwitchToOfflineMode()
        {
            MainWindowViewModel.Instance.IsOffline = true;
            m_User = null;
        }
        public UserProfile GetUserProfile()
        {
            return userProfile;
        }
        public void SetUserProfile(UserProfile profile)
        {
            userProfile = profile;
        }

        public async Task<LoginState> Login(UserProfile profile, string username, string password)
        {
            LoginState state = LoginState.Success;
            bool sessionTokenReuseFailed = false;
            WebHelper.SetCredentials(profile.ServerUrl, username, password);
            try
            {
                if (await TryReuseSessionToken(profile))
                {
                    string result = await WebHelper.GetAsync(@$"{profile.ServerUrl}/api/users/me");
                    m_User = JsonSerializer.Deserialize<User>(result);
                    m_LoginState = LoginState.Success;
                    return m_LoginState;
                }
                sessionTokenReuseFailed = true;
            }
            catch (Exception ex) { GameVault.Core.Log.Ignored(ex); sessionTokenReuseFailed = true; }
            if (sessionTokenReuseFailed)
            {
                try
                {
                    string result = await WebHelper.GetAsync(@$"{profile.ServerUrl}/api/users/me");
                    m_User = JsonSerializer.Deserialize<User>(result);
                    Preferences.Set(AppConfigKey.SessionToken, WebHelper.GetRefreshToken(), profile.UserConfigFile, true);
                }
                catch (Exception ex)
                {
                    string code = WebExceptionHelper.GetServerStatusCode(ex);
                    state = DetermineLoginState(code);
                    if (state != LoginState.Success)
                    {
                        m_LoginMessage = WebExceptionHelper.TryGetServerMessage(ex);
                    }
                }
            }
            m_LoginState = state;
            return state;
        }
        /// <param name="interactive">False for background reconnects: only the saved session is tried, no sign-in window opens.</param>
        public async Task<LoginState> SSOLogin(UserProfile profile, bool interactive = true)
        {
            LoginState state = LoginState.Success;
            bool sessionTokenReuseFailed = false;
            WebHelper.SetCredentials(profile.ServerUrl, "", "");
            try
            {
                if (await TryReuseSessionToken(profile))
                {
                    string result = await WebHelper.GetAsync(@$"{profile.ServerUrl}/api/users/me");
                    m_User = JsonSerializer.Deserialize<User>(result);
                    m_LoginState = LoginState.Success;
                    return LoginState.Success;
                }
                sessionTokenReuseFailed = true;
            }
            catch (Exception ex) { GameVault.Core.Log.Ignored(ex); sessionTokenReuseFailed = true; }


            if (sessionTokenReuseFailed && !interactive)
            {
                m_LoginState = LoginState.Error;
                return LoginState.Error;
            }
            if (sessionTokenReuseFailed)
            {
                if (!Platform.PlatformInfo.HasWebView)
                {
                    m_LoginState = LoginState.Error;
                    m_LoginMessage = Loc.T("This sign-in opens a web page, which this system cannot show (WebKitGTK is missing). Sign in with your username and password.");
                    return LoginState.Error;
                }
                AuthResponse? authResponse;
                try { authResponse = await SsoAuthenticator.AuthenticateAsync(profile.ServerUrl, profile.WebConfigDir); }
                catch (SsoAuthenticator.RefusedException ex) when (ex.StatusCode == 406)
                {
                    // A new SSO account, made but waiting for its activation (an invitation code)
                    m_LoginState = LoginState.NotActivated;
                    m_LoginMessage = Loc.T("Your account waits for its activation: give your invitation code.");
                    return LoginState.NotActivated;
                }
                catch (SsoAuthenticator.RefusedException ex)
                {
                    m_LoginState = LoginState.Error;
                    m_LoginMessage = Loc.F("The server refused the SSO sign-in ({0} {1}). If it keeps happening, the profile's server address must be the one the server's SSO returns to.", ex.StatusCode, WebExceptionHelper.Translate(ex.Message));
                    return LoginState.Error;
                }
                if (authResponse == null)
                {
                    m_LoginState = LoginState.Error;
                    m_LoginMessage = Loc.T("Authentication canceled by user.");
                    return LoginState.Error;
                }
                WebHelper.InjectTokens(authResponse.AccessToken, authResponse.RefreshToken);
                Preferences.Set(AppConfigKey.SessionToken, authResponse.RefreshToken, profile.UserConfigFile, true);
                //Actual Login with gathered Tokens
                try
                {
                    string userResult = await WebHelper.GetAsync(@$"{profile.ServerUrl}/api/users/me");
                    m_User = JsonSerializer.Deserialize<User>(userResult);
                }
                catch (Exception ex)
                {
                    string code = WebExceptionHelper.GetServerStatusCode(ex);
                    state = DetermineLoginState(code);
                    if (state == LoginState.Error)
                    {
                        m_LoginMessage = WebExceptionHelper.TryGetServerMessage(ex);
                    }
                }
                m_LoginState = state;
                return state;
            }
            return LoginState.Error;
        }
        private async Task<bool> TryReuseSessionToken(UserProfile profile)
        {
            string sessionToken = Preferences.Get(AppConfigKey.SessionToken, profile.UserConfigFile, true);
            if (!string.IsNullOrWhiteSpace(sessionToken))
            {
                var request = new HttpRequestMessage(HttpMethod.Post, $"{profile.ServerUrl}/api/auth/refresh") { Content = new StringContent("", Encoding.UTF8, "application/json") };
                request.Headers.Add("Authorization", $"Bearer {sessionToken}");
                var response = await WebHelper.BaseSendRequest(request);
                var authResponse = JsonSerializer.Deserialize<AuthResponse>(response);
                string accessToken = authResponse?.AccessToken;
                string refreshToken = authResponse?.RefreshToken;
                WebHelper.InjectTokens(accessToken, refreshToken);
                Preferences.Set(AppConfigKey.SessionToken, refreshToken, profile.UserConfigFile, true);
                return true;
            }
            return false;
        }

        public async Task<LoginState> Register(LoginUser user, bool useOAuth = false)
        {
            try
            {
                string userObject = JsonSerializer.Serialize(new User { Username = user.Username, Password = user.Password, EMail = user.EMail, FirstName = user.FirstName, LastName = user.LastName, BirthDate = user.BirthDate });
                string newUser = "";
                if (useOAuth)
                {
                    newUser = await WebHelper.PostAsync($"{user.ServerUrl}/api/auth/basic/register", userObject);
                }
                else
                {
                    newUser = await WebHelper.BasePostAsync($"{user.ServerUrl}/api/auth/basic/register", userObject);
                }
                User newUserObject = JsonSerializer.Deserialize<User>(newUser);
                if (newUserObject!.Activated != true)
                {
                    return LoginState.NotActivated;
                }
                return LoginState.Success;
            }
            catch (Exception ex)
            {
                m_LoginMessage = WebExceptionHelper.TryGetServerMessage(ex);
                return LoginState.Error;
            }
        }


        private LoginState DetermineLoginState(string code)
        {
            switch (code)
            {
                case "401":
                    {
                        return LoginState.Unauthorized;
                    }
                case "403":
                    {
                        return LoginState.Forbidden;
                    }
                case "406":
                    {
                        return LoginState.NotActivated;
                    }
            }
            return LoginState.Error;
        }
        public void InitOnlineTimer()
        {
            if (onlineTimer == null)
            {
                onlineTimer = new Timer(30000);//30 Seconds
                onlineTimer.AutoReset = true;
                onlineTimer.Elapsed += CheckOnlineStatus;
            }
            onlineTimer.Start();
            if (!IsLoggedIn())
            {
                SwitchToOfflineMode();
                MainWindowViewModel.Instance.AppBarText = Loc.T("No connection to the server. You are now in offline mode.");
            }
        }
        public void StopOnlineTimer()
        {
            if (onlineTimer != null)
            {
                onlineTimer.Stop();
            }
        }
        private int checkingOnlineStatus;
        private async void CheckOnlineStatus(object sender, EventArgs e)
        {
            // A check can take longer than the 30 s interval (connection timeouts)
            if (System.Threading.Interlocked.Exchange(ref checkingOnlineStatus, 1) == 1)
                return;
            try
            {
                if (!IsLoggedIn())
                {
                    bool isLoggedInWithSSO = Preferences.Get(AppConfigKey.IsLoggedInWithSSO, GetUserProfile().UserConfigFile) == "1";
                    if (!isLoggedInWithSSO)
                    {
                        string[] credencials = WebHelper.GetCredentials();
                        if (await Login(GetUserProfile(), credencials[0], credencials[1]) != LoginState.Success)
                            SwitchToOfflineMode();
                    }
                    else
                    {
                        if (await SSOLogin(GetUserProfile(), interactive: false) != LoginState.Success)
                            SwitchToOfflineMode();
                    }
                    if (IsLoggedIn())
                    {
                        MainWindowViewModel.Instance.IsOffline = false;
                        MainWindowViewModel.Instance.AppBarText = Loc.T("Connected to the server. You’re back online.");
                        BackOnline?.Invoke(this, EventArgs.Empty);
                    }
                }
                else
                {
                    await WebHelper.GetAsync(@$"{SettingsViewModel.Instance.ServerUrl}/api/status");
                    MainWindowViewModel.Instance.IsOffline = false;
                }
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                SwitchToOfflineMode();
            }
            finally
            {
                checkingOnlineStatus = 0;
            }
        }
    }
}
