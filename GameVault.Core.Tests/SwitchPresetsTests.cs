using GameVault.Core.Retro;

namespace GameVault.Core.Tests
{
    public class SwitchPresetsTests
    {
        private const string Json = """
            [
              { "game": "Test Game", "titleIds": ["0100f2c0115b6000", "bad"], "maxResolution": 2,
                "settings": [
                  { "section": "Renderer", "key": "gpu_accuracy", "value": "1", "why": "shadows" },
                  { "section": "Core", "key": "memory_layout_mode", "value": "2", "why": "mods" },
                  { "section": "Renderer", "key": "gpu_accuracy", "value": "9", "why": "not a value" },
                  { "section": "Renderer", "key": "shader_backend", "value": "1", "why": "not allowed" },
                  { "section": "System", "key": "use_docked_mode", "value": "1", "why": "" } ],
                "sources": ["https://example.com"] },
              { "game": "Nothing", "titleIds": ["0100000000010000"], "settings": [] }
            ]
            """;

        /// <summary>The presets kept with the client: each read whole (no setting dropped), Tears of the Kingdom's among them.</summary>
        [Fact]
        public void TheClientsPresets_AreReadWhole()
        {
            Assert.True(SwitchPresets.All.Count >= 15);
            var raw = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "GameVault.Core", "Retro", "switch-presets.json")))!.AsArray();
            Assert.Equal(raw.Sum(p => p!["settings"]!.AsArray().Count), SwitchPresets.All.Sum(p => p.Settings.Count));
            var totk = SwitchPresets.For("0100f2c0115b6000");
            Assert.NotNull(totk);
            Assert.Equal(2, totk!.MaxResolution);
            Assert.Same(SwitchPresets.For("01008F6008C5E000"), SwitchPresets.For("0100A3D008C5C000"));
            // Legends Z-A's flickering textures: EDS2 with the vertex input dynamic state off (Eden issues 139, 481)
            var za = SwitchPresets.Values(SwitchPresets.For("0100F43008C44000")!, null);
            Assert.Equal("2", za["Renderer/dyna_state"]);
            Assert.Equal("false", za["Renderer/vertex_input_dynamic_state"]);
            Assert.Equal("1", za["Renderer/gpu_accuracy"]);
            Assert.Equal("1", za["Renderer/vram_usage_mode"]);
            // Android: not the extended dynamic state (its Eden keeps it off for the phones' drivers), the rest yes
            string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "GameVault.Core", "Retro", "switch-presets.json"));
            var onPhone = SwitchPresets.Values(SwitchPresets.Parse(json, onAndroid: true).First(p => p.TitleIds.Contains("0100F43008C44000")), null);
            Assert.False(onPhone.ContainsKey("Renderer/dyna_state"));
            Assert.False(onPhone.ContainsKey("Renderer/vertex_input_dynamic_state"));
            Assert.Equal("1", onPhone["Renderer/gpu_accuracy"]);
            Assert.Equal("1", onPhone["Renderer/vram_usage_mode"]);
        }

        [Fact]
        public void APreset_KeepsOnlyTheAllowedSettings_AndItsValidIds()
        {
            var presets = SwitchPresets.Parse(Json);
            var preset = Assert.Single(presets);
            Assert.Equal(new[] { "0100F2C0115B6000" }, preset.TitleIds);
            Assert.Equal(new[] { "gpu_accuracy=1", "memory_layout_mode=2", "use_docked_mode=1" }, preset.Settings.Select(s => $"{s.Key}={s.Value}").Order());
        }

        [Fact]
        public void ItsFile_IsEdensPerGameFormat_WithTheDefinitionCapped()
        {
            var preset = SwitchPresets.Parse(Json)[0];
            string ini = SwitchPresets.Ini(SwitchPresets.Values(preset, scale: 3));
            Assert.Contains("[Renderer]\ngpu_accuracy\\use_global=false\ngpu_accuracy\\default=false\ngpu_accuracy=1\n", ini);
            Assert.Contains("resolution_setup=6\n", ini);
            Assert.Contains("[Core]\nmemory_layout_mode\\use_global=false\n", ini);
            // A lower definition chosen: Eden's global one stays
            Assert.DoesNotContain("resolution_setup", SwitchPresets.Ini(SwitchPresets.Values(preset, scale: 1)));
            Assert.Equal(SwitchPresets.Values(preset, 3), SwitchPresets.OwnValues(ini));
        }

        [Fact]
        public void TheFile_IsWritten_KeptWhenEdenRewritesIt_AndLeftWhenThePlayerChangedIt()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sv-presets-" + Guid.NewGuid().ToString("N"));
            string custom = Path.Combine(dir, "custom"), ledger = Path.Combine(dir, "ledger.json"), file = Path.Combine(custom, "0100F2C0115B6000.ini");
            var preset = SwitchPresets.Parse(Json)[0];
            try
            {
                Assert.Equal(SwitchPresets.Outcome.Written, SwitchPresets.Apply(custom, ledger, "0100f2c0115b6000", preset, null));
                // Eden reads it and writes all its settings back, the others global
                File.WriteAllText(file, File.ReadAllText(file).Replace("[Renderer]\n", "[Renderer]\nuse_vsync\\use_global=true\nanti_aliasing\\use_global=true\n"));
                Assert.Equal(SwitchPresets.Outcome.Written, SwitchPresets.Apply(custom, ledger, "0100F2C0115B6000", preset, null));
                // The player sets the game's anti-aliasing in Eden: their file stays, even turned off
                File.WriteAllText(file, File.ReadAllText(file) + "[Renderer]\nanti_aliasing\\use_global=false\nanti_aliasing\\default=false\nanti_aliasing=2\n");
                string players = File.ReadAllText(file);
                Assert.Equal(SwitchPresets.Outcome.PlayersOwn, SwitchPresets.Apply(custom, ledger, "0100F2C0115B6000", preset, null));
                Assert.Equal(SwitchPresets.Outcome.PlayersOwn, SwitchPresets.Apply(custom, ledger, "0100F2C0115B6000", null, null));
                Assert.Equal(players, File.ReadAllText(file));
                // Another game set up by the player before: never touched
                string other = Path.Combine(custom, "0100000000020000.ini");
                File.WriteAllText(other, "[Core]\nuse_multi_core\\use_global=false\n");
                Assert.Equal(SwitchPresets.Outcome.PlayersOwn, SwitchPresets.Apply(custom, ledger, "0100000000020000", preset, null));

                // Turned off: the file written goes
                File.Delete(file);
                Assert.Equal(SwitchPresets.Outcome.Written, SwitchPresets.Apply(custom, ledger, "0100F2C0115B6000", preset, null));
                Assert.Equal(SwitchPresets.Outcome.Removed, SwitchPresets.Apply(custom, ledger, "0100F2C0115B6000", null, null));
                Assert.False(File.Exists(file));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
