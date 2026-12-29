using GameVault.Core.Couch;
using Xunit;

namespace GameVault.Core.Tests
{
    /// <summary>The living-room mode's looks, kept and given as files.</summary>
    public class CouchThemeTests
    {
        [Fact]
        public void ATheme_ChangesTheLook_AndNothingOfThePlayers()
        {
            var mine = new CouchSettings { SoundVolume = 25, Genre = "RPG", BackgroundFolder = "/home/me/pictures", Buttons = CouchSettings.PlayStation, Trailers = false };
            mine.Apps.Add(new CouchApp("Kodi", "/usr/bin/kodi"));
            CouchTheme arcade = CouchTheme.Ready.Single(t => t.Name == "Arcade");
            CouchSettings now = CouchTheme.Read(arcade.Write())!.On(mine)!;
            Assert.Equal(("synthwave", "retro", "square", "#E0559B", false), (now.Background, now.SoundPack, now.Corners, now.Accent, now.DynamicColors));
            Assert.Equal((25, "RPG", "/home/me/pictures", CouchSettings.PlayStation, false), (now.SoundVolume, now.Genre, now.BackgroundFolder, now.Buttons, now.Trailers));
            Assert.Equal("Kodi", Assert.Single(now.Apps).Name);
            // Back to the first one
            Assert.Equal(("game", "soft", ""), (CouchTheme.Ready[0].On(now)!.Background, CouchTheme.Ready[0].On(now)!.SoundPack, CouchTheme.Ready[0].On(now)!.Accent));
        }

        [Fact]
        public void EveryReadyTheme_HasValuesTheModeKnows()
        {
            foreach (CouchTheme theme in CouchTheme.Ready)
            {
                CouchSettings on = theme.On(new CouchSettings())!;
                foreach (string name in CouchSettings.Choices.Keys.Where(k => theme.Look.ContainsKey(k)))
                    Assert.Equal((string?)theme.Look[name], on.Get(name));
            }
        }

        [Fact]
        public void ThePlayersPictures_StayTheirs()
        {
            CouchTheme mine = CouchTheme.Of("Mine", new CouchSettings { Background = "folder", LoginBackground = "folder", BackgroundFolder = "/home/me/pictures", Layout = "panel" });
            Assert.DoesNotContain("pictures", mine.Write());
            CouchSettings on = mine.On(new CouchSettings())!;
            Assert.Equal(("game", "game", "panel"), (on.Background, on.LoginBackground, on.Layout));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not a theme")]
        [InlineData("[]")]
        [InlineData("{\"name\":\"x\"}")]
        [InlineData("{\"name\":\" \",\"look\":{}}")]
        [InlineData("{\"name\":5,\"look\":{}}")]
        public void AFileThatIsNotATheme_IsNotRead(string text) => Assert.Null(CouchTheme.Read(text));

        [Fact]
        public void AFileFromElsewhere_ReachesOnlyTheLook()
        {
            CouchTheme odd = CouchTheme.Read("{\"name\":\"Odd\",\"look\":{\"Layout\":\"spiral\",\"Accent\":\"red; x\",\"Apps\":[{\"Name\":\"a\",\"Path\":\"/bin/sh\"}],\"SoundVolume\":0}}")!;
            CouchSettings on = odd.On(new CouchSettings { Layout = "panel" })!;
            Assert.Equal(("signature", "", 0, 100), (on.Layout, on.Accent, on.Apps.Count, on.SoundVolume));
            // A value of another kind: not applied at all
            Assert.Null(CouchTheme.Read("{\"name\":\"Bad\",\"look\":{\"Glow\":\"yes\"}}")!.On(new CouchSettings()));
        }

        [Fact]
        public void AThemesName_MakesAFileName()
        {
            Assert.Equal("Néon - 80.svtheme", CouchTheme.FileName(" Néon - 80 "));
            Assert.Equal("etcpasswd.svtheme", CouchTheme.FileName("../etc/passwd"));
            Assert.Equal("theme.svtheme", CouchTheme.FileName("???"));
        }
    }
}
