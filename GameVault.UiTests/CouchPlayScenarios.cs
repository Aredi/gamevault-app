using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using GameVault.Core.Couch;
using gamevault.Helper;
using gamevault.Localization;
using gamevault.Models;
using gamevault.UserControls;
using gamevault.ViewModels;

namespace GameVault.UiTests
{
    /// <summary>What the living-room mode no longer sends to the desktop for: the updates, the chat, a game left elsewhere, the save states, a game for tonight, the looks.</summary>
    public class CouchPlayScenarios
    {
        private static readonly RetroPlatform Nes = new() { Slug = "nes", Name = "NES" };
        private static List<RetroGame> Retro() => new()
        {
            new() { Id = 40, Name = "Zelda", FileName = "Zelda (E).nes", Platform = Nes },
            new() { Id = 43, Name = "Metroid", FileName = "Metroid (E).nes", Platform = Nes },
        };

        private static (CouchUserControl Couch, Window Window) Open(IEnumerable<Game> games, IEnumerable<RetroGame> retro)
        {
            var couch = new CouchUserControl();
            var window = new Window { Width = 1920, Height = 1080, Content = couch };
            window.Show();
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            couch.Settings = new CouchSettings();
            couch.Show(games, retro);
            return (couch, window);
        }

        private static CouchItem? Tile(CouchUserControl couch, string id) => couch.Tabs[0].Items.FirstOrDefault(i => i.Key == "tile:" + id);

        private static void Accept(CouchUserControl couch, string tile)
        {
            couch.Navigator.Select(0, couch.Tabs[0].Items.FindIndex(i => i.Key == "tile:" + tile));
            couch.Handle(CouchCommand.Accept);
        }

        private static CouchLine Selected(CouchUserControl couch) => couch.MenuLines[couch.Navigator.MenuLine];

        [AvaloniaFact]
        public async Task AGameWithANewerBuild_IsSaidOnItsCover_AndUpdatedFromItsScreen()
        {
            var session = await TestSession.GetAsync();
            var game = new Game { ID = 98601, Title = "Old Build", SortTitle = "old build", Type = GameType.WINDOWS_PORTABLE, Version = "1.1", Path = "/files/Old Build.zip", Size = "2000000" };
            var other = new Game { ID = 98602, Title = "Same Build", SortTitle = "same build", Type = GameType.WINDOWS_PORTABLE, Version = "2.0", Path = "/files/Same Build.zip", Size = "2000000" };
            var installs = new[] { game, other }.Select(g => new KeyValuePair<Game, string>(g, Path.Combine(session.LibraryRoot, "couch-update-" + g.ID))).ToList();
            foreach (var install in installs)
            {
                Directory.CreateDirectory(install.Value);
                InstallViewModel.Instance.InstalledGames.Add(install);
            }
            InstalledGameState.Record(installs[0].Value, new Game { Version = "1.0", Path = "/files/Old Build 1.0.zip", Size = "1000000" });
            InstalledGameState.Record(installs[1].Value, other);
            var (couch, window) = Open(new[] { game, other }, Retro());
            try
            {
                Assert.Null(Tile(couch, "updates"));
                await couch.LookForUpdatesAsync();
                Assert.Equal(Loc.Plural(1, "{0} game to update", "{0} games to update"), Tile(couch, "updates")!.Tile!.Subtitle);
                CouchTab library = couch.Tabs.Single(t => t.Name == Loc.T("Library"));
                Assert.Equal(new[] { true, false }, library.Items.Select(i => i.HasUpdate));

                // The home's tile lists it
                Accept(couch, "updates");
                Assert.Equal(CouchMenu.Updates, couch.Menu);
                Assert.Equal("Old Build", couch.MenuLines[0].Text);
                Assert.StartsWith(Loc.F("Update to {0}", "1.1"), couch.MenuLines[0].Detail);
                couch.Handle(CouchCommand.Back);

                // Its screen: after Play, and never "Install" for a game that is there
                couch.Navigator.Select(couch.Tabs.IndexOf(library), 0);
                couch.Handle(CouchCommand.Accept);
                Assert.Equal(new[] { Loc.T("Play"), Loc.F("Update to {0}", "1.1") }, couch.Actions.Take(2).Select(a => a.Text));
                Assert.DoesNotContain(couch.Actions, a => a.Text == Loc.T("Install"));
                couch.Handle(CouchCommand.NextTab);
                Assert.Equal("Same Build", couch.Current!.Title);
                Assert.DoesNotContain(couch.Actions, a => a.Text.StartsWith(Loc.T("Update")) || a.Text == Loc.T("Install"));
            }
            finally
            {
                window.Close();
                foreach (var install in installs)
                {
                    InstallViewModel.Instance.InstalledGames.Remove(install);
                    Directory.Delete(install.Value, true);
                }
            }
        }

