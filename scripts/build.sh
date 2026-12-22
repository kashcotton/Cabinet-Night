#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$PWD"
VERSION="$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' plugin/plugin.json | head -1)"
RIDS=("$@"); [ ${#RIDS[@]} -eq 0 ] && RIDS=(win-x64 linux-x64)

CF_VERSION="2026.12.2"
cf_asset() { case "$1" in win-x64) echo cloudflared-windows-amd64.exe ;; linux-x64) echo cloudflared-linux-amd64 ;; esac; }
cf_sha()   { case "$1" in
  win-x64)   echo 6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264 ;;
  linux-x64) echo 758796d8fdea3c095a6899865e50a7a80b99d12d63a6e0e881ac14dcb1da51c2 ;; esac; }
sha256() { if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }

fetch_cloudflared() {
  local rid="$1" asset; asset="$(cf_asset "$rid")"
  local out="$ROOT/.cache/cloudflared-$CF_VERSION/$asset"
  mkdir -p "$(dirname "$out")"
  if [ ! -f "$out" ] || [ "$(sha256 "$out")" != "$(cf_sha "$rid")" ]; then
    echo "  downloading cloudflared $CF_VERSION ($asset)" >&2
    curl -fsSL --retry 3 -o "$out.part" "https://github.com/cloudflare/cloudflared/releases/download/$CF_VERSION/$asset"
    local got; got="$(sha256 "$out.part")"
    if [ "$got" != "$(cf_sha "$rid")" ]; then
      echo "  cloudflared checksum mismatch for $asset: got $got" >&2; exit 1
    fi
    mv "$out.part" "$out"
  fi
  echo "$out"
}

for rid in "${RIDS[@]}"; do
  echo "== $rid"
  stage="$ROOT/dist/stage-$rid-$(date +%Y%m%d%H%M%S)/cabinet-night"  # fresh dir each run, never reuses stale files
  mkdir -p "$stage/tools"
  dotnet publish src/CabinetNight/CabinetNight.csproj -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -o "$ROOT/dist/publish-$rid" -nologo -v quiet
  exe=CabinetNight; [ "$rid" = win-x64 ] && exe=CabinetNight.exe
  cp "$ROOT/dist/publish-$rid/$exe" "$stage/"
  cp plugin/plugin.json plugin/icon.png README.md THIRD_PARTY_NOTICES.md "$stage/"
  cp src/CabinetNight/wwwroot/fonts/OFL-*.txt "$stage/"
  if [ "${CN_SKIP_CLOUDFLARED:-0}" != 1 ]; then
    cf="$(fetch_cloudflared "$rid")"
    if [ "$rid" = win-x64 ]; then cp "$cf" "$stage/tools/cloudflared.exe"; else cp "$cf" "$stage/tools/cloudflared"; chmod +x "$stage/tools/cloudflared"; fi
  fi
  [ "$rid" != win-x64 ] && chmod +x "$stage/$exe"
  zip_path="$ROOT/dist/cabinet-night-$VERSION-$rid.zip"
  (cd "$(dirname "$stage")" && zip -qr -X "$zip_path.part" cabinet-night) && mv -f "$zip_path.part" "$zip_path"
  echo "  -> ${zip_path#$ROOT/}"
done
