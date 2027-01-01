using GameVault.Core.Library;

namespace GameVault.Core.Tests
{
    /// <summary>PC games' mods: put where the game has the same folders, the game's files kept, taken away again.</summary>
    public class PcModsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"gv-pcmods-{Guid.NewGuid():N}");
        private string Game => Path.Combine(root, "game");
        private string Mod => Path.Combine(root, "mod");

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        private static void Put(string folder, params string[] paths)
        {
            foreach (string path in paths)
            {
                string file = Path.Combine(folder, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, (folder.EndsWith("mod") ? "mod:" : "game:") + path);
            }
        }

        private string Text(string path) => File.ReadAllText(Path.Combine(Game, path));

        [Fact]
        public void AModInAFolderOfItsName_LandsOnTheGamesFolders_AndTakenAway_PutsTheGamesFilesBack()
        {
            Put(Game, "Files/Skyrim.exe", "Files/Data/Textures/sky.dds", "Files/Data/Skyrim.esm", "gamevault-exec");
            Put(Mod, "Better Sky/Data/Textures/sky.dds", "Better Sky/Data/Textures/clouds.dds", "Better Sky/Data/BetterSky.esp", "Better Sky/README.txt");

            var place = PcMods.Place(Game, Mod, Path.Combine(Game, "Files"));

            Assert.Equal(("Better Sky", "Files"), place);
            PcMods.Install(Game, Mod, place!.Value, 12, 34, "Better Sky");
            Assert.Equal("mod:Better Sky/Data/Textures/sky.dds", Text("Files/Data/Textures/sky.dds"));
            Assert.Equal("mod:Better Sky/Data/BetterSky.esp", Text("Files/Data/BetterSky.esp"));
            Assert.False(File.Exists(Path.Combine(Game, "Files/README.txt")));
            var mod = Assert.Single(PcMods.Installed(Game));
            Assert.Equal((12, 34, "Better Sky"), (mod.ModId, mod.FileId, mod.Name));

            PcMods.Remove(Game, 12);

            Assert.Equal("game:Files/Data/Textures/sky.dds", Text("Files/Data/Textures/sky.dds"));
            Assert.False(File.Exists(Path.Combine(Game, "Files/Data/Textures/clouds.dds")));
            Assert.False(File.Exists(Path.Combine(Game, "Files/Data/BetterSky.esp")));
            Assert.Empty(PcMods.Installed(Game));
        }

        [Fact]
        public void UnrealPacks_GoInTheGamesModsFolder_NotTheEngines()
        {
            Put(Game, "Engine/Content/Paks/engine.pak", "Hogwarts/Binaries/Win64/Hogwarts.exe", "Hogwarts/Content/Paks/Hogwarts-Windows.pak");
            Put(Mod, "NoVignette_P.pak");

            var place = PcMods.Place(Game, Mod, Path.Combine(Game, "Hogwarts/Binaries/Win64"));

            Assert.Equal(("", "Hogwarts/Content/Paks/~mods"), place);
            PcMods.Install(Game, Mod, place!.Value, 1, 1, "No vignette");
            Assert.True(File.Exists(Path.Combine(Game, "Hogwarts/Content/Paks/~mods/NoVignette_P.pak")));
            PcMods.Remove(Game, 1);
            // The folder it made goes with it
            Assert.False(Directory.Exists(Path.Combine(Game, "Hogwarts/Content/Paks/~mods")));
        }

        [Fact]
        public void LoadersAndPlugins_GoBesideTheProgram_OrInBepInEx()
        {
            Put(Game, "Files/Game.exe", "Files/Game_Data/level0", "Files/config.ini", "Files/Sub/config.ini");
            Put(Mod, "dinput8.dll", "config.ini");
            Assert.Equal(("", "Files"), PcMods.Place(Game, Mod, Path.Combine(Game, "Files")));

            Directory.Delete(Mod, true);
            Put(Game, "Files/BepInEx/plugins/Other.dll", "Files/winhttp.dll");
            Put(Mod, "MorePlayers/MorePlayers.dll");
            Assert.Equal(("MorePlayers", "Files/BepInEx/plugins"), PcMods.Place(Game, Mod, Path.Combine(Game, "Files")));
        }

        [Fact]
        public void TheGamesModsFolder_KeepsTheModsOwnFolder_AndNothingSaysWhere_IsNull()
        {
            Put(Game, "Stardew Valley.exe", "Mods/ConsoleCommands/manifest.json", "Content/Data/x.xnb");
            Put(Mod, "Lookup Anything/manifest.json", "Lookup Anything/LookupAnything.dll");
            Assert.Equal(("", "Mods"), PcMods.Place(Game, Mod, Game));

            Directory.Delete(Path.Combine(Game, "Mods"), true);
            Assert.Null(PcMods.Place(Game, Mod, null));
        }

        [Fact]
        public void TwoModsOnOneFile_TheSecondKeepsTheGamesOriginal_AndAnUpdatedFileIsLeftAlone()
        {
            Put(Game, "Data/hero.dds", "Data/sword.dds", "Game.exe");
            Put(Mod, "Data/hero.dds");
            PcMods.Install(Game, Mod, ("", ""), 1, 1, "Hero A");
            File.WriteAllText(Path.Combine(Mod, "Data/hero.dds"), "mod B");
            Put(Mod, "Data/sword.dds");
            PcMods.Install(Game, Mod, ("", ""), 2, 2, "Hero B");

            PcMods.Remove(Game, 2);
            // B had A's file: the game's own comes back
            Assert.Equal("game:Data/hero.dds", Text("Data/hero.dds"));
            Assert.Empty(Assert.Single(PcMods.Installed(Game)).Files);

            PcMods.Install(Game, Mod, ("", ""), 3, 3, "Sword");
            // An update of the game replaces the file: it is the game's again, not put back to the old one
            File.WriteAllText(Path.Combine(Game, "Data/sword.dds"), "game v2 and longer");
            PcMods.Remove(Game, 3);
            Assert.Equal("game v2 and longer", Text("Data/sword.dds"));
        }

        [Fact]
        public void NothingGoesOutsideTheGame_NorInItsOwnFolders()
        {
            Put(Game, "Game.exe", "Data/a.dds");
            Put(Mod, "Data/a.dds");
            Assert.Throws<InvalidDataException>(() => PcMods.Install(Game, Mod, ("", "../elsewhere"), 1, 1, "Bad"));
            Assert.Throws<InvalidDataException>(() => PcMods.Install(Game, Mod, ("", "gamevault-mods"), 1, 1, "Bad"));
            Assert.Equal("game:Data/a.dds", Text("Data/a.dds"));
        }
    
        [Fact]
        public void BepInExsPack_GoesBesideTheProgram_AndAThunderstoreMod_InItsOwnPluginsFolder()
        {
            Put(Game, "Valheim/valheim.exe", "Valheim/valheim_Data/level0");
            string pack = Path.Combine(root, "pack"), plugin = Path.Combine(root, "plugin");
            Put(pack, "manifest.json", "icon.png", "BepInExPack_Valheim/winhttp.dll", "BepInExPack_Valheim/doorstop_config.ini", "BepInExPack_Valheim/BepInEx/core/BepInEx.dll");
            Put(plugin, "manifest.json", "plugins/ConfigManager.dll", "config/cm.cfg", "README.md");

            var packPlaces = PcMods.PlaceBepInEx(pack, "denikson-BepInExPack_Valheim", "Valheim");
            Assert.Equal(("BepInExPack_Valheim", "Valheim"), Assert.Single(packPlaces));
            PcMods.Install(Game, pack, packPlaces, new PcMod { Source = "thunderstore", Key = "denikson-BepInExPack_Valheim", Name = "BepInExPack", Version = "5.4.2333" });
            PcMods.Install(Game, plugin, PcMods.PlaceBepInEx(plugin, "Azumatt-ConfigManager", "Valheim"), new PcMod { Source = "thunderstore", Key = "Azumatt-ConfigManager", Name = "ConfigManager" });

            Assert.True(File.Exists(Path.Combine(Game, "Valheim/winhttp.dll")));
            Assert.True(File.Exists(Path.Combine(Game, "Valheim/BepInEx/core/BepInEx.dll")));
            Assert.False(File.Exists(Path.Combine(Game, "Valheim/icon.png")));
            Assert.True(File.Exists(Path.Combine(Game, "Valheim/BepInEx/plugins/Azumatt-ConfigManager/ConfigManager.dll")));
            Assert.True(File.Exists(Path.Combine(Game, "Valheim/BepInEx/config/cm.cfg")));
            Assert.True(File.Exists(Path.Combine(Game, "Valheim/BepInEx/plugins/Azumatt-ConfigManager/manifest.json")));
            Assert.Equal(new[] { "thunderstore-denikson-BepInExPack_Valheim", "thunderstore-Azumatt-ConfigManager" }, PcMods.Installed(Game).Select(m => m.Id));

            PcMods.Remove(Game, "thunderstore-Azumatt-ConfigManager");
            Assert.False(Directory.Exists(Path.Combine(Game, "Valheim/BepInEx/plugins/Azumatt-ConfigManager")));
            Assert.True(File.Exists(Path.Combine(Game, "Valheim/BepInEx/core/BepInEx.dll")));
            Assert.Throws<InvalidDataException>(() => PcMods.Install(Game, plugin, new[] { ("", "") }, new PcMod { Source = "nexus", Key = "../x" }));
        }
}
}
