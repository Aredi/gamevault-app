using gamevault.Localization;
using gamevault.Models;
using gamevault.ViewModels;
using GameVault.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>A game request, as the RomM-ComM bot keeps it (with the ones made in Discord).</summary>
    public sealed class GameRequestItem
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
        [JsonPropertyName("game_name")]
        public string Game { get; set; } = "";
        [JsonPropertyName("status")]
        public string Status { get; set; } = "pending";
        [JsonPropertyName("notes")]
        public string? Notes { get; set; }

        public string StatusText => Status switch
        {
            "fulfilled" => Loc.T("Added"),
            "reject" => Loc.T("Refused"),
            "cancelled" => Loc.T("Cancelled"),
            _ => Loc.T("Waiting"),
        };
        public bool IsDone => Status == "fulfilled";
        public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);
    }

    /// <summary>A request still waiting, as an administrator sees it: who asked, and how many followed.</summary>
    public sealed class PendingGameRequest
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
        [JsonPropertyName("game_name")]
        public string Game { get; set; } = "";
        [JsonPropertyName("platform")]
        public string? Platform { get; set; }
        [JsonPropertyName("username")]
        public string? Username { get; set; }
        [JsonPropertyName("details")]
        public string? Details { get; set; }
        /// <summary>The bot's SQLite time, in UTC: "2026-11-26 18:04:12".</summary>
        [JsonPropertyName("created_at")]
        public string? CreatedAt { get; set; }
        [JsonPropertyName("followers")]
        public int Followers { get; set; }

        public string Who
        {
            get
            {
                string who = string.IsNullOrWhiteSpace(Username) ? Loc.T("A player") : Username!;
                if (Followers > 0)
                    who += Followers == 1 ? " " + Loc.T("and 1 other") : " " + Loc.F("and {0} others", Followers);
                if (DateTime.TryParse(CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime at))
                    who += " · " + Converter.RelativeDate.Format(at);
                return who;
            }
        }
        public bool HasDetails => !string.IsNullOrWhiteSpace(Details);
    }

    /// <summary>Game requests, through the SanctuaryVault service which passes them to the RomM-ComM bot.</summary>
    internal static class GameRequestsService
    {
        private static Timer? timer;
        private static readonly SemaphoreSlim checking = new(1, 1);

        /// <summary>Tells the player when one of their requests is added or refused.</summary>
        public static void Start()
        {
            timer ??= new Timer(async _ => await CheckAsync(), null, TimeSpan.FromSeconds(40), TimeSpan.FromMinutes(5));
        }

        /// <summary>
        /// Compares the statuses with the ones seen last time (stored per profile, so a request handled while GameVault
        /// was closed is told too) and notifies the requests that became added or refused.
        /// </summary>
        public static async Task CheckAsync()
        {
            if (!LoginManager.Instance.IsLoggedIn() || !await checking.WaitAsync(0))
                return;
            try
            {
                var requests = await ListAsync();
                if (requests == null)
                    return;
                string configFile = LoginManager.Instance.GetUserProfile().UserConfigFile;
                var known = Preferences.Get<Dictionary<int, string>>(AppConfigKey.GameRequestStatuses, configFile);
                Preferences.Set(AppConfigKey.GameRequestStatuses, requests.ToDictionary(r => r.Id, r => r.Status), configFile);
                if (known == null)
                    return;// first check of this profile: the past requests are not told again
                foreach (GameRequestItem request in requests)
                {
                    if (known.TryGetValue(request.Id, out string? before) && before == request.Status)
                        continue;
                    string? title = request.Status switch
                    {
                        "fulfilled" => Loc.F("'{0}' is now on SanctuaryVault", request.Game),
                        "reject" => Loc.F("Your request for '{0}' was refused", request.Game),
                        _ => null,
                    };
                    if (title == null)
                        continue;
                    string details = request.HasNotes ? request.Notes! : Loc.T("Ask for a game");
                    ToastMessageHelper.CreateToastMessage(title, details);
                    MainWindowViewModel.Instance.AppBarText = title;
                    Log.Info(title);
                }
            }
            catch (Exception ex) { Log.Ignored(ex); }
            finally { checking.Release(); }
        }

        /// <summary>The signed-in player's requests, newest first; null when the server has no requests.</summary>
        public static async Task<List<GameRequestItem>?> ListAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{SanctuaryService.Current.TrimEnd('/')}/game-requests");
            using HttpResponseMessage response = await WebHelper.SendLongAsync(request, CancellationToken.None);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                return null;
            response.EnsureSuccessStatusCode();
            return JsonSerializer.Deserialize<List<GameRequestItem>>(await response.Content.ReadAsStringAsync()) ?? new();
        }

        /// <summary>Every player's pending requests, oldest first (administrators only); null when the server has no requests.</summary>
        public static async Task<List<PendingGameRequest>?> PendingAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{SanctuaryService.Current.TrimEnd('/')}/game-requests/pending");
            using HttpResponseMessage response = await WebHelper.SendLongAsync(request, CancellationToken.None);
            if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.NotFound)
                return null;// no requests on this server, or a service older than this list
            response.EnsureSuccessStatusCode();
            return JsonSerializer.Deserialize<List<PendingGameRequest>>(await response.Content.ReadAsStringAsync()) ?? new();
        }

        /// <summary>At an administrator's sign-in: the requests waiting, in a popup, when there are some and no other popup is open.</summary>
        public static async Task ShowPendingToAdminAsync()
        {
            if (LoginManager.Instance.GetCurrentUser()?.Role != PERMISSION_ROLE.ADMIN)
                return;
            try
            {
                var pending = await PendingAsync();
                if (pending is not { Count: > 0 })
                    return;
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (MainWindowViewModel.Instance.Popup == null)
                        MainWindowViewModel.Instance.OpenPopup(new UserControls.PendingRequestsUserControl(pending));
                });
            }
            catch (Exception ex) { Log.Ignored(ex); }
        }

        /// <summary>Asks for a game; true when it joined a request someone already made.</summary>
        public static async Task<bool> AskAsync(string game, string? details)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{SanctuaryService.Current.TrimEnd('/')}/game-requests")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { game, details }), Encoding.UTF8, "application/json"),
            };
            using HttpResponseMessage response = await WebHelper.SendLongAsync(request, CancellationToken.None);
            string body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.Conflict)
                throw new InvalidOperationException(Loc.T("You already have many requests waiting: wait for some to be handled."));
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(ErrorOf(body) ?? Loc.T("The request could not be sent."));
            using JsonDocument answer = JsonDocument.Parse(body);
            return answer.RootElement.TryGetProperty("result", out JsonElement result) && result.GetString() == "merged";
        }

        private static string? ErrorOf(string body)
        {
            try
            {
                using JsonDocument json = JsonDocument.Parse(body);
                return json.RootElement.TryGetProperty("error", out JsonElement error) ? WebExceptionHelper.Translate(error.GetString() ?? "") : null;
            }
            catch (JsonException) { return null; }
        }
    }
}
