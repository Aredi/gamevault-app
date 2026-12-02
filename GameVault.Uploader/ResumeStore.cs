using System.Collections.Concurrent;

namespace GameVault.Uploader
{
    /// <summary>
    /// "Resume on another device": each player's last retro game, on which device, and whether it was left at its exact
    /// moment (a quick-resume state sent with the saves). While it runs, another of the player's devices may ask to take
    /// it over: the device playing it saves, closes it and sends the saves, then says it ended.
    /// </summary>
    // shortcut: kept in memory, a restart forgets the last games (the game is still resumed by pressing Play); keep it on disk once players ask for it after a restart
    public sealed class ResumeStore
    {
        public static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);
        /// <summary>A game said running for longer without news: its device closed or lost its network.</summary>
        public static readonly TimeSpan RunningFresh = TimeSpan.FromMinutes(3);
        /// <summary>A takeover the playing device did not answer: dropped.</summary>
        public static readonly TimeSpan HandoffFor = TimeSpan.FromMinutes(2);

        public const string Asked = "asked", Closing = "closing", Ready = "ready", Failed = "failed";

        /// <param name="Exact">Ended with its exact moment saved and sent.</param>
        /// <param name="CanHandOff">The device can close it when asked (RetroArch's consoles).</param>
        /// <param name="Since">When it started, kept while the same device says the same game and when it ends.</param>
        public sealed record Session(string DeviceId, string DeviceName, string Platform, int RomId, string Name, string PlatformName,
            bool Running, bool Exact, bool CanHandOff, DateTimeOffset At, DateTimeOffset Since);

        /// <param name="Platform">The game taken over (its device may run two).</param>
        public sealed record Handoff(string Id, string FromDevice, string ToDevice, string ToName, string Status, DateTimeOffset At, string Platform, int RomId);

        private sealed class Entry
        {
            public Session? Session;
            public Handoff? Handoff;
        }

        private readonly ConcurrentDictionary<int, Entry> players = new();

        private Entry Of(int userId) => players.GetOrAdd(userId, _ => new Entry());

        /// <summary>Old news dropped: a game ended a day ago, a running one gone silent (ended then, its moment unknown), an unanswered takeover.</summary>
        private static void Clean(Entry entry, DateTimeOffset now)
        {
            if (entry.Session is { Running: true } running && now - running.At >= RunningFresh)
                entry.Session = running with { Running = false, Exact = false };
            if (entry.Session is { } session && now - session.At >= KeptFor)
                entry.Session = null;
            if (entry.Handoff is { } handoff && now - handoff.At >= HandoffFor)
                entry.Handoff = null;
        }

        /// <summary>A device says the game it plays (each minute while it runs), or that it ended.</summary>
        public void Set(int userId, Session now)
        {
            Entry entry = Of(userId);
            lock (entry)
            {
                Clean(entry, now.At);
                if (entry.Session is { Running: true } before && before.DeviceId == now.DeviceId && before.Platform == now.Platform && before.RomId == now.RomId)
                    now = now with { Since = before.Since };
                if (entry.Handoff is { } handoff)
                {
                    // The device asked to close it did: the asking one takes it now
                    if (!now.Running && now.DeviceId == handoff.FromDevice && handoff.Status is Asked or Closing)
                        entry.Handoff = handoff with { Status = Ready, At = now.At };
                    // The asking device plays: the takeover is over
                    else if (now.Running && now.DeviceId == handoff.ToDevice)
                        entry.Handoff = null;
                }
                entry.Session = now;
            }
        }

        public (Session? Session, Handoff? Handoff) Get(int userId, DateTimeOffset now)
        {
            if (!players.TryGetValue(userId, out Entry? entry))
                return (null, null);
            lock (entry)
            {
                Clean(entry, now);
                return (entry.Session, entry.Handoff);
            }
        }

        public enum AskResult { Asked, NotRunning, SameDevice, CannotHandOff, Busy }

        /// <summary>Another device of the player asks to take over the game running.</summary>
        public (AskResult Result, Handoff? Handoff) Ask(int userId, string deviceId, string deviceName, DateTimeOffset now)
        {
            Entry entry = Of(userId);
            lock (entry)
            {
                Clean(entry, now);
                if (entry.Session is not { Running: true } session)
                    return (AskResult.NotRunning, null);
                if (session.DeviceId == deviceId)
                    return (AskResult.SameDevice, null);
                if (!session.CanHandOff)
                    return (AskResult.CannotHandOff, null);
                if (entry.Handoff is { Status: Asked or Closing } pending && pending.FromDevice == session.DeviceId)
                {
                    // Asked again from the same device: the same takeover; another device's is going on
                    if (pending.ToDevice == deviceId)
                        return (AskResult.Asked, pending);
                    return (AskResult.Busy, null);
                }
                entry.Handoff = new Handoff(Guid.NewGuid().ToString("N"), session.DeviceId, deviceId, deviceName, Asked, now, session.Platform, session.RomId);
                return (AskResult.Asked, entry.Handoff);
            }
        }

        /// <summary>The takeover the device playing has to do, if any.</summary>
        public Handoff? PendingFor(int userId, string deviceId, DateTimeOffset now)
        {
            if (!players.TryGetValue(userId, out Entry? entry))
                return null;
            lock (entry)
            {
                Clean(entry, now);
                return entry.Handoff is { Status: Asked } handoff && handoff.FromDevice == deviceId ? handoff : null;
            }
        }

        /// <summary>The device playing says it closes the game, or could not; false when there is no such takeover.</summary>
        public bool Report(int userId, string id, string status, DateTimeOffset now)
        {
            if (!players.TryGetValue(userId, out Entry? entry))
                return false;
            lock (entry)
            {
                Clean(entry, now);
                if (entry.Handoff is not { } handoff || handoff.Id != id)
                    return false;
                // Closed already (it said it ended): stays ready
                if (handoff.Status != Ready)
                    entry.Handoff = handoff with { Status = status, At = now };
                return true;
            }
        }
    }
}