        [AvaloniaFact]
        public async Task AFriendsMessage_IsRead_AndAnswered_FromTheCouch()
        {
            var session = await TestSession.GetAsync();
            var before = session.Server.Users.ToArray();
            session.Server.Users.Clear();
            session.Server.Users[1] = FakeGameVaultServer.Admin;
            session.Server.Users[2] = new User { ID = 2, Username = "Zoé", Role = PERMISSION_ROLE.USER, Activated = true, Progresses = Array.Empty<Progress>() };
            session.Server.Users[3] = new User { ID = 3, Username = "Malik", Role = PERMISSION_ROLE.USER, Activated = true, Progresses = Array.Empty<Progress>() };
            session.Server.Chat.Clear();
            session.Server.ChatReadAt.Clear();
            session.Server.ChatFrom(2, "Zoé", "tu viens jouer ?");
            SanctuaryService.Current = session.Server.Url;
            await ChatService.Instance.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            var (couch, window) = Open(Array.Empty<Game>(), Retro());
            try
            {
                Assert.Equal(Loc.Plural(1, "{0} message", "{0} messages"), Tile(couch, "chat")!.Tile!.Subtitle);
                Accept(couch, "chat");
                // Zoé's first, to be read; Malik, never written to, after
                await TestSession.WaitUntil(() => couch.Menu == CouchMenu.Chats && couch.MenuLines.Any(l => l.Text == "Malik"), TimeSpan.FromSeconds(10), "the conversations");
                Assert.Equal(("Zoé (1)", "tu viens jouer ?"), (couch.MenuLines[0].Text, couch.MenuLines[0].Detail));

                couch.Navigator.SelectLine(0);
                couch.Handle(CouchCommand.Accept);
                await TestSession.WaitUntil(() => couch.Menu == CouchMenu.Chat && couch.MenuLines.Any(l => l.Text == "tu viens jouer ?"), TimeSpan.FromSeconds(10), "Zoé's message");
                Assert.Equal("Zoé", couch.uiMenuTitle.Text);
                await TestSession.WaitUntil(() => ChatService.Instance.TotalUnread == 0, TimeSpan.FromSeconds(5), "the message read");

                // Answered with a ready made one: back in the conversation, on top of it
                await couch.MenuLines.Single(l => l.Text == Loc.T("A quick answer")).Run();
                Assert.Equal(CouchMenu.QuickReply, couch.Menu);
                await couch.MenuLines[0].Run();
                Assert.Equal(CouchMenu.Chat, couch.Menu);
                Assert.Equal((1, Loc.T("On my way!")), (session.Server.Chat["d-1-2"][^1].SenderId, session.Server.Chat["d-1-2"][^1].Text));
                Assert.Equal(new[] { Loc.T("On my way!"), "tu viens jouer ?" }, couch.MenuLines.Skip(2).Take(2).Select(l => l.Text));
                Assert.StartsWith(Loc.T("You"), couch.MenuLines[2].Detail);

                // B: the conversations, then the home
                couch.Handle(CouchCommand.Back);
                Assert.Equal(CouchMenu.Chats, couch.Menu);
                couch.Handle(CouchCommand.Back);
                Assert.False(couch.uiMenu.IsVisible);
            }
            finally
            {
                window.Close();
                session.Server.Chat.Clear();
                session.Server.ChatReadAt.Clear();
                await ChatService.Instance.RefreshAsync();
                Dispatcher.UIThread.RunJobs();
                SanctuaryService.Current = SanctuaryService.Url;
                session.Server.Users.Clear();
                foreach (var (id, user) in before)
                    session.Server.Users[id] = user;
            }
        }

