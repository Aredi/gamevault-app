namespace GameVault.Core.Couch
{
    /// <summary>How full a gamepad's battery is, as SDL and XInput tell it (by steps, never a percentage).</summary>
    public enum PadPower { Unknown, Empty, Low, Medium, Full, Wired }

    /// <summary>
    /// The batteries of the wireless gamepads, shown beside the clock of the living-room mode, and a word when one
    /// runs low (once, again when it is lower still, and again only after it was charged).
    /// </summary>
    public static class CouchBattery
    {
        /// <summary>SDL_JoystickCurrentPowerLevel: -1 unknown, 0 empty (≤5 %), 1 low (≤20 %), 2 medium (≤70 %), 3 full, 4 wired, 5 max.</summary>
        public static PadPower FromSdl(int level) => level switch
        {
            0 => PadPower.Empty,
            1 => PadPower.Low,
            2 => PadPower.Medium,
            3 or 5 => PadPower.Full,
            4 => PadPower.Wired,
            _ => PadPower.Unknown,
        };

        /// <summary>XInputGetBatteryInformation: its type (0 none, 1 wired, 0xFF unknown, else a battery) and level (0 to 3).</summary>
        public static PadPower FromXInput(byte type, byte level) => type switch
        {
            0 or 0xFF => PadPower.Unknown,
            1 => PadPower.Wired,
            _ => level switch { 0 => PadPower.Empty, 1 => PadPower.Low, 2 => PadPower.Medium, _ => PadPower.Full },
        };

        /// <summary>A battery worth showing: a wireless gamepad that says how full it is.</summary>
        public static bool Shown(PadPower power) => power is PadPower.Empty or PadPower.Low or PadPower.Medium or PadPower.Full;

        /// <summary>Bars lit out of 3.</summary>
        public static int Bars(PadPower power) => power switch { PadPower.Full => 3, PadPower.Medium => 2, PadPower.Low => 1, _ => 0 };

        public static bool IsLow(PadPower power) => power is PadPower.Low or PadPower.Empty;

        /// <summary>Remembers which gamepads were told about, so a low battery is said once, not at each look.</summary>
        public sealed class Warnings
        {
            private readonly Dictionary<string, PadPower> told = new();

            /// <summary>The gamepads to tell about now: low or empty, and not told at this level or a lower one yet.</summary>
            public List<(string Pad, PadPower Power)> Check(IEnumerable<(string Pad, PadPower Power)> pads)
            {
                var tell = new List<(string, PadPower)>();
                foreach (var (pad, power) in pads)
                {
                    if (!IsLow(power))
                    {
                        // Charged (or plugged): a later low battery is told again
                        if (power != PadPower.Unknown)
                            told.Remove(pad);
                        continue;
                    }
                    if (told.TryGetValue(pad, out PadPower before) && (before == PadPower.Empty || before == power))
                        continue;
                    told[pad] = power;
                    tell.Add((pad, power));
                }
                return tell;
            }
        }
    }
}
