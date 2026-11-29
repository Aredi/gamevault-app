using GameVault.Core;
using GameVault.Core.Retro;
using gamevault.Localization;
using gamevault.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace gamevault.Helper
{
    /// <summary>
    /// Each Switch game started with its best known settings (<see cref="SwitchPresets"/>), in Eden's folder. Turned off in Settings > Retro.
    /// </summary>
    internal static class SwitchPresetsService
    {
        private static string ProfileConfig => LoginManager.Instance.GetUserProfile().UserConfigFile;

        public static bool Enabled
        {
            get => Preferences.Get(AppConfigKey.SwitchPresets, ProfileConfig) != "0";
            set => Preferences.Set(AppConfigKey.SwitchPresets, value ? "1" : "0", ProfileConfig);
        }

        /// <summary>The game's id: from its file's name ("[0100F2C0115B6000]"), else read in the file with the console's keys.</summary>
        public static string? TitleIdOf(string gameFile, string keysFile)
        {
            try { return SwitchMods.TitleIdFromName(gameFile) ?? SwitchMods.TitleIdOf(gameFile, SwitchMods.HeaderKey(keysFile)); }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        /// <summary>
        /// A game's preset: by its id (its file's name, or read in its file with the console's keys), else by its name
        /// (a game not installed yet).
        /// </summary>
        public static SwitchPreset? PresetOf(RetroGame game)
        {
            if (!game.Platform.System.IsEden)
                return null;
            string? id = null;
            if (game.RomFile is string rom)
            {
                id = SwitchMods.TitleIdFromName(rom);
                id ??= Integrations.SwitchModsService.TitleIdOf(game);
            }
            if (SwitchPresets.For(id) is SwitchPreset byId)
                return byId;
            string name = Simple(game.Name);
            return SwitchPresets.All.FirstOrDefault(p => p.Game.Split('/').Any(n => Simple(n) == name)
                // "Pokémon Scarlet / Violet": "Pokémon Violet" too
                || (p.Game.Contains('/') && Simple(p.Game[..p.Game.LastIndexOf(' ', p.Game.IndexOf('/'))] + " " + p.Game[(p.Game.IndexOf('/') + 1)..]) == name));
        }

        private static string Simple(string name) => new string(name.Normalize(System.Text.NormalizationForm.FormD)
            .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        /// <summary>What a preset changes, said simply ("GPU accuracy: High · Memory: 8 GB"), for the game's page.</summary>
        public static string Describe(SwitchPreset preset)
        {
            var parts = new List<string>();
            foreach (SwitchPresetSetting setting in preset.Settings)
            {
                string[] values = setting.Key switch
                {
                    "gpu_accuracy" => new[] { "Normal", "High" },
                    "vram_usage_mode" => new[] { "Conservative", "Aggressive" },
                    "accelerate_astc" => new[] { "CPU", "GPU", "CPU, in the background" },
                    "nvdec_emulation" => new[] { "Off", "CPU", "GPU" },
                    "use_vsync" => new[] { "Immediate", "Mailbox", "FIFO", "FIFO relaxed" },
                    "anti_aliasing" => new[] { "None", "FXAA", "SMAA" },
                    "dyna_state" => new[] { "Off", "1", "2", "3" },
                    "memory_layout_mode" => new[] { "4 GB", "6 GB", "8 GB" },
                    "cpu_accuracy" => new[] { "Auto", "Accurate", "Unsafe", "Paranoid" },
                    "use_docked_mode" => new[] { "Handheld", "Docked" },
                    _ => Array.Empty<string>(),
                };
                string label = Label(setting.Key);
                if (setting.Value is "true" or "false")
                    parts.Add(Loc.F("{0}: {1}", Loc.T(label), setting.Value == "true" ? Loc.T("On") : Loc.T("Off")));
                else if (int.TryParse(setting.Value, out int index) && index >= 0 && index < values.Length)
                    parts.Add(Loc.F("{0}: {1}", Loc.T(label), Loc.T(values[index])));
            }
            if (preset.MaxResolution is int max)
                parts.Add(Loc.F("Definition: ×{0} at most", max));
            return string.Join(" · ", parts);
        }

        private static string Label(string key) => key switch
        {
            "gpu_accuracy" => "GPU accuracy",
            "use_asynchronous_shaders" => "Asynchronous shaders",
            "use_disk_shader_cache" => "Shader cache",
            "use_reactive_flushing" => "Reactive flushing",
            "vram_usage_mode" => "Video memory",
            "accelerate_astc" => "ASTC textures",
            "nvdec_emulation" => "Videos",
            "use_vsync" => "Vertical sync",
            "anti_aliasing" => "Anti-aliasing",
            "dyna_state" => "Extended dynamic state",
            "vertex_input_dynamic_state" => "Vertex input dynamic state",
            "sync_memory_operations" => "Synchronized memory operations",
            "memory_layout_mode" => "Memory",
            "cpu_accuracy" => "CPU accuracy",
            "use_docked_mode" => "Console mode",
            _ => key,
        };

        /// <summary>
        /// The game's preset in the emulator's "config/custom" folder (the one of its "qt-config.ini" on a computer);
        /// turned off, the preset written before goes. Never stops the game from starting.
        /// </summary>
        /// <param name="scale">The definition chosen for the Switch in Settings > Retro, or none.</param>
        public static SwitchPresets.Outcome Apply(string configDirectory, string gameFile, string keysFile, int? scale)
        {
            try
            {
                if (TitleIdOf(gameFile, keysFile) is not string id)
                    return SwitchPresets.Outcome.None;
                var outcome = SwitchPresets.Apply(Path.Combine(configDirectory, "custom"), Path.Combine(configDirectory, "sanctuaryvault-presets.json"), id,
                    Enabled ? SwitchPresets.For(id) : null, scale);
                if (outcome != SwitchPresets.Outcome.None)
                    Log.Info($"Switch preset for {id}: {outcome}");
                return outcome;
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return SwitchPresets.Outcome.None;
            }
        }
    }
}
