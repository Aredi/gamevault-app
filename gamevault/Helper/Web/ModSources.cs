using GameVault.Core.Library;
using GameVault.Core.Retro;
using gamevault.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace gamevault.Helper
{
    /// <summary>A mod in a site's list.</summary>
    public sealed class ModItem
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string? Image { get; init; }
        public string CategoryName { get; init; } = "";
        /// <summary>"♥ 120", "⬇ 1.2 M".</summary>
        public string Score { get; init; } = "";
        public long Size { get; init; }
        public bool Installed { get; set; }
    }

    /// <summary>A file of a mod, one to choose.</summary>
    public sealed class ModFileItem
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public long Size { get; init; }
        public string? Description { get; init; }
        /// <summary>Unix seconds.</summary>
        public long AddedAt { get; init; }
        /// <summary>The site's own file (GameBanana's), or Nexus Mods' download key.</summary>
        internal object? Raw { get; init; }

        /// <summary>"ultracam_261.zip · Version 2.6.1 · 127 KB".</summary>
        public string Text => string.Join(" · ", new[] { Description, Name, Converter.GameSizeConverter.Text(Size) }.Where(t => !string.IsNullOrWhiteSpace(t)));
        public SwitchMods.ModFile AsModFile(int index) => new(index, Name, Size, Description, AddedAt);
    }

    public sealed class ModDetail
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string? Description { get; init; }
        public string? Url { get; init; }
        public List<ModFileItem> Files { get; init; } = new();
        internal object? Raw { get; init; }
    }

    /// <summary>A downloaded archive to put in the game: the mod chosen, or one it needs (Thunderstore's).</summary>
    internal sealed record ModPiece(string Archive, PcMod Mod, bool BepInEx);

    /// <summary>A site of mods: the game found by its name, its mods by the most downloaded, a mod's files downloaded.</summary>
    internal abstract class ModSource
    {
        /// <summary>The ledger's source: "" for GameBanana, "thunderstore", "nexus".</summary>
        public abstract string Id { get; }
        public abstract string Name { get; }
        /// <summary>Whether the site has the game; remembered once found.</summary>
        public abstract Task<bool> FindGameAsync(string game);
        /// <returns>A page of the game's mods, and whether there are more.</returns>
        public abstract Task<(List<ModItem> Mods, bool More)> ModsAsync(string? search, int page);
        public abstract Task<ModDetail?> ModAsync(ModItem mod);
        /// <summary>The mod's file in the folder, and the mods it needs and the game does not have yet (<paramref name="installed"/>: the keys of this site's mods there).</summary>
        public abstract Task<List<ModPiece>> DownloadAsync(ModDetail mod, ModFileItem file, string folder, IReadOnlySet<string> installed, IProgress<double>? progress, CancellationToken ct);
        /// <summary>The key a mod of this site has in the ledger.</summary>
        public virtual string KeyOf(PcMod mod) => mod.Key;
        public virtual string NoFile => Loc.T("No file of this mod can be installed.");

        /// <summary>"31,155,242" → "31 M", for the lists.</summary>
        protected static string Count(long count) => count switch
        {
            >= 1_000_000 => (count / 1_000_000d).ToString(count >= 10_000_000 ? "0" : "0.#", CultureInfo.CurrentCulture) + " M",
            >= 1_000 => (count / 1_000d).ToString(count >= 10_000 ? "0" : "0.#", CultureInfo.CurrentCulture) + " k",
            _ => count.ToString(CultureInfo.CurrentCulture),
        };
    }

    /// <summary>GameBanana's mods: checked by its antivirus, the clean files only.</summary>
    internal sealed class GameBananaSource : ModSource
    {
        private int? gameId;

        public override string Id => "";
        public override string Name => "GameBanana";
        public override string NoFile => Loc.T("No file of this mod can be installed (none passed GameBanana's antivirus).");
        public override string KeyOf(PcMod mod) => mod.ModId.ToString();

        public override async Task<bool> FindGameAsync(string game) => (gameId ??= await GameBanana.FindGameAsync(game)) != null;

        public override async Task<(List<ModItem> Mods, bool More)> ModsAsync(string? search, int page)
        {
            var (mods, more) = await GameBanana.ModsAsync(gameId!.Value, search, page);
            return (mods.Select(m => new ModItem { Id = m.Id.ToString(), Name = m.Name, Image = m.Image, CategoryName = m.CategoryName, Score = $"♥ {m.Likes}" }).ToList(), more);
        }

        public override async Task<ModDetail?> ModAsync(ModItem mod)
        {
            GameBananaModPage? page = await GameBanana.ModAsync(int.Parse(mod.Id));
            return page == null ? null : new ModDetail
            {
                Id = mod.Id,
                Name = page.Name,
                Description = page.Description,
                Url = page.Url,
                Raw = page,
                Files = page.Files.Select(f => new ModFileItem { Id = f.Id.ToString(), Name = f.Name, Size = f.Size, Description = f.Description, AddedAt = f.AddedAt, Raw = f }).ToList(),
            };
        }

        public override async Task<List<ModPiece>> DownloadAsync(ModDetail mod, ModFileItem file, string folder, IReadOnlySet<string> installed, IProgress<double>? progress, CancellationToken ct)
        {
            var own = (GameBananaFile)file.Raw!;
            string archive = await GameBanana.DownloadAsync(own, folder, progress, ct);
            return new() { new(archive, new PcMod { ModId = int.Parse(mod.Id), FileId = own.Id, Name = mod.Name }, false) };
        }
    }
}
