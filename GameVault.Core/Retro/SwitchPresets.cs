using System.Reflection;
using System.Text.Json.Nodes;

namespace GameVault.Core.Retro
{
    /// <summary>One of a preset's settings: Eden's own key in its section, the value written, and why.</summary>
    public sealed record SwitchPresetSetting(string Section, string Key, string Value, string Why);

    /// <summary>
    /// A Switch game's best known settings (gathered from the emulators' players: fixes for its glitches, crashes and
    /// slowness), by its title ids; <paramref name="MaxResolution"/>: the highest definition worth asking of it.
    /// </summary>
    /// <param name="Names">The names it is known by (its game's, else "names": "Pokémon Scarlet", "Pokémon Violet").</param>
    public sealed record SwitchPreset(string Game, IReadOnlyList<string> TitleIds, IReadOnlyList<SwitchPresetSetting> Settings, int? MaxResolution, string? Notes, IReadOnlyList<string> Sources)
    {
        public IReadOnlyList<string> Names { get; init; } = new[] { Game };
    }

    /// <summary>
    /// The Switch games' presets (switch-presets.json, kept with the client), written as Eden's per-game settings
    /// ("config/custom/&lt;title id&gt;.ini", what its "Properties" of a game writes) before the game starts. A game the
    /// player set up in Eden themselves keeps their settings.
    /// </summary>
    public static class SwitchPresets
    {
        /// <summary>The settings a preset may change, by "Section/key", with their allowed values: nothing else is written.</summary>
        public static readonly IReadOnlyDictionary<string, string[]> Allowed = new Dictionary<string, string[]>
        {
            ["Renderer/gpu_accuracy"] = new[] { "0", "1" },
            ["Renderer/use_asynchronous_shaders"] = new[] { "true", "false" },
            ["Renderer/use_disk_shader_cache"] = new[] { "true", "false" },
            ["Renderer/use_reactive_flushing"] = new[] { "true", "false" },
            ["Renderer/vram_usage_mode"] = new[] { "0", "1" },
            ["Renderer/accelerate_astc"] = new[] { "0", "1", "2" },
            ["Renderer/nvdec_emulation"] = new[] { "0", "1", "2" },
            ["Renderer/use_vsync"] = new[] { "0", "1", "2", "3" },
            ["Renderer/anti_aliasing"] = new[] { "0", "1", "2" },
            ["Renderer/dyna_state"] = new[] { "0", "1", "2", "3" },
            ["Renderer/vertex_input_dynamic_state"] = new[] { "true", "false" },
            ["Renderer/sync_memory_operations"] = new[] { "true", "false" },
            ["Core/memory_layout_mode"] = new[] { "0", "1", "2" },
            ["Cpu/cpu_accuracy"] = new[] { "0", "1", "2", "3" },
            ["System/use_docked_mode"] = new[] { "0", "1" },
        };

        private static readonly Lazy<IReadOnlyList<SwitchPreset>> all = new(() =>
        {
            using Stream? stream = typeof(SwitchPresets).Assembly.GetManifestResourceStream("GameVault.Core.Retro.switch-presets.json");
            return stream == null ? Array.Empty<SwitchPreset>() : Parse(new StreamReader(stream).ReadToEnd());
        });

        public static IReadOnlyList<SwitchPreset> All => all.Value;

