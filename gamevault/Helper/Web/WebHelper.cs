using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using gamevault.Helper;
using gamevault.Helper.Platform;
using gamevault.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    internal class WebHelper
    {
        private static readonly SSOHttpClient HttpClient = new SSOHttpClient();
        private static readonly HttpClient BaseHttpClient = new HttpClient()
        {
            DefaultRequestHeaders = { { "User-Agent", "GameVault" } }
        };
        private static List<RequestHeader> AdditionalRequestHeaders = new List<RequestHeader>();
        static WebHelper() { }
        internal static void SetCredentials(string serverUrl, string username, string password)
        {
            HttpClient.ServerUrl = serverUrl;
            HttpClient.UserName = username;
            HttpClient.Password = password;
            // Last: a sign-in that begins meanwhile is of the former session, and not kept
            HttpClient.Reset();
        }
        internal static string[] GetCredentials() => new[] { HttpClient.UserName, HttpClient.Password };
        internal static void OverrideCredentials(string username, string password)
        {
            HttpClient.UserName = username;
            Preferences.Set(AppConfigKey.Username, HttpClient.UserName, LoginManager.Instance.GetUserProfile().UserConfigFile);
            if (!string.IsNullOrWhiteSpace(password))
            {
                HttpClient.Password = password;
                Preferences.Set(AppConfigKey.Password, HttpClient.Password, LoginManager.Instance.GetUserProfile().UserConfigFile, true);
            }
        }
        internal static void InjectTokens(string accessToken, string refreshToken)
        {
            HttpClient.InjectTokens(accessToken, refreshToken);
        }
        internal static string GetRefreshToken()
        {
            return HttpClient.GetRefreshToken();
        }
        internal static void SetAdditionalDefaultRequestHeaders(List<RequestHeader> additionalRequestHeaders)
        {
            AdditionalRequestHeaders = additionalRequestHeaders;

            BaseHttpClient.DefaultRequestHeaders.Clear();
            BaseHttpClient.DefaultRequestHeaders.Add("User-Agent", "GameVault");
            foreach (var header in AdditionalRequestHeaders)
            {
                BaseHttpClient.DefaultRequestHeaders.Add(header.Name, header.Value);
            }
        }
        #region BASE REQUESTS
        internal static async Task<string> BaseGetAsync(string url)
        {
            using var response = await BaseHttpClient.GetAsync(url);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }
        internal static async Task<string> BasePostAsync(string url, string payload)
        {
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await BaseHttpClient.PostAsync(url, content);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }
        internal static async Task<string> BaseSendRequest(HttpRequestMessage request)
        {
            using var response = await BaseHttpClient.SendAsync(request);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }
        #endregion
        internal static async Task<string> GetAsync(string url)
        {
            using var response = await HttpClient.GetAsync(url, AdditionalRequestHeaders);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }
        internal static async Task<HttpResponseMessage> GetAsync(string url, Dictionary<string, string>? additionalManualRequestHeaders = null, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead)
        {
            List<RequestHeader> additionalHeaders = null;
            if (additionalManualRequestHeaders is { Count: > 0 })
            {
                additionalHeaders = additionalManualRequestHeaders.Select(h => new RequestHeader { Name = h.Key, Value = h.Value }).Concat(AdditionalRequestHeaders).ToList();
            }
            var response = await HttpClient.GetAsync(url, additionalHeaders ?? AdditionalRequestHeaders, option);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return response;
        }
        internal static async Task<string> PostAsync(string url, string payload)
        {
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await HttpClient.PostAsync(url, content, AdditionalRequestHeaders);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }

        /// <summary>
        /// Metadata providers (IGDB...) answer through the server, which waits for them in turn, and mapping a game
        /// downloads its images: these requests get more than the usual 20 s.
        /// </summary>
        public static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(90);

        internal static Task<string> GetMetadataAsync(string url) => SendMetadataAsync(HttpMethod.Get, url, null);
        internal static Task<string> PutMetadataAsync(string url, string payload) => SendMetadataAsync(HttpMethod.Put, url, payload);

        private static async Task<string> SendMetadataAsync(HttpMethod method, string url, string? payload)
        {
            using var request = new HttpRequestMessage(method, url);
            if (payload != null)
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            foreach (var header in AdditionalRequestHeaders ?? new List<RequestHeader>())
                request.Headers.TryAddWithoutValidation(header.Name, header.Value);
            using var timeout = new System.Threading.CancellationTokenSource(MetadataTimeout);
            try
            {
                using HttpResponseMessage response = await HttpClient.SendLongAsync(request, timeout.Token);
                await WebExceptionHelper.EnsureSuccessStatusCode(response);
                return await response.Content.ReadAsStringAsync();
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw new TimeoutException(gamevault.Localization.Loc.F("The metadata provider did not answer within {0} seconds: the server may be busy indexing games, or unable to reach the provider.", (int)MetadataTimeout.TotalSeconds));
            }
        }

        internal static async Task<string> PutAsync(string url, string payload)
        {
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await HttpClient.PutAsync(url, content, AdditionalRequestHeaders);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }
        internal static async Task<string> DeleteAsync(string url)
        {
            using var response = await HttpClient.DeleteAsync(url, AdditionalRequestHeaders);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            return await response.Content.ReadAsStringAsync();
        }
        /// <summary>A request with the GameVault sign-in to a companion service (uploader), without the usual time limit.</summary>
        internal static Task<string?> AccessTokenAsync() => HttpClient.AccessTokenAsync();

        internal static Task<HttpResponseMessage> SendLongAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken) =>
            HttpClient.SendLongAsync(request, cancellationToken);
        public static async Task DownloadImageFromUrlAsync(string imageUrl, string cacheFile)
        {
            using var response = await HttpClient.GetAsync(imageUrl, AdditionalRequestHeaders);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            var imageBytes = await response.Content.ReadAsByteArrayAsync();
            // Written aside then moved: a cover being read never is a half-written file; two cards asking for the same one each write their own
            string part = $"{cacheFile}.{Guid.NewGuid():N}.part";
            await File.WriteAllBytesAsync(part, imageBytes);
            File.Move(part, cacheFile, overwrite: true);
        }
        public static async Task<Bitmap> DownloadImageFromUrlAsync(string imageUrl)
        {
            using var response = await HttpClient.GetAsync(imageUrl, AdditionalRequestHeaders);
            await WebExceptionHelper.EnsureSuccessStatusCode(response);
            var imageData = await response.Content.ReadAsByteArrayAsync();
            using var memoryStream = new MemoryStream(imageData);
            return new Bitmap(memoryStream);
        }
        public static async Task<string> UploadFileAsync(string apiUrl, Stream imageStream, string fileName, List<RequestHeader>? additionalHeaders = null)
        {
            //Mix request headers
            List<RequestHeader>? mixedHeaders = null;
            if (additionalHeaders != null && AdditionalRequestHeaders != null)
            {
                mixedHeaders = AdditionalRequestHeaders.Concat(additionalHeaders).ToList();
            }
            else if (additionalHeaders == null)
            {
                mixedHeaders = AdditionalRequestHeaders;
            }
            else if (AdditionalRequestHeaders == null)
            {
                mixedHeaders = additionalHeaders;
            }
            using (var formData = new MultipartFormDataContent())
            {
                var imageContent = new StreamContent(imageStream);
                string mimeType = MimeTypeHelper.GetMimeType(fileName);
                imageContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
                formData.Add(imageContent, "file", fileName);
                using var response = await HttpClient.PostAsync(apiUrl, formData, mixedHeaders);
                await WebExceptionHelper.EnsureSuccessStatusCode(response);
                var responseContent = await response.Content.ReadAsStringAsync();
                return responseContent;
            }
        }
        public static string RemoveSpecialCharactersFromUrl(string url)
        {
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                url = url.Substring(7);
            }
            else if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = url.Substring(8);
            }

            StringBuilder sb = new StringBuilder();
            foreach (char c in url)
            {
                if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '.' || c == '_')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

    }
}


