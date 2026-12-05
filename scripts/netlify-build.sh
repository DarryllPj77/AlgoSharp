#!/usr/bin/env bash
# Netlify build: the landing page plus the static Blazor WebAssembly app (Library and visualizers) in one folder.
# Netlify's build image has no .NET 10 SDK, so it is installed first with Microsoft's dotnet-install script.
set -euo pipefail

if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -q '^10\.'; then
  curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet"
  export PATH="$HOME/.dotnet:$PATH"
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

OUT="${NETLIFY_OUT:-.netlify-dist}"
PUB="${NETLIFY_PUBLISH_TMP:-.netlify-publish}"
rm -rf "$OUT" "$PUB"
dotnet publish src/AlgoSharp.Client -c Release -o "$PUB"

mkdir -p "$OUT/js"
cp -R "$PUB/wwwroot/." "$OUT/"
# Static files the shared components use, from the server-hosted app (one source for both).
cp src/AlgoSharp.Web/wwwroot/app.css "$OUT/"
cp src/AlgoSharp.Web/wwwroot/js/app.js src/AlgoSharp.Web/wwwroot/js/nav.js src/AlgoSharp.Web/wwwroot/js/sound.js "$OUT/js/"
# The landing page.
cp -R src/AlgoSharp.Web/wwwroot/about "$OUT/about"
echo "Built $(find "$OUT" -type f | wc -l) files into $OUT"