        /// <summary>The presets of a JSON list; the settings that are not allowed (a key, a value) left out.</summary>
        public static IReadOnlyList<SwitchPreset> Parse(string json, bool? onAndroid = null)
        {
            bool android = onAndroid ?? OperatingSystem.IsAndroid();
            var presets = new List<SwitchPreset>();
            foreach (JsonNode? node in JsonNode.Parse(json) as JsonArray ?? new JsonArray())
            {
                if (node is not JsonObject item)
                    continue;
                var ids = (item["titleIds"] as JsonArray ?? new JsonArray()).Select(i => i?.GetValue<string>().Trim().ToUpperInvariant())
                    .OfType<string>().Where(i => i.Length == 16 && i.All(Uri.IsHexDigit)).ToList();
                var settings = (item["settings"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                    // A setting for the computer's Eden or Android's only ("platform"): their defaults and drivers differ
                    .Where(s => Text(s, "platform") switch { "computer" => !android, "android" => android, _ => true })
                    .Select(s => new SwitchPresetSetting(Text(s, "section"), Text(s, "key"), Text(s, "value").ToLowerInvariant(), Text(s, "why")))
                    .Where(s => Allowed.TryGetValue($"{s.Section}/{s.Key}", out string[]? values) && values.Contains(s.Value))
                    .GroupBy(s => s.Key).Select(g => g.Last()).ToList();
                int? max = item["maxResolution"] is JsonValue m && m.TryGetValue(out int value) && value is >= 1 and <= 4 ? value : null;
                if (ids.Count == 0 || (settings.Count == 0 && max == null))
                    continue;
                presets.Add(new SwitchPreset(Text(item, "game"), ids, settings, max, item["notes"]?.GetValue<string>(),
                    (item["sources"] as JsonArray ?? new JsonArray()).Select(s => s?.GetValue<string>()).OfType<string>().ToList())
                {
                    Names = (item["names"] as JsonArray)?.Select(n => n?.GetValue<string>()).OfType<string>().ToList() is { Count: > 0 } names ? names : new[] { Text(item, "game") },
                });
            }
            return presets;
        }

        private static string Text(JsonObject item, string name) => item[name] is JsonValue v && v.TryGetValue(out string? s) ? s : item[name]?.ToJsonString() ?? "";

        public static SwitchPreset? For(string? titleId) =>
            titleId == null ? null : All.FirstOrDefault(p => p.TitleIds.Contains(titleId.ToUpperInvariant()));

        /// <summary>Eden's "resolution_setup" of a multiple of the console's definition (Res1X = 3, Res2X = 6, Res3X = 7, Res4X = 8).</summary>
        private static string ResolutionSetup(int scale) => (scale switch { >= 4 => 8, 3 => 7, 2 => 6, _ => 3 }).ToString();

        /// <summary>
        /// The values the preset gives the game, "Section/key" = value: its settings, and its highest definition when the
        /// one chosen for all the games (<paramref name="scale"/>, none: Eden's) is higher.
        /// </summary>
        public static Dictionary<string, string> Values(SwitchPreset preset, int? scale)
        {
            var values = preset.Settings.ToDictionary(s => $"{s.Section}/{s.Key}", s => s.Value);
            if (preset.MaxResolution is int max && scale is int chosen && chosen > max)
                values["Renderer/resolution_setup"] = ResolutionSetup(max);
            return values;
        }

        /// <summary>Eden's per-game file: each value not the global one ("\use_global"), not the default ("\default").</summary>
        public static string Ini(IReadOnlyDictionary<string, string> values)
        {
            var text = new System.Text.StringBuilder();
            foreach (var section in values.GroupBy(v => v.Key.Split('/')[0]).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                text.Append('[').Append(section.Key).Append("]\n");
                foreach (var (key, value) in section.Select(v => (v.Key.Split('/')[1], v.Value)))
                    text.Append(key).Append("\\use_global=false\n").Append(key).Append("\\default=false\n").Append(key).Append('=').Append(value).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>The values a per-game file sets for itself (its "\use_global=false" ones), by "Section/key".</summary>
        public static Dictionary<string, string> OwnValues(string ini)
        {
            var values = new Dictionary<string, string>();
            var all = new Dictionary<string, string>();
            var own = new HashSet<string>();
            string section = "";
            foreach (string raw in ini.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                    section = line[1..^1];
                else if (line.IndexOf('=') is int eq and > 0)
                {
                    string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
                    if (key.EndsWith("\\use_global", StringComparison.Ordinal))
                    {
                        if (value == "false")
                            own.Add($"{section}/{key[..^"\\use_global".Length]}");
                    }
                    else if (!key.Contains('\\'))
                        all[$"{section}/{key}"] = value;
                }
            }
            foreach (string key in own)
                values[key] = all.GetValueOrDefault(key, "");
            return values;
        }

        /// <summary>What <see cref="Apply"/> did.</summary>
        public enum Outcome { None, Written, Removed, PlayersOwn }

        /// <summary>
        /// The game's preset written in Eden's "custom" folder before it starts, its values remembered in
        /// <paramref name="ledger"/>. A file whose own values are not the ones written last (the player changed the game's
        /// settings in Eden, or made them before) is left as it is; a preset gone (or turned off: <paramref name="preset"/>
        /// null) takes its file away when it is still the one written.
        /// </summary>
        public static Outcome Apply(string customDirectory, string ledger, string titleId, SwitchPreset? preset, int? scale)
        {
            titleId = titleId.ToUpperInvariant();
            string file = Path.Combine(customDirectory, titleId + ".ini");
            var written = ReadLedger(ledger);
            Dictionary<string, string>? last = written.GetValueOrDefault(titleId);
            bool exists = File.Exists(file);
            bool ours = !exists || (last != null && SameValues(OwnValues(File.ReadAllText(file)), last));
            if (!ours)
                return Outcome.PlayersOwn;
            if (preset == null)
            {
                if (!exists || last == null)
                    return Outcome.None;
                File.Delete(file);
                written.Remove(titleId);
                WriteLedger(ledger, written);
                return Outcome.Removed;
            }
            var values = Values(preset, scale);
            Directory.CreateDirectory(customDirectory);
            File.WriteAllText(file, Ini(values));
            written[titleId] = values;
            WriteLedger(ledger, written);
            return Outcome.Written;
        }

        private static bool SameValues(Dictionary<string, string> a, Dictionary<string, string> b) =>
            a.Count == b.Count && a.All(v => b.TryGetValue(v.Key, out string? other) && string.Equals(other, v.Value, StringComparison.OrdinalIgnoreCase));

        private static Dictionary<string, Dictionary<string, string>> ReadLedger(string file)
        {
            var ledger = new Dictionary<string, Dictionary<string, string>>();
            try
            {
                if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject root)
                    foreach (var (id, values) in root)
                        if (values is JsonObject settings)
                            ledger[id] = settings.Where(s => s.Value is JsonValue).ToDictionary(s => s.Key, s => s.Value!.GetValue<string>());
            }
            catch (Exception ex) { Log.Ignored(ex); }
            return ledger;
        }

        private static void WriteLedger(string file, Dictionary<string, Dictionary<string, string>> ledger)
        {
            var root = new JsonObject();
            foreach (var (id, values) in ledger)
            {
                var settings = new JsonObject();
                foreach (var (key, value) in values)
                    settings[key] = value;
                root[id] = settings;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, root.ToJsonString());
        }
    }
}