        private static string Session(bool running, int minutesAgo) => JsonSerializer.Serialize(new
        {
            deviceId = "pc-salon-0002", deviceName = "PC-SALON", platform = "nes", romId = 40, name = "Zelda", platformName = "NES", running, exact = false, canHandOff = true,
            at = DateTimeOffset.UtcNow.AddMinutes(-2), since = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        });

        [AvaloniaFact]
        public async Task AGameLeftOnAnotherDevice_IsOfferedOnTheHome_TakenOverOrPutAside()
        {
            var session = await TestSession.GetAsync();
            var server = session.Server;
            SanctuaryService.Current = server.Url;
            server.ResumeHandoff = null;
            server.ResumeRefusal = null;
            server.ResumeSession = null;
            await Resume.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            var (couch, window) = Open(Array.Empty<Game>(), Retro());
            try
            {
                Assert.Null(Tile(couch, "handoff"));
                // It runs there: the tile comes by itself
                server.ResumeSession = Session(running: true, 61);
                await Resume.RefreshAsync();
                await TestSession.WaitUntil(() => Tile(couch, "handoff") != null, TimeSpan.FromSeconds(5), "the tile");
                Assert.Equal("Zelda · PC-SALON", Tile(couch, "handoff")!.Tile!.Subtitle);
                Accept(couch, "handoff");
                Assert.Equal((CouchMenu.Handoff, Loc.T("Continue here")), (couch.Menu, Selected(couch).Text));

                // Asked, then called off with B: still offered, the menu is not left
                Task taking = Selected(couch).Run();
                await TestSession.WaitUntil(() => server.ResumeHandoff != null, TimeSpan.FromSeconds(10), "the takeover asked");
                Assert.Contains(couch.MenuLines, l => l.Text == Loc.F("Asking {0} to save the game...", "PC-SALON"));
                couch.Handle(CouchCommand.Back);
                await taking;
                Assert.True(couch.uiMenu.IsVisible);
                Assert.Contains(couch.MenuLines, l => l.Text == Loc.T("Continue here"));

                // Ended there: from its last save; put aside, the tile goes
                server.ResumeSession = Session(running: false, 62);
                await Resume.RefreshAsync();
                await TestSession.WaitUntil(() => couch.MenuLines.Any(l => l.Text == Loc.T("Resume from the last save")), TimeSpan.FromSeconds(5), "the game ended there");
                await couch.MenuLines.Single(l => l.Text == Loc.T("Ignore")).Run();
                await TestSession.WaitUntil(() => Tile(couch, "handoff") == null, TimeSpan.FromSeconds(5), "the tile gone");
                Assert.False(couch.uiMenu.IsVisible);
            }
            finally
            {
                window.Close();
                server.ResumeSession = null;
                server.ResumeHandoff = null;
                await Resume.RefreshAsync();
                SanctuaryService.Current = SanctuaryService.Url;
            }
        }

        [AvaloniaFact]
        public async Task ARetroGamesSaveStates_AreAmongItsActions()
        {
            await TestSession.GetAsync();
            var kirby = new RetroGame { Id = 9521, Name = "Kirby", FileName = "Kirby State.nes", Platform = Nes };
            string folder = RetroService.Folder(kirby, SettingsViewModel.Instance.RootDirectories![0].Uri);
            string states = Path.Combine(RetroArchManager.Layout.StatesDirectory(RetroArchManager.Player), RetroArchManager.Layout.SaveFolderName(Nes.System.Core));
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(states);
            File.WriteAllText(Path.Combine(folder, "Kirby State.nes"), "rom");
            File.WriteAllText(Path.Combine(states, "Kirby State.state2"), "state");
            var (couch, window) = Open(Array.Empty<Game>(), new[] { kirby });
            try
            {
                couch.Navigator.Select(couch.Tabs.FindIndex(t => t.Name == "NES"), 0);
                couch.Handle(CouchCommand.Accept);
                await TestSession.WaitUntil(() => couch.Actions.Any(a => a.Text == Loc.F("Save states ({0})", 1)), TimeSpan.FromSeconds(10), "the save states");
                await couch.Actions.Single(a => a.Text == Loc.F("Save states ({0})", 1)).Run();
                Assert.Equal((CouchMenu.States, Loc.F("Slot {0}", 2)), (couch.Menu, couch.MenuLines[0].Text));
                couch.Handle(CouchCommand.Back);
                Assert.True(couch.uiDetails.IsVisible);
            }
            finally
            {
                window.Close();
                Directory.Delete(folder, true);
                File.Delete(Path.Combine(states, "Kirby State.state2"));
            }
        }

