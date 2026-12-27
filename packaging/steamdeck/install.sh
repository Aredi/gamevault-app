#!/usr/bin/env bash
# Installs SanctuaryVault on a Steam Deck: the client, what its Windows games need (7-Zip, Proton through umu), and its
# entry in Steam for the Gaming Mode. Everything goes in the player's home: no administrator password, and nothing lost
# when SteamOS updates itself. Run again, it repairs or updates.
#   curl -fsSL https://raw.githubusercontent.com/Aredi/gamevault-app/avalonia/packaging/steamdeck/install.sh | bash
set -Eeuo pipefail

REPO=Aredi/gamevault-app
ART=https://raw.githubusercontent.com/$REPO/avalonia/packaging/steamdeck/steam-art
# Pinned: a new version is tried here before the players get it (change the version and its sum together)
UMU_URL=https://github.com/Open-Wine-Components/umu-launcher/releases/download/1.4.4/umu-launcher-1.4.4-zipapp.tar
UMU_SHA256=eb590691841f7fad3fc3ad8fd5db4ccb87849fe7948e62b28ece7a4ee48cc851
SEVENZIP_URL=https://github.com/ip7z/7zip/releases/download/26.06/7z2606-linux-x64.tar.xz
SEVENZIP_SHA256=2b539cf067b2ad48e1baa5093dbaa8818b73542d1222a0ffde9dc5f2922ea62e

app="$HOME/Applications/SanctuaryVault.AppImage"
bin="$HOME/.local/bin"
data="${XDG_DATA_HOME:-$HOME/.local/share}/GameVault" # the client's own folder (PlatformInfo.LocalDataDirectory)
step="préparation"

say() { printf '\n\033[1;35m▶ %s\033[0m\n' "$1"; }
ok() { printf '\033[1;32m✓ %s\033[0m\n' "$1"; }
warn() { printf '\033[1;33m! %s\033[0m\n' "$1"; }

fail() {
  trap - ERR
  printf '\n\033[1;31m✗ %s\033[0m\n' "$1" >&2
  if command -v kdialog > /dev/null; then kdialog --title SanctuaryVault --error "$1" 2> /dev/null || true; fi
  exit 1
}

fetch() { # url, sha256, file
  curl -fL --retry 3 --connect-timeout 20 --progress-bar -o "$3" "$1"
  echo "$2  $3" | sha256sum -c --status || fail "Le fichier téléchargé est abîmé ($(basename "$1")). Relancez l'installation."
}

