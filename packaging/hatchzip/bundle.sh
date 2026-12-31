#!/usr/bin/env bash
# HatchZip beside the client (Lib/hatchzip): it extracts a game while it empties its archive, so a game whose two
# copies do not fit on the disk still installs, and an extraction stopped halfway continues. Pinned, checked by its
# sha256. Its licences go with it (LICENSE-UNRAR: its RAR decoder must ship with that licence).
#   packaging/hatchzip/bundle.sh <the published client's folder> <linux-x64|win-x64|osx-arm64>
set -euo pipefail

target=${1:?the folder of the published client}
version=v0.2.1
case "${2:?linux-x64, win-x64 or osx-arm64}" in
  linux-x64) file=hatchzip-x86_64-linux.tar.gz; sha=219a6bd4e7bd4ace418b89016ec87c8aebb64789e7f06d14950f513ff847a478 ;;
  win-x64) file=hatchzip-x86_64-windows.zip; sha=ec52fbe506f227efac93100c75ae98510805962028ad1d5bbd93a292d4fb1055 ;;
  osx-arm64) file=hatchzip-aarch64-macos.tar.gz; sha=9065c472d6a296b976de24281da00004f9f21d50140ffeec8188a305dfa14c63 ;;
  *) echo "unknown system: $2" >&2; exit 1 ;;
esac
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

curl -sfL -o "$work/$file" "https://github.com/xevrion/hatchzip/releases/download/$version/$file"
if command -v sha256sum > /dev/null; then
  echo "$sha  $work/$file" | sha256sum -c --quiet
else
  echo "$sha  $work/$file" | shasum -a 256 -c --quiet
fi

mkdir -p "$work/x" "$target/Lib/hatchzip"
case "$file" in
  *.zip)
    if command -v unzip > /dev/null; then unzip -q "$work/$file" -d "$work/x"; else 7z x -y -o"$work/x" "$work/$file" > /dev/null; fi
    cp "$work/x/hatchzip.exe" "$work/x/LICENSE-MIT.txt" "$work/x/LICENSE-APACHE.txt" "$work/x/LICENSE-UNRAR.txt" "$target/Lib/hatchzip/" ;;
  *)
    tar -xzf "$work/$file" -C "$work/x"
    folder="$work/x/${file%.tar.gz}"
    cp "$folder/hatchzip" "$target/Lib/hatchzip/"
    for licence in MIT APACHE UNRAR; do cp "$folder/LICENSE-$licence" "$target/Lib/hatchzip/LICENSE-$licence.txt"; done
    chmod +x "$target/Lib/hatchzip/hatchzip" ;;
esac
