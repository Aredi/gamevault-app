using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GameVault.Core.Couch
{
    /// <summary>
    /// A look of the living-room mode as a file to keep or give ("Arcade.svtheme"): its colors, its backgrounds, its
    /// layout and its sounds, never what is the player's own (the applications, the filters, the loudness, a folder of pictures).
    /// </summary>
    public sealed record CouchTheme(string Name, JsonObject Look)
    {
        public const string Extension = ".svtheme";
        /// <summary>A theme is a few lines: a larger file is something else.</summary>
        public const int Largest = 64 * 1024;

        private static readonly string[] Parts =
        {
            nameof(CouchSettings.Accent), nameof(CouchSettings.DynamicColors), nameof(CouchSettings.Layout), nameof(CouchSettings.Background), nameof(CouchSettings.DetailsBackground),
            nameof(CouchSettings.Font), nameof(CouchSettings.Corners), nameof(CouchSettings.InfoStyle), nameof(CouchSettings.ShowStats), nameof(CouchSettings.Logos), nameof(CouchSettings.Shade),
            nameof(CouchSettings.CoverShape), nameof(CouchSettings.CoverSize), nameof(CouchSettings.Glow), nameof(CouchSettings.Drift), nameof(CouchSettings.Shots), nameof(CouchSettings.Animations),
            nameof(CouchSettings.Clock), nameof(CouchSettings.TopBar), nameof(CouchSettings.SoundPack), nameof(CouchSettings.MusicTheme), nameof(CouchSettings.LoginBackground),
        };

        /// <summary>The ones that come with the client.</summary>
        public static readonly IReadOnlyList<CouchTheme> Ready = new[]
        {
            Of("SanctuaryVault", new CouchSettings()),
            Of("Arcade", new CouchSettings { Background = "synthwave", LoginBackground = "synthwave", SoundPack = "retro", MusicTheme = "night", Corners = "square", CoverShape = "square", DynamicColors = false, Accent = "#E0559B" }),
            Of("Cinema", new CouchSettings { Layout = "showcase", TopBar = "auto", InfoStyle = "compact", Shade = "strong", CoverSize = "large", SoundPack = "crystal", Clock = false }),
            Of("Night", new CouchSettings { Background = "night", LoginBackground = "night", MusicTheme = "night", Corners = "soft", Glow = false, DynamicColors = false, Accent = "#2F9BFF" }),
        };

        /// <summary>The look of these settings. The player's own pictures stay theirs: the game's picture instead.</summary>
        public static CouchTheme Of(string name, CouchSettings settings)
        {
            JsonObject all = JsonSerializer.SerializeToNode(settings)!.AsObject();
            var look = new JsonObject();
            foreach (string part in Parts)
                look[part] = all[part]?.DeepClone();
            foreach (string background in new[] { nameof(CouchSettings.Background), nameof(CouchSettings.LoginBackground) })
                if ((string?)look[background] == "folder")
                    look[background] = "game";
            return new CouchTheme(name, look);
        }

        public string Write() => new JsonObject { ["name"] = Name, ["look"] = Look.DeepClone() }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        /// <summary>A theme's file read; null when it is not one.</summary>
        public static CouchTheme? Read(string text)
        {
            try
            {
                if (text.Length > Largest || JsonNode.Parse(text) is not JsonObject file || file["look"] is not JsonObject look || (string?)file["name"] is not { } name || string.IsNullOrWhiteSpace(name))
                    return null;
                name = name.Trim();
                return new CouchTheme(name.Length > 40 ? name[..40] : name, look);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>These settings with this look; null when a value of the file is of another kind (a number for a name).</summary>
        public CouchSettings? On(CouchSettings settings)
        {
            try
            {
                JsonObject all = JsonSerializer.SerializeToNode(settings)!.AsObject();
                // Only the look's own values: nothing else of the file reaches the settings
                foreach (string part in Parts)
                    if (Look[part] is JsonNode value)
                        all[part] = value.DeepClone();
                CouchSettings read = all.Deserialize<CouchSettings>()!;
                if (!Regex.IsMatch(read.Accent ?? "", "^(#[0-9A-Fa-f]{6})?$"))
                    read.Accent = "";
                read.Accent ??= "";
                read.Check();
                return read;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>The name as a file's: what a file name can not hold is left out.</summary>
        public static string FileName(string name)
        {
            string kept = new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Trim();
            return (kept.Length == 0 ? "theme" : kept.Length > 40 ? kept[..40].Trim() : kept) + Extension;
        }
    }
}
