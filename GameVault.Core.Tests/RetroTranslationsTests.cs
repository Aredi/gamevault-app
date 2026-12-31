using GameVault.Core.Retro;

namespace GameVault.Core.Tests
{
    /// <summary>Fan translations: the patches of a game's "translation" folder, the French first, given to RetroArch.</summary>
    public class RetroTranslationsTests
    {
        [Fact]
        public void ThePatchesOfTheTranslationFolder_TheServersAndTheOnesHere_OnceEach_TheFrenchFirst()
        {
            var remote = new[]
            {
                new RetroUpdates.RemoteFile(1, "Mother 3.gba", 32_000_000, null),
                new RetroUpdates.RemoteFile(2, "translation/Mother 3 (EN) v1.3.ips", 5_000_000, "translation"),
                new RetroUpdates.RemoteFile(3, "translation/Mother 3 [T+Fre].ups", 5_000_000, "translation"),
                new RetroUpdates.RemoteFile(4, "translation/readme.txt", 100, "translation"),
                new RetroUpdates.RemoteFile(5, "../translation/evil.bps", 100, "translation"),
                // RomM's category without the folder's name: its patch still
                new RetroUpdates.RemoteFile(6, "Mother 3 Clean.bps", 100, "translation"),
                new RetroUpdates.RemoteFile(7, "hack/Mother 3 Hard.bps", 100, "hack"),
            };
            var here = new[] { "Mother 3.gba", "translation\\Mother 3 [T+Fre].ups", "translation/Mother 3 Traduction VF.bps" };

            var patches = RetroTranslations.Of(remote, here);

            Assert.Equal(new[] { "Mother 3 Traduction VF", "Mother 3 [T+Fre]", "Mother 3 (EN) v1.3", "Mother 3 Clean" }, patches.Select(p => p.Name));
            // Here only, and on the server too (its RomM file kept)
            Assert.Null(patches[0].Id);
            Assert.Equal(3, patches[1].Id);
            Assert.True(patches[0].French);
            Assert.False(patches[2].French);
        }

        [Theory]
        [InlineData("Seiken Densetsu 3 (FR)", true)]
        [InlineData("Final Fantasy V - Traduction française", true)]
        [InlineData("Final Fantasy V Français v2", true)]
        [InlineData("Terranigma (Fra)", true)]
        [InlineData("Mother 3 (EN) v1.3", false)]
        [InlineData("Front Mission", false)]
        public void AFrenchPatch_IsKnownByItsName(string name, bool french) => Assert.Equal(french, RetroTranslations.IsFrench(name));

        [Fact]
        public void RetroArch_GetsThePatchByItsKind_OnlyForTheCoresThatPatchInMemory()
        {
            var layout = new RetroArchLayout("/data/retroarch", windows: false);
            Assert.Equal(new[] { "-L", "/data/retroarch/cores/snes9x_libretro.so", "--config", "/data/retroarch/sanctuaryvault.cfg", "--bps", "/games/sd3/translation/sd3 (FR).bps",
                "-v", "--log-file", "/data/retroarch/retroarch.log", "/games/sd3/sd3.sfc" }, layout.Arguments("snes9x", "/games/sd3/sd3.sfc", patch: "/games/sd3/translation/sd3 (FR).bps"));
            Assert.Equal("--ips", RetroTranslations.Flag("a.IPS"));
            Assert.Null(RetroTranslations.Flag("a.xdelta"));
            Assert.True(RetroTranslations.CanPatch(RetroSystems.All["snes"]));
            Assert.True(RetroTranslations.CanPatch(RetroSystems.All["gba"]));
            Assert.False(RetroTranslations.CanPatch(RetroSystems.All["psx"]));
        }
    }
}