        [AvaloniaFact]
        public async Task AGameForTonight_IsDrawnAmongTheOnesChosen()
        {
            await TestSession.GetAsync();
            var games = Enumerable.Range(0, 6).Select(i => new Game
            {
                ID = 98650 + i, Title = $"Tonight {i}", SortTitle = $"tonight {i}", Type = GameType.WINDOWS_PORTABLE,
                Metadata = new GameMetadata { Title = $"Tonight {i}", AveragePlaytime = i < 3 ? 300 : 3000, Genres = new List<GenreMetadata> { new() { Name = i % 2 == 0 ? "Adventure" : "Strategy" } } },
            }).ToList();
            var (couch, window) = Open(games, Retro());
            try
            {
                Accept(couch, "random");
                Assert.Equal((CouchMenu.Tonight, Loc.F("Draw a game ({0})", 8)), (couch.Menu, couch.MenuLines[0].Text));
                await couch.MenuLines.Single(l => l.Text == Loc.F("Less than 10 h only: {0}", Loc.T("No"))).Run();
                await couch.MenuLines.Single(l => l.Text == Loc.F("Genre: {0}", Loc.T("all"))).Run();
                Assert.Equal(Loc.F("Genre: {0}", "Adventure"), couch.MenuLines[5].Text);
                Assert.Equal(Loc.F("Draw a game ({0})", 2), couch.MenuLines[0].Text);
                for (int i = 0; i < 4; i++)
                {
                    couch.DrawTonight(new Random(i), spin: false);
                    Assert.True(couch.uiDetails.IsVisible);
                    Assert.Contains(couch.Current!.Title, new[] { "Tonight 0", "Tonight 2" });
                }
            }
            finally { window.Close(); }
        }

        [AvaloniaFact]
        public async Task ALook_IsPutOn_Kept_AndFoundAgain()
        {
            await TestSession.GetAsync();
            var (couch, window) = Open(Array.Empty<Game>(), Retro());
            try
            {
                couch.Settings.SoundVolume = 25;
                couch.ShowSettingsPage("themes");
                await couch.MenuLines.Single(l => l.Text == Loc.T("Arcade")).Run();
                Assert.Equal(("synthwave", "retro", 25), (couch.Settings.Background, couch.Settings.SoundPack, couch.Settings.SoundVolume));
                Assert.Equal((CouchMenu.Custom, "themes"), (couch.Menu, couch.SettingsPage));

                couch.Settings.Layout = "panel";
                couch.SaveTheme("Zoé's look");
                File.WriteAllText(Path.Combine(CouchUserControl.ThemesFolder, "broken.svtheme"), "not a theme");
                Assert.Equal("Zoé's look", Assert.Single(CouchUserControl.KeptThemes()).Name);
                couch.ShowSettingsPage("themes");
                await couch.MenuLines.Single(l => l.Text == "SanctuaryVault").Run();
                Assert.Equal(("game", "signature"), (couch.Settings.Background, couch.Settings.Layout));
                await couch.MenuLines.Single(l => l.Text == "Zoé's look").Run();
                Assert.Equal(("synthwave", "panel"), (couch.Settings.Background, couch.Settings.Layout));
            }
            finally
            {
                couch.Settings = new CouchSettings();
                couch.SaveSettings();
                window.Close();
                if (Directory.Exists(CouchUserControl.ThemesFolder))
                    Directory.Delete(CouchUserControl.ThemesFolder, true);
            }
        }
    }
}
