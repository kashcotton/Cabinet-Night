#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$PWD"
ID="$(python3 -c 'import json;print(json.load(open("plugin/plugin.json"))["id"])')"
VERSION="$(python3 -c 'import json;print(json.load(open("plugin/plugin.json"))["version"])')"
RIDS=("$@"); [ ${#RIDS[@]} -eq 0 ] && RIDS=(win-x64 linux-x64 linux-arm64)
OUT="$ROOT/dist/release"

CF_VERSION="2026.12.2"
cf_asset() { case "$1" in
  win-x64) echo cloudflared-windows-amd64.exe ;;
  linux-x64) echo cloudflared-linux-amd64 ;;
  linux-arm64) echo cloudflared-linux-arm64 ;; esac; }
cf_sha() { case "$1" in
  win-x64) echo 6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264 ;;
  linux-x64) echo 758796d8fdea3c095a6899865e50a7a80b99d12d63a6e0e881ac14dcb1da51c2 ;;
  linux-arm64) echo 4dcab96c353485a9b7f3919c2762f2875560553469460c821a696b6f16e2d947 ;; esac; }
platform() { case "$1" in win-*) echo windows ;; linux-*) echo linux ;; osx-*) echo macos ;; esac; }
arch() { echo "${1#*-}"; }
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

rm -rf "$OUT"; mkdir -p "$OUT"
packages=()
for rid in "${RIDS[@]}"; do
  echo "== $rid"
  stage="$ROOT/dist/stage-$rid"
  rm -rf "$stage" "$ROOT/dist/publish-$rid"; mkdir -p "$stage/tools"
  dotnet publish src/CabinetNight/CabinetNight.csproj -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -o "$ROOT/dist/publish-$rid" -nologo -v quiet
  exe=CabinetNight; [ "$(platform "$rid")" = windows ] && exe=CabinetNight.exe
  cp "$ROOT/dist/publish-$rid/$exe" "$stage/"
  cp plugin/plugin.json plugin/icon.png README.md LICENSE THIRD_PARTY_NOTICES.md "$stage/"
  cp src/CabinetNight/wwwroot/fonts/OFL-*.txt "$stage/"
  if [ "${CN_SKIP_CLOUDFLARED:-0}" != 1 ]; then
    cf="$(fetch_cloudflared "$rid")"
    if [ "$(platform "$rid")" = windows ]; then cp "$cf" "$stage/tools/cloudflared.exe"; else cp "$cf" "$stage/tools/cloudflared"; chmod 755 "$stage/tools/cloudflared"; fi
  fi
  [ "$(platform "$rid")" != windows ] && chmod 755 "$stage/$exe"
  asset="$ID-$(platform "$rid")-$(arch "$rid").zip"
  find "$stage" -exec touch -t 202001010000 {} +
  (cd "$stage" && find . -type f | LC_ALL=C sort | sed 's|^\./||' | zip -qX -@ "$OUT/$asset")
  packages+=("$(platform "$rid")|$(arch "$rid")|$asset|$(sha256 "$OUT/$asset")")
  echo "  -> dist/release/$asset"
done

python3 - "$OUT/hyperhq-plugin.json" "${packages[@]}" <<'PY'
import json, sys
out, *rows = sys.argv[1:]
plugin = json.load(open("plugin/plugin.json"))
packages = [dict(zip(("platform", "arch", "asset", "sha256"), r.split("|"))) for r in rows]
json.dump({"schemaVersion": 1, "plugin": plugin, "packages": packages}, open(out, "w"), indent=2)
open(out, "a").write("\n")
PY
echo "== dist/release/hyperhq-plugin.json ($VERSION)"
