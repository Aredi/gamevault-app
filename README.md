[![logo](https://gamevau.lt/img/logo-text-and-image-sbs.png)](https://gamevau.lt)

> [!NOTE]
> **SanctuaryVault is an unofficial, non-commercial fork of [Phalcode/gamevault-app](https://github.com/Phalcode/gamevault-app)**, distributed under the same [CC BY-NC-SA 4.0](http://creativecommons.org/licenses/by-nc-sa/4.0/) license. It is not affiliated with or endorsed by Phalcode.
>
> **Changes from upstream:**
> - All features previously gated behind a GameVault+ subscription are available without a Phalcode account: premium themes, community themes, animated (GIF) avatars, multiple server profiles, cloud saves, Steam shortcut sync, Discord Rich Presence, and `gamevault://` install/uninstall links.
> - The Phalcode account login (OIDC + embedded WebView2), the subscription lookup and the in-app upsell UI were removed. The *GameVault+* settings tab is now called *Integrations*.
> - The license status is no longer included in analytics payloads.
> - The client was ported from WPF to **Avalonia**: one code base for **Windows and Linux**.
> - Windows installer with automatic updates (Velopack), Linux AppImage.
> - Linux: Proton / Wine version per game (like on the Steam Deck), automatic protonfixes (umu database) and winetricks components.
> - Download queue with a schedule, full offline mode, collections, played / never played filters, disk cleanup, notifications for new games.
> - "Install & Play" (download, extract, install silently and start in one click) and a "Publish a Game" assistant in the admin console.
> - Game updates: a new version published on the server is announced and installed in one click; saves and settings stay.
> - Faster, safer downloads: big archives come in several parts at once, interrupted downloads resume, damaged archives are downloaded again.
> - Cloud save conflicts between computers are detected and resolved by the user instead of overwriting saves; replaced saves are kept in a history.
> - French translation (Settings → Application → Language).
> - A new interface that puts the games and their covers first: a showcase (featured game, continue playing, recently added, collections), a gallery with adjustable cover size or a shelf layout, game pages in the colors of their cover, a foldable navigation bar, the same style for downloads, community and settings.
> - Quick search with Ctrl+K (games, pages, actions).
> - Living-room mode for the TV and the Steam Deck: the whole client with a gamepad, on the whole screen (F11 or the bar's *Living-room mode*). Playnite's Fullscreen mode works too, with the GameVault extension.
> - .NET 10, smaller packages, end-to-end UI tests in CI.
>
> If you enjoy GameVault, please consider supporting the original developers (see below).

## Download ⬇️

Get the [latest release](https://github.com/Aredi/gamevault-app/releases/latest):

| System | File | |
|---|---|---|
| Windows | `SanctuaryVault-win-Setup.exe` | Installer, updates itself |
| Windows | `SanctuaryVault-win-Portable.zip` | No installation |
| Linux | `SanctuaryVault.AppImage` | `chmod +x SanctuaryVault.AppImage`, updates itself |
| Linux | `SanctuaryVault-linux-x64.tar.gz` | Portable |
| Steam Deck | `SanctuaryVault-SteamDeck.desktop` | Installs everything in one double-click, see below |

The Windows installer is not code-signed: if SmartScreen warns about it, choose *More info* → *Run anyway*.

On Linux, Windows games need Wine, or [umu-launcher](https://github.com/Open-Wine-Components/umu-launcher) for Proton. Builds of GE-Proton and Wine can also be downloaded in *Settings → Linux*. Extraction uses 7-Zip (`sudo apt install 7zip`).

### Steam Deck

1. Switch to the Desktop Mode: Steam button → *Power* → *Switch to Desktop*.
2. Download [`SanctuaryVault-SteamDeck.desktop`](https://github.com/Aredi/gamevault-app/releases/latest/download/SanctuaryVault-SteamDeck.desktop), then double-click it and choose *Execute* (or *Continue*). If Firefox saved it as `.desktop.download`, rename it first to remove `.download`.
3. At the end, start it and sign in with *Remember Me*: easier here than in the Gaming Mode.
4. Back in the Gaming Mode, SanctuaryVault is in *Library* → *Non-Steam*. It opens in its living-room mode, with the gamepad.

To leave the living-room mode: Menu button → *Leave the living-room mode*. *Living-room mode* in the bar brings it back, and its *Settings* → *Start* choose whether it opens by itself. If the buttons do nothing, pick a *Gamepad* layout in Steam's controller settings for SanctuaryVault.

Or, in Konsole:

```bash
curl -fsSL https://raw.githubusercontent.com/Aredi/gamevault-app/avalonia/packaging/steamdeck/install.sh | bash
```

It installs the client (which then updates itself), 7-Zip and Proton (umu-launcher) in your home folder, and adds SanctuaryVault to Steam with its pictures. No administrator password is needed, and SteamOS updates leave it in place. Run it again to repair the installation.

# GameVault Application

## Introduction

**What is GameVault?**  
GameVault is an innovative gaming platform providing a self-hosted, source-available alternative to popular gaming platforms. It lets you and your friends enjoy DRM-free games stored on your file server in an organized way. Think of it as a self-hosted Steam. The project you are looking at right now is the client application.
  
**Learn More & Get Started**  
[You can learn more about the project and find useful guides and information on the official Website.](https://gamevau.lt)
  
## Support 🤝

We're working hard in our free time to provide you, your friends, and families with the best self-hosted gaming experience.  
It would mean a lot to us if you could support us developers by [getting GameVault+](https://gamevau.lt/gamevault-plus).

Alternatively, you can support us by donating us some spare dollars on any of these platforms:

- [Ko-Fi](https://ko-fi.com/phalcode)
- [Liberapay](https://liberapay.com/Phalcode)
- [GitHub Sponsors](https://github.com/sponsors/Phalcode)
- [PayPal](https://paypal.me/phalcode)

**TIP FOR DONATORS:**  
If you connect your Discord account to Ko-Fi, you'll automatically receive the "@Supporters" role and permanently stand out in our Discord members list. If you donate through a different platform and want to obtain the role, simply send us a message with your receipt as proof that you're truly a Supporter. 🌟

## License 📜

**[CC BY-NC-SA 4.0](http://creativecommons.org/licenses/by-nc-sa/4.0/)**

This work is licensed under a [Creative Commons Attribution-NonCommercial-ShareAlike 4.0 International License](http://creativecommons.org/licenses/by-nc-sa/4.0/).

This project is not and never was open-source. [Click here to learn why.](https://gamevau.lt/blog/2023/07/13/)

## Legal Disclaimer ⚖️

GameVault manages DRM-free games and is solely a tool to address this need. We are not responsible for the content or files users store or share.

When we say DRM-free games, we only mean games obtained legally. While GameVault can theoretically be used with illegally obtained games, we do not endorse or support piracy.

Users must be aware of and comply with copyright laws in their respective jurisdictions. We encourage responsible and legal use of GameVault. Unlawful use is strictly improper and unauthorized.
