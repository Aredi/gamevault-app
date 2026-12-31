using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    public class GameVersionsTests
    {
        private static readonly ServerVersion Old = new(1, "v1.07", "/files/Queens Domain (v1.07) (W_P).7z", 1000, new DateTime(2026, 11, 2));
        private static readonly ServerVersion Newest = new(2, "v1.08", "/files/Queens Domain (v1.08) (W_P).7z", 1200, new DateTime(2026, 12, 27));
        private static readonly ServerVersion Odd = new(3, null, "/files/Queens Domain (W_P).7z", 900, new DateTime(2026, 12, 1));

        [Fact]
        public void TheDefaultComesFirst_ThenTheLastAdded()
        {
            Assert.Equal(new[] { 2, 3, 1 }, GameVersions.Ordered(new[] { Old, Odd, Newest }, Newest.FilePath).Select(v => v.Id));
            // A server whose default is an older file (by its version text): still first
            Assert.Equal(new[] { 1, 2, 3 }, GameVersions.Ordered(new[] { Old, Odd, Newest }, @"\files\Queens Domain (v1.07) (W_P).7z").Select(v => v.Id));
        }

        [Fact]
        public void TheInstalledVersion_IsFoundByItsFile_ElseByItsVersionText()
        {
            Assert.True(GameVersions.IsInstalled(Old, new InstalledVersion("v1.08", Old.FilePath, "1000")));// the file decides
            Assert.False(GameVersions.IsInstalled(Newest, new InstalledVersion("v1.08", Old.FilePath, "1000")));
            Assert.True(GameVersions.IsInstalled(Newest, new InstalledVersion(" V1.08 ", null, null)));// installed before files were recorded
            Assert.False(GameVersions.IsInstalled(Odd, new InstalledVersion(null, null, null)));
        }

        [Fact]
        public void AVersionIsNamed_ByItsTag_ElseItsFile()
        {
            Assert.Equal("v1.07", GameVersions.Label(Old));
            Assert.Equal("Queens Domain (W_P)", GameVersions.Label(Odd));
            Assert.Equal("#4", GameVersions.Label(new ServerVersion(4, " ", null, 0, null)));
        }
    }
}
