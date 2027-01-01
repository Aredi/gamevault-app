using GameVault.Core;
using GameVault.Core.Library;
using gamevault.Helper.Integrations;
using gamevault.Localization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>
    /// Thunderstore's mods (thunderstore.io, read without an account): BepInEx mods of Unity games (Valheim, Lethal
    /// Company, Risk of Rain 2...), each with the mods it needs, BepInEx's own pack among them.
    /// </summary>
    internal sealed class ThunderstoreSource : ModSource
    {
        /// <summary>Another address in the tests.</summary>
        public static string Api { get; set; } = "https://thunderstore.io";
        private const int MostPieces = 60;

        private sealed class Community
        {
            [JsonPropertyName("identifier")] public string Identifier { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
        }

        private sealed class Communities
        {
            [JsonPropertyName("results")] public List<Community> Results { get; set; } = new();
            [JsonPropertyName("pagination")] public Pagination? Pagination { get; set; }
        }

        private sealed class Pagination
        {
            [JsonPropertyName("next_link")] public string? Next { get; set; }
        }

        private sealed class Listing
        {
            [JsonPropertyName("next")] public string? Next { get; set; }
            [JsonPropertyName("results")] public List<Listed> Results { get; set; } = new();
        }

        private sealed class Listed
        {
            [JsonPropertyName("namespace")] public string Namespace { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("icon_url")] public string? Icon { get; set; }
            [JsonPropertyName("download_count")] public long Downloads { get; set; }
            [JsonPropertyName("size")] public long Size { get; set; }
            [JsonPropertyName("is_deprecated")] public bool Deprecated { get; set; }
            [JsonPropertyName("is_nsfw")] public bool Nsfw { get; set; }
            [JsonPropertyName("categories")] public List<Community> Categories { get; set; } = new();
        }

        private sealed class Package
        {
            [JsonPropertyName("namespace")] public string Namespace { get; set; } = "";
            [JsonPropertyName("name")] public string Name { get; set; } = "";
            [JsonPropertyName("latest")] public Version Latest { get; set; } = new();
        }

        private sealed class Version
        {
            [JsonPropertyName("version_number")] public string Number { get; set; } = "";
            [JsonPropertyName("description")] public string? Description { get; set; }
            [JsonPropertyName("download_url")] public string Url { get; set; } = "";
            [JsonPropertyName("dependencies")] public List<string> Dependencies { get; set; } = new();
        }

        private static Task<List<Community>>? communities;
        private string? community;

        public override string Id => "thunderstore";
        public override string Name => "Thunderstore";

        private static async Task<T?> GetAsync<T>(string url, CancellationToken ct = default)
        {
            using HttpResponseMessage response = await HttpClients.Shared.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(ct));
        }

        /// <summary>All of Thunderstore's games, once: a few pages.</summary>
        private static async Task<List<Community>> AllCommunitiesAsync()
        {
            var all = new List<Community>();
            string? url = Api + "/api/experimental/community/";
            for (int page = 0; url != null && page < 20; page++)
            {
                var found = await GetAsync<Communities>(url);
                all.AddRange(found?.Results ?? new());
                url = found?.Pagination?.Next;
            }
            return all;
        }

        public override async Task<bool> FindGameAsync(string game)
        {
            if (community != null)
                return true;
            string simple = GameBanana.Simple(game);
            if (simple.Length == 0)
                return false;
            var task = communities ??= AllCommunitiesAsync();
            List<Community> all;
            try { all = await task; }
            catch
            {
                // Tried again the next time
                communities = null;
                throw;
            }
            community = (all.FirstOrDefault(c => GameBanana.Simple(c.Name) == simple || GameBanana.Simple(c.Identifier) == simple)
                ?? all.FirstOrDefault(c => GameBanana.Simple(c.Name) is { Length: >= 6 } name && (name.Contains(simple) || simple.Contains(name))))?.Identifier;
            return community != null;
        }

        /// <summary>Forgets the games, for the tests.</summary>
        internal static void Forget() => communities = null;

        public override async Task<(List<ModItem> Mods, bool More)> ModsAsync(string? search, int page)
        {
            string url = $"{Api}/api/cyberstorm/listing/{Uri.EscapeDataString(community!)}/?ordering=most-downloaded&page={page}"
                + (string.IsNullOrWhiteSpace(search) ? "" : "&q=" + Uri.EscapeDataString(search.Trim()));
            var listing = await GetAsync<Listing>(url);
            // Not r2modman, the mod manager itself: a program, not a mod
            var mods = (listing?.Results ?? new()).Where(m => !m.Deprecated && !m.Nsfw && !(m.Namespace == "ebkr" && m.Name == "r2modman")).Select(m => new ModItem
            {
                Id = $"{m.Namespace}-{m.Name}",
                Name = m.Name.Replace('_', ' '),
                Image = m.Icon,
                CategoryName = m.Categories.FirstOrDefault()?.Name ?? "",
                Score = "⬇ " + Count(m.Downloads),
                Size = m.Size,
            }).ToList();
            return (mods, listing?.Next != null);
        }

        private static (string Namespace, string Name) Split(string key)
        {
            int dash = key.IndexOf('-');
            return dash <= 0 ? throw new InvalidDataException($"Not a Thunderstore package: '{key}'") : (key[..dash], key[(dash + 1)..]);
        }

        private static async Task<Package?> PackageAsync(string key, CancellationToken ct = default)
        {
            var (ns, name) = Split(key);
            return await GetAsync<Package>($"{Api}/api/experimental/package/{Uri.EscapeDataString(ns)}/{Uri.EscapeDataString(name)}/", ct);
        }

        public override async Task<ModDetail?> ModAsync(ModItem mod)
        {
            Package? package = await PackageAsync(mod.Id);
            if (package == null || string.IsNullOrEmpty(package.Latest.Url))
                return null;
            var (ns, name) = Split(mod.Id);
            return new ModDetail
            {
                Id = mod.Id,
                Name = mod.Name,
                Description = package.Latest.Description,
                Url = $"https://thunderstore.io/c/{community}/p/{ns}/{name}/",
                Raw = package,
                Files = new() { new ModFileItem { Id = package.Latest.Number, Name = $"{mod.Id}-{package.Latest.Number}.zip", Size = mod.Size, Description = Loc.F("Version {0}", package.Latest.Number) } },
            };
        }

        /// <summary>"denikson-BepInExPack_Valheim-5.4.2333" → "denikson-BepInExPack_Valheim".</summary>
        internal static string KeyOfDependency(string dependency) =>
            dependency.LastIndexOf('-') is int dash and > 0 ? dependency[..dash] : dependency;

        /// <summary>The mod, after the mods it needs (theirs first) that the game does not have yet.</summary>
        public override async Task<List<ModPiece>> DownloadAsync(ModDetail mod, ModFileItem file, string folder, IReadOnlySet<string> installed, IProgress<double>? progress, CancellationToken ct)
        {
            var order = new List<(string Key, Version Version)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            async Task VisitAsync(string key, Package? known)
            {
                if (!seen.Add(key))
                    return;
                if (key.Equals("LavaGang-MelonLoader", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(Loc.T("This mod needs MelonLoader, which SanctuaryVault does not install: its page says how to install it."));
                if (seen.Count > MostPieces)
                    throw new InvalidDataException(Loc.T("This mod needs too many others: its page says how to install it."));
                Package package = known ?? await PackageAsync(key, ct) ?? throw new InvalidDataException($"Thunderstore has no '{key}'");
                foreach (string dependency in package.Latest.Dependencies)
                {
                    string needed = KeyOfDependency(dependency);
                    if (!installed.Contains(needed))
                        await VisitAsync(needed, null);
                }
                order.Add((key, package.Latest));
            }
            await VisitAsync(mod.Id, mod.Raw as Package);

            var pieces = new List<ModPiece>();
            for (int i = 0; i < order.Count; i++)
            {
                var (key, version) = order[i];
                if (!version.Url.StartsWith(Api + "/", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Not a Thunderstore download");
                string target = Path.Combine(folder, key);
                Directory.CreateDirectory(target);
                string archive = Path.Combine(target, "package.zip");
                int at = i;
                await RetroArchManager.DownloadAsync(version.Url, archive, done => progress?.Report((at + Math.Min(1, done)) / order.Count), ct);
                string name = key == mod.Id ? mod.Name : Split(key).Name.Replace('_', ' ');
                pieces.Add(new(archive, new PcMod { Source = Id, Key = key, Name = name, Version = version.Number }, true));
            }
            return pieces;
        }
    }
}
