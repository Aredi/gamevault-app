using GameVault.Core.Library;
using System.Collections.Generic;
using Xunit;

namespace GameVault.Core.Tests
{
    public class GameModeTests
    {
        [Fact]
        public void Apps_are_read_whatever_the_player_typed()
        {
            Assert.Equal(new[] { "chrome", "Spotify", "OneDrive" }, GameMode.Apps(" chrome.exe, Spotify;\nOneDrive ,CHROME "));
            Assert.Equal(new[] { "Teams" }, GameMode.Apps("\"C:\\Program Files\\Teams\\Teams.exe\""));
            Assert.Empty(GameMode.Apps("  "));
            Assert.Empty(GameMode.Apps(null));
        }

        [Fact]
        public void Only_apps_that_can_come_back_are_closed()
        {
            var running = new[]
            {
                new GameMode.Running("chrome", 1, @"C:\Chrome\chrome.exe", true),
                new GameMode.Running("chrome", 2, null, false),
                new GameMode.Running("Hidden", 3, null, true),
                new GameMode.Running("notepad", 4, @"C:\Windows\notepad.exe", true),
            };
            var close = GameMode.ToClose(running, new[] { "CHROME", "Hidden" });
            var app = Assert.Single(close);
            Assert.Equal(@"C:\Chrome\chrome.exe", app.Path);
            Assert.Equal(2, app.Processes.Count);
        }

        [Fact]
        public void An_app_asking_something_is_left_alone()
        {
            Assert.True(GameMode.MayEnd(new[] { new GameMode.Running("x", 1, "p", false) }));
            Assert.True(GameMode.MayEnd(new GameMode.Running[0]));
            Assert.False(GameMode.MayEnd(new[] { new GameMode.Running("x", 1, "p", false), new GameMode.Running("x", 2, "p", true) }));
        }

        [Fact]
        public void Apps_reopened_during_the_game_are_not_opened_twice()
        {
            var closed = new[] { ("chrome", @"C:\Chrome\chrome.exe"), ("Spotify", @"C:\Spotify.exe") };
            Assert.Equal(new[] { @"C:\Spotify.exe" }, GameMode.ToReopen(closed, new[] { "CHROME" }));
        }

        [Fact]
        public void Held_notifications_come_back_as_one()
        {
            Assert.Null(GameMode.Summary(new List<(string, string)>(), "T", n => ""));
            Assert.Equal(("A", "a"), GameMode.Summary(new List<(string, string)> { ("A", "a") }, "T", n => ""));
            var five = new List<(string, string)> { ("1", "a"), ("2", ""), ("3", "c"), ("4", "d"), ("5", "e") };
            var summary = GameMode.Summary(five, "T", n => $"+{n}")!.Value;
            Assert.Equal("T", summary.Title);
            Assert.Equal("5: e\n4: d\n3: c\n+2", summary.Message);
        }
    }
}
