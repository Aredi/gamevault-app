using Avalonia.Headless.XUnit;
using GameVault.Core;
using gamevault.Helper;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    public class SwitchPresetsScenarios
    {
        /// <summary>
        /// A Switch game's page says what is set up for it (Legends Z-A: the extended dynamic state and the vertex input's
        /// off, its flickering textures); a game without a preset says nothing; turned off in Settings > Retro, neither.
        /// </summary>
        [AvaloniaFact]
        public async Task ASwitchGamesPage_SaysWhatIsSetUpForIt()
        {
            await TestSession.GetAsync();
            var platform = new RetroPlatform { Slug = "switch", Name = "Nintendo Switch" };
            var za = new RetroGame { Id = 801, Name = "Pokémon Legends: Z-A", FileName = "Pokemon Legends Z-A [0100F43008C44000].nsp", Platform = platform };
            var other = new RetroGame { Id = 802, Name = "Hades", FileName = "Hades.nsp", Platform = platform };
            bool was = SwitchPresetsService.Enabled;
            try
            {
                SwitchPresetsService.Enabled = true;
                string? said = new RetroGameViewModel(za).PresetSummary;
                Assert.NotNull(said);
                Assert.Contains(gamevault.Localization.Loc.T("Vertex input dynamic state"), said);
                Assert.Null(new RetroGameViewModel(other).PresetSummary);
                // Found by its name too (not installed: no file to read its id from)
                var byName = new RetroGame { Id = 803, Name = "Mario Kart 8 Deluxe", FileName = "mk8.xci", Platform = platform };
                Assert.NotNull(new RetroGameViewModel(byName).PresetSummary);
                // Each of a preset's games: Pokémon Violet, not only Scarlet
                Assert.NotNull(new RetroGameViewModel(new RetroGame { Id = 804, Name = "Pokémon Violet", FileName = "v.xci", Platform = platform }).PresetSummary);

                SwitchPresetsService.Enabled = false;
                Assert.Null(new RetroGameViewModel(za).PresetSummary);
            }
            finally { SwitchPresetsService.Enabled = was; }
        }
    }
}
