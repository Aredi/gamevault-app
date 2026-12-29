using GameVault.Core;
using gamevault.Localization;
using gamevault.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Http;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Text.Json;
using gamevault.Models;
using System.Diagnostics;

namespace gamevault.Helper
{
    public class SSOHttpClient
    {
        private readonly HttpClient _httpClient;
        /// <summary>Without the 20 s limit: uploads of big chunks (each request has its own cancellation).</summary>
        private readonly HttpClient _longHttpClient = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        private string _accessToken;
        private string _refreshToken;

        public string ServerUrl;
        public string UserName;
        public string Password;

        public SSOHttpClient()
        {
            _httpClient = new HttpClient();
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"GameVault/{SettingsViewModel.Instance.Version}");
            _httpClient.Timeout = new TimeSpan(0, 0, 20);
        }
        public void InjectTokens(string accessToken, string refreshToken)
        {
            _accessToken = accessToken;
            _refreshToken = refreshToken;
            try
            {
                nextTokenRefresh = GetNextTokenRefresh(_accessToken);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        public string GetRefreshToken()
        {
            return _refreshToken;
        }
        /// <summary>Another sign-in begins: what one before it still waits for (a renewal asked a moment ago) is not kept.</summary>
        public void Reset()
        {
            lock (signInLock)
            {
                session++;
                signingIn = null;
                _accessToken = "";
                _refreshToken = "";
            }
        }

        /// <summary>The sign-ins since the start, to tell the answer meant for one before the last.</summary>
        private int session;

        /// <summary>
        /// The tokens the server gave to this sign-in. After a change of profile they are the former one's: the new profile
        /// would act, and be saved, as the player before.
        /// </summary>
        private void Keep(int of, AuthResponse? auth)
        {
            lock (signInLock)
            {
                CheckSession(of);
                _accessToken = auth?.AccessToken;
                _refreshToken = auth?.RefreshToken;
                // Without it the new token counts as expired and is refreshed at once
                nextTokenRefresh = GetNextTokenRefresh(_accessToken);
            }
        }

        private void CheckSession(int of)
        {
            if (of != session)
                throw new InvalidOperationException(Loc.T("Failed to refresh token."));
        }

        private async Task LoginBasicAuthAsync(string username, string password, int of)
        {
            CheckSession(of);
            var authValue = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ServerUrl}/api/auth/basic/login");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", authValue);

            using var response = await _httpClient.SendAsync(request);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            var responseContent = await response.Content.ReadAsStringAsync();
            Keep(of, JsonSerializer.Deserialize<AuthResponse>(responseContent));
        }