install_app() {
  local release version url sha
  release=$(curl -fsSL --retry 3 --connect-timeout 20 "https://api.github.com/repos/$REPO/releases/latest")
  release=$(python3 -I -c '
import json, sys
release = json.load(sys.stdin)
asset = next(a for a in release["assets"] if a["name"] == "SanctuaryVault.AppImage")
print(release["tag_name"], asset["browser_download_url"], asset["digest"].removeprefix("sha256:"))' <<< "$release")
  read -r version url sha <<< "$release"
  if [ -f "$app" ] && echo "$sha  $app" | sha256sum -c --status; then
    ok "SanctuaryVault $version est déjà là"
    return
  fi
  mkdir -p "$(dirname "$app")"
  fetch "$url" "$sha" "$work/app"
  chmod +x "$work/app"
  mv -f "$work/app" "$app"
  ok "SanctuaryVault $version"
}

# The client looks for them in ~/.local/bin too (PlatformInfo.FindInPath)
install_tools() {
  mkdir -p "$bin"
  if [ ! -x "$bin/7zz" ]; then
    fetch "$SEVENZIP_URL" "$SEVENZIP_SHA256" "$work/7z.tar.xz"
    tar -xJf "$work/7z.tar.xz" -C "$bin" 7zz
  fi
  ok "7-Zip"
  fetch "$UMU_URL" "$UMU_SHA256" "$work/umu.tar"
  tar -xf "$work/umu.tar" -C "$work" umu/umu-run
  mv -f "$work/umu/umu-run" "$bin/umu-run"
  ok "umu (Proton)"
}

# Proton and its runtime now, with their progress on screen: else the first game seems frozen while they download.
# Same prefix as the client's default one.
prepare_proton() {
  mkdir -p "$data/prefix"
  if WINEPREFIX="$data/prefix" GAMEID=umu-default "$bin/umu-run" createprefix < /dev/null; then
    ok "Proton est prêt"
  else
    warn "Proton n'a pas pu être préparé : il se téléchargera au premier jeu, qui sera long à démarrer."
  fi
}

add_icon() {
  local desktop
  desktop=$(xdg-user-dir DESKTOP 2> /dev/null || true)
  launcher="${desktop:-$HOME/Desktop}/SanctuaryVault.desktop"
  mkdir -p "$(dirname "$launcher")" "$data"
  (cd "$work" && "$app" --appimage-extract GameVault.png > /dev/null)
  cp "$work/squashfs-root/GameVault.png" "$data/gamevault.png"
  # The menu's entry is written by the client itself at its first start
  cat > "$launcher" << END
[Desktop Entry]
Type=Application
Name=SanctuaryVault
Exec=$app
Icon=$data/gamevault.png
Terminal=false
Categories=Game;
END
  chmod +x "$launcher"
  ok "Icône sur le bureau"
}

# "<Steam account's config folder> <id>" for each SanctuaryVault among the non-Steam games
in_steam() {
  python3 -I - "$HOME/.steam/root" "$HOME/.local/share/Steam" << 'END'
import pathlib, re, sys
for file in {f.resolve() for root in sys.argv[1:] for f in pathlib.Path(root).glob("userdata/*/config/shortcuts.vdf")}:
    for game in re.finditer(rb"\x02appid\x00(.{4})\x01appname\x00SanctuaryVault[^\x00]*\x00\x01exe\x00[^\x00]*SanctuaryVault\.AppImage", file.read_bytes(), re.I | re.S):
        print(int.from_bytes(game[1], "little"), file.parent)
END
}

add_to_steam() {
  local found id config
  found=$(in_steam)
  if [ -z "$found" ]; then
    if ! command -v steam > /dev/null; then
      warn "Steam n'est pas installé : SanctuaryVault se lance depuis l'icône du bureau."
      return
    fi
    # What SteamOS's own "Add to Steam" does (its script changes name with the versions: steamos-, then holo-add-to-steam).
    # In the background: the command stays there as long as Steam does when it had to start it
    touch /tmp/addnonsteamgamefile
    setsid -f steam "steam://addnonsteamgame/$(python3 -I -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1], safe=""))' "$launcher")" > /dev/null 2>&1 < /dev/null
    for _ in $(seq "${STEAM_WAIT:-30}"); do
      sleep 1
      found=$(in_steam)
      [ -z "$found" ] || break
    done
  fi
  if [ -z "$found" ]; then
    warn "Steam n'a pas répondu. S'il n'y est pas : clic droit sur l'icône SanctuaryVault du bureau → « Ajouter à Steam »."
    return
  fi
  ok "SanctuaryVault est dans Steam"
  # Steam's names for a game's pictures; it reads them when it starts, as it does on the way to the Gaming Mode
  while read -r id config; do
    mkdir -p "$config/grid"
    curl -fsSL --retry 3 --connect-timeout 20 \
      -o "$config/grid/${id}p.png" "$ART/portrait.png" -o "$config/grid/$id.png" "$ART/landscape.png" \
      -o "$config/grid/${id}_hero.png" "$ART/hero.png" -o "$config/grid/${id}_logo.png" "$ART/logo.png" \
      || warn "Les images de SanctuaryVault dans Steam n'ont pas pu être téléchargées (sans gravité)."
  done <<< "$found"
}

main() {
  # Once: a failure inside $(...) also fails the line that holds it
  trap '[ "$BASH_SUBSHELL" -gt 0 ] || fail "L'\''installation s'\''est arrêtée (étape : $step). Vérifiez la connexion Internet, puis relancez-la."' ERR
  [ "$EUID" -ne 0 ] || fail "À lancer sans sudo : tout s'installe dans votre dossier personnel."
  [ "$(uname -sm)" = "Linux x86_64" ] || fail "Cet installateur est fait pour le Steam Deck et les PC Linux 64 bits."
  command -v curl > /dev/null && command -v python3 > /dev/null || fail "Il manque curl ou python3."
  work=$(mktemp -d)
  trap 'rm -rf "$work"' EXIT

  step="SanctuaryVault"; say "Téléchargement de SanctuaryVault"; install_app
  step="outils"; say "Outils pour les jeux Windows"; install_tools
  step="icône"; add_icon
  step="Proton"; say "Préparation de Proton (environ 1 Go, plusieurs minutes)"; prepare_proton
  step="Steam"; say "Ajout à Steam"; add_to_steam

  local message="SanctuaryVault est installé."
  if [ -n "$(in_steam)" ]; then
    message+=" En mode Jeu, il est dans Bibliothèque → Non-Steam et s'ouvre en mode salon, à la manette. Pour en sortir : bouton Menu → « Quitter le mode salon »."
  fi
  say "$message"
  if command -v kdialog > /dev/null && kdialog --title SanctuaryVault --yes-label "Lancer" --no-label "Fermer" \
    --yesno "$message\n\nLe lancer maintenant pour vous connecter ? C'est plus simple ici qu'en mode Jeu." 2> /dev/null; then
    setsid -f "$app" > /dev/null 2>&1 < /dev/null
  fi
}

# Called on the last line: a download cut in the middle runs nothing
main
