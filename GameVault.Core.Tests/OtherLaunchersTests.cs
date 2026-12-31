using GameVault.Core.Couch;

namespace GameVault.Core.Tests
{
    public class OtherLaunchersTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-launchers-{Guid.NewGuid():N}");

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }

        private void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        private static string Manifest(string id, string name, int flags = 4) => $$"""
            "AppState"
            {
            	"appid"		"{{id}}"
            	"name"		"{{name}}"
            	"StateFlags"		"{{flags}}"
            	"installdir"		"{{name}}"
            }
            """;

        [Fact]
        public void SteamsGames_AreReadFromEveryLibrary_WithoutItsTools_NorTheOnesNotFullyInstalled()
        {
            string steam = Path.Combine(root, "Steam"), other = Path.Combine(root, "Games", "SteamLibrary");
            Write(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
                "libraryfolders"
                {
                	"0"
                	{
                		"path"		"{{steam.Replace("\\", "\\\\")}}"
                		"apps" { "367520" "123" }
                	}
                	"1"
                	{
                		"path"		"{{other.Replace("\\", "\\\\")}}"
                	}
                }
                """);
            Write(Path.Combine(steam, "steamapps", "appmanifest_367520.acf"), Manifest("367520", "Hollow Knight"));
            Write(Path.Combine(steam, "steamapps", "appmanifest_1493710.acf"), Manifest("1493710", "Proton Experimental"));
            Write(Path.Combine(other, "steamapps", "appmanifest_1245620.acf"), Manifest("1245620", "ELDEN RING", 6));// installed, an update waiting
            Write(Path.Combine(other, "steamapps", "appmanifest_570.acf"), Manifest("570", "Dota 2", 1026));// being downloaded
            Write(Path.Combine(steam, "appcache", "librarycache", "367520", "library_600x900.jpg"), "jpg");

            var games = OtherLaunchers.Sorted(OtherLaunchers.SteamGames(steam));
            Assert.Equal(new[] { "ELDEN RING", "Hollow Knight" }, games.Select(g => g.Name));
            Assert.Equal("steam://rungameid/1245620", games[0].Launch);
            Assert.Null(games[0].CoverFile);
            Assert.EndsWith("library_600x900.jpg", games[1].CoverFile);
            Assert.Contains("/367520/", games[1].CoverUrl);
        }

        [Fact]
        public void EpicsGames_AreItsComplete_Manifests_NotTheAddOns()
        {
            string manifests = Path.Combine(root, "Manifests"), installed = Path.Combine(root, "Epic", "Fortnite");
            Directory.CreateDirectory(installed);
            Write(Path.Combine(manifests, "a.item"), $$"""{"AppName":"Fortnite","DisplayName":"Fortnite","CatalogNamespace":"fn","CatalogItemId":"4fe7","MainGameAppName":"Fortnite","InstallLocation":"{{installed.Replace("\\", "\\\\")}}"}""");
            Write(Path.Combine(manifests, "b.item"), """{"AppName":"FortniteDLC","DisplayName":"A skin","CatalogNamespace":"fn","CatalogItemId":"9","MainGameAppName":"Fortnite"}""");
            Write(Path.Combine(manifests, "c.item"), """{"AppName":"Half","DisplayName":"Half done","CatalogNamespace":"h","CatalogItemId":"1","bIsIncompleteInstall":true}""");
            Write(Path.Combine(manifests, "d.item"), "not json");

            OtherGame game = Assert.Single(OtherLaunchers.EpicGames(manifests));
            Assert.Equal("Fortnite", game.Name);
            Assert.Equal("com.epicgames.launcher://apps/fn%3A4fe7%3AFortnite?action=launch&silent=true", game.Launch);
        }

        [Fact]
        public void AGogGame_IsStartedByItsProgram_NotItsDlc()
        {
            string exe = Path.Combine(root, "GOG", "Witcher", "witcher3.exe");
            Write(exe, "");
            var values = new Dictionary<string, string> { ["gameName"] = "The Witcher 3", ["exe"] = exe, ["launchParam"] = "-skipintro" };
            OtherGame game = OtherLaunchers.GogGame("1207664643", values)!;
            Assert.Equal(exe, game.Launch);
            Assert.Equal("-skipintro", game.Arguments);
            Assert.Equal(Path.GetDirectoryName(exe), game.WorkingDirectory);
            Assert.Null(OtherLaunchers.GogGame("2", new Dictionary<string, string>(values) { ["dependsOn"] = "1207664643" }));
            Assert.Null(OtherLaunchers.GogGame("3", new Dictionary<string, string> { ["gameName"] = "Gone", ["exe"] = Path.Combine(root, "nope.exe") }));
        }

        [Fact]
        public void TheVdfReader_ReadsNestedSections_AndEscapedPaths()
        {
            var vdf = OtherLaunchers.ParseVdf("\"a\" { \"Path\" \"D:\\\\Games\" \"b\" { \"c\" \"1\" } }");
            var a = (Dictionary<string, object>)vdf["A"];
            Assert.Equal(@"D:\Games", a["path"]);
            Assert.Equal("1", ((Dictionary<string, object>)a["b"])["c"]);
        }
    }
}
