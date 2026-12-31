using GameVault.Core.Couch;

namespace GameVault.Core.Tests
{
    public class CouchBatteryTests
    {
        [Fact]
        public void SdlAndXInputLevels_AreTheSameSteps()
        {
            Assert.Equal(PadPower.Low, CouchBattery.FromSdl(1));
            Assert.Equal(PadPower.Full, CouchBattery.FromSdl(5));
            Assert.Equal(PadPower.Wired, CouchBattery.FromSdl(4));
            Assert.Equal(PadPower.Unknown, CouchBattery.FromSdl(-1));
            Assert.Equal(PadPower.Medium, CouchBattery.FromXInput(3, 2));
            Assert.Equal(PadPower.Wired, CouchBattery.FromXInput(1, 3));
            Assert.Equal(PadPower.Unknown, CouchBattery.FromXInput(0xFF, 3));
            Assert.False(CouchBattery.Shown(PadPower.Wired));
            Assert.True(CouchBattery.Shown(PadPower.Empty));
            Assert.Equal(1, CouchBattery.Bars(PadPower.Low));
        }

        [Fact]
        public void ALowBattery_IsToldOnce_ThenWhenEmpty_ThenAgainOnlyAfterACharge()
        {
            var warnings = new CouchBattery.Warnings();
            Assert.Empty(warnings.Check(new[] { ("Xbox 1", PadPower.Medium) }));
            Assert.Equal(new[] { ("Xbox 1", PadPower.Low) }, warnings.Check(new[] { ("Xbox 1", PadPower.Low) }));
            Assert.Empty(warnings.Check(new[] { ("Xbox 1", PadPower.Low) }));
            // SDL says nothing for a moment: not a charge
            Assert.Empty(warnings.Check(new[] { ("Xbox 1", PadPower.Unknown) }));
            Assert.Empty(warnings.Check(new[] { ("Xbox 1", PadPower.Low) }));
            Assert.Equal(new[] { ("Xbox 1", PadPower.Empty) }, warnings.Check(new[] { ("Xbox 1", PadPower.Empty) }));
            Assert.Empty(warnings.Check(new[] { ("Xbox 1", PadPower.Low) }));
            // Plugged in, then low again another evening
            Assert.Empty(warnings.Check(new[] { ("Xbox 1", PadPower.Wired) }));
            Assert.Equal(new[] { ("Xbox 1", PadPower.Low) }, warnings.Check(new[] { ("Xbox 1", PadPower.Low) }));
            // Each gamepad on its own
            Assert.Equal(new[] { ("DualSense 2", PadPower.Low) }, warnings.Check(new[] { ("Xbox 1", PadPower.Low), ("DualSense 2", PadPower.Low) }));
        }
    }
}
