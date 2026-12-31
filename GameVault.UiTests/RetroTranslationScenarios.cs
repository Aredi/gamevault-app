using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using gamevault.Helper;
using gamevault.Helper.Integrations;
using gamevault.UserControls;

namespace GameVault.UiTests
{
    /// <summary>A retro game's fan translations: listed on its page from RomM's "translation" folder, the French first, chosen, downloaded as it starts.</summary>
    public class RetroTranslationScenarios
    {
        [AvaloniaFact]
        public async Task TheFrenchTranslation_IsOfferedOnTheGamesPage_AndComesIntoItsFolderWhenChosen()
        {
            var session = await TestSession.GetAsync();
            SanctuaryService.Current = session.Server.Url;
            var game = new RetroGame { Id = 80, Name = "Mother", FileName = "Mother.nes", Multi = true, Platform = new RetroPlatform { Slug = "nes", Name = "NES" } };
            string folder = RetroService.Folder(game, session.LibraryRoot);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Mother.nes"), "nes");
            var before = RetroArchManager.GameTranslations;
            var window = new Window { Width = 1400, Height = 900 };
            try
            {
                var page = new RetroGameViewUserControl(game);
                window.Content = page;
                window.Show();
                var stat = page.FindControl<StackPanel>("uiTranslationStat")!;
                await TestSession.WaitUntil(() => stat.IsVisible, TimeSpan.FromSeconds(10), "the translations listed");
                var choice = page.FindControl<ComboBox>("uiTranslation")!;
                Assert.Equal(new[] { gamevault.Localization.Loc.T("Original version"), "Mother (FR)", "Mother (EN)" }, (IEnumerable<string>)choice.ItemsSource!);
                // The original until one is chosen
                Assert.Equal(0, choice.SelectedIndex);
                Assert.Null(await RetroTranslationsService.ReadyAsync(game));

                choice.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("translation/Mother (FR).bps", RetroTranslationsService.Chosen(game));
                // Downloaded as the game starts, then kept in its folder
                string? patch = await RetroTranslationsService.ReadyAsync(game);
                Assert.Equal(Path.Combine(folder, "translation", "Mother (FR).bps"), patch);
                Assert.Equal(FakeGameVaultServer.TranslationPatch, File.ReadAllBytes(patch!));
                Assert.True(session.Server.TranslationDownloads.TryDequeue(out int downloaded));
                Assert.Equal(802, downloaded);
                Assert.Equal(patch, await RetroTranslationsService.ReadyAsync(game));
                Assert.True(session.Server.TranslationDownloads.IsEmpty);
                // Not the launch file
                Assert.Equal("Mother.nes", Path.GetFileName(game.RomFile));

                // Shown again on the page; back to the original
                var again = new RetroGameViewUserControl(game);
                window.Content = again;
                Dispatcher.UIThread.RunJobs();
                var choiceAgain = again.FindControl<ComboBox>("uiTranslation")!;
                await TestSession.WaitUntil(() => choiceAgain.SelectedIndex == 1, TimeSpan.FromSeconds(10), "the translation chosen shown");
                choiceAgain.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                Assert.Null(RetroTranslationsService.Chosen(game));
                Assert.Null(await RetroTranslationsService.ReadyAsync(game));
            }
            finally
            {
                window.Close();
                RetroArchManager.GameTranslations = before;
                SanctuaryService.Current = SanctuaryService.Url;
                Directory.Delete(folder, true);
            }
        }
    }
}