        /// <summary>A request to another service that checks the GameVault sign-in (the uploader), without the 20 s limit.</summary>
        public async Task<HttpResponseMessage> SendLongAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            await EnsureSignedInAsync();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            return await _longHttpClient.SendAsync(request, cancellationToken);
        }

        /// <summary>The sign-in for a link that is no HTTP request (the chat's websocket).</summary>
        public async Task<string?> AccessTokenAsync()
        {
            await EnsureSignedInAsync();
            return _accessToken;
        }

        private Task? signingIn;
        private readonly object signInLock = new();

        /// <summary>Requests run in parallel (images, downloads): when the token expires, they all wait for one renewal.</summary>
        private async Task EnsureSignedInAsync()
        {
            if (!string.IsNullOrEmpty(_accessToken) && !IsTokenExpired())
                return;
            Task task;
            int mine;
            lock (signInLock)
            {
                mine = session;
                task = signingIn ??= SignInAsync(mine);
            }
            try
            {
                await task;
                // A request of the profile before is not sent with the new one's sign-in
                CheckSession(mine);
            }
            finally
            {
                lock (signInLock)
                    if (signingIn == task)
                        signingIn = null;
            }
        }

        private async Task SignInAsync(int of)
        {
            if (string.IsNullOrEmpty(_accessToken))
                await LoginBasicAuthAsync(UserName, Password, of);
            if (IsTokenExpired() && !await RefreshTokenAsync(of))
            {
                // The session ran out (a PC asleep for days): signed in again with the saved password
                if (string.IsNullOrEmpty(Password))
                    throw new InvalidOperationException(Loc.T("Failed to refresh token."));
                await LoginBasicAuthAsync(UserName, Password, of);
            }
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, List<RequestHeader>? additionalHeaders = null, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
        {
            await EnsureSignedInAsync();

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            if (additionalHeaders != null)
            {
                foreach (var header in additionalHeaders)
                {
                    request.Headers.TryAddWithoutValidation(header.Name, header.Value);
                }
            }

            return await _httpClient.SendAsync(request, option);
        }

        public Task<HttpResponseMessage> GetAsync(string url, List<RequestHeader>? additionalHeaders = null, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Get, url), additionalHeaders, option);

        public Task<HttpResponseMessage> PostAsync(string url, HttpContent content, List<RequestHeader>? additionalHeaders = null) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Post, url) { Content = content }, additionalHeaders);

        public Task<HttpResponseMessage> PutAsync(string url, HttpContent content, List<RequestHeader>? additionalHeaders = null) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Put, url) { Content = content }, additionalHeaders);

        public Task<HttpResponseMessage> DeleteAsync(string url, List<RequestHeader>? additionalHeaders = null) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Delete, url), additionalHeaders);

        private async Task<bool> RefreshTokenAsync(int of)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ServerUrl}/api/auth/refresh")
            {
                Content = new StringContent("", Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _refreshToken);

            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode) return false;

            var responseContent = await response.Content.ReadAsStringAsync();
            Keep(of, JsonSerializer.Deserialize<AuthResponse>(responseContent));
            // Saved too: a reconnection after a network cut signs in with it, the one of the sign in may have expired (SSO: no password to fall back on)
            // Only replaces a saved one: a sign out deletes it, a refresh during or after it must not bring it back
            if (!string.IsNullOrEmpty(_refreshToken) && LoginManager.Instance.GetUserProfile()?.UserConfigFile is string config)
                try { if (!string.IsNullOrEmpty(Preferences.Get(AppConfigKey.SessionToken, config, true))) Preferences.Set(AppConfigKey.SessionToken, _refreshToken, config, true); }
                catch (Exception ex) { Log.Ignored(ex); }
            //Debug.WriteLine($"Token refreshed. Next refresh at: {nextTokenRefresh}");
            return true;
        }
        DateTimeOffset nextTokenRefresh;
        private bool IsTokenExpired()
        {
            return nextTokenRefresh <= DateTimeOffset.UtcNow.AddMinutes(1);
        }
        private DateTimeOffset GetNextTokenRefresh(string token)
        {
            var parts = (token ?? "").Split('.');
            if (parts.Length != 3) return DateTimeOffset.UtcNow;

            var payload = parts[1];
            var jsonBytes = Convert.FromBase64String(Base64UrlDecode(payload));
            var json = JsonSerializer.Deserialize<JwtPayload>(Encoding.UTF8.GetString(jsonBytes));            
            if (json?.Exp == null)
            {
                return DateTimeOffset.UtcNow;
            }
            var expTimestamp = DateTimeOffset.FromUnixTimeSeconds(json.Exp);
            var creationTimestamp = DateTimeOffset.FromUnixTimeSeconds(json.Creation);
            return DateTimeOffset.UtcNow + (expTimestamp - creationTimestamp);
        }

        private string Base64UrlDecode(string input)
        {
            input = input.Replace('-', '+').Replace('_', '/');
            return input.PadRight(input.Length + (4 - input.Length % 4) % 4, '=');
        }
    }
    public class AuthResponse
    {
        [JsonPropertyName("id")]
        public string Id { get; set; }
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; }
        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; }
    }

    public class JwtPayload
    {
        [JsonPropertyName("iat")]
        public long Creation { get; set; }
        [JsonPropertyName("exp")]
        public long Exp { get; set; }
    }
}
