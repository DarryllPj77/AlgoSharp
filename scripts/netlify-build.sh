#!/usr/bin/env bash
# Netlify build: the landing page plus the static Blazor WebAssembly app (Library, visualizers, Solve It) in one folder.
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
dotnet publish src/AlgoSharp.Client -c Release -o "$PUB/client"
# The in-browser runner (the same one the server-hosted app uses in Sandbox:Mode=Browser), served at /wasm-runner/.
dotnet publish src/AlgoSharp.Wasm -c Release -o "$PUB/runner"

mkdir -p "$OUT/js" "$OUT/refs"
cp -R "$PUB/client/wwwroot/." "$OUT/"
cp -R "$PUB/runner/wwwroot/wasm-runner" "$OUT/wasm-runner"
# Static files the shared components use, from the server-hosted app (one source for both).
cp src/AlgoSharp.Web/wwwroot/app.css "$OUT/"
for f in app nav sound editor store wasm-exec forms; do cp "src/AlgoSharp.Web/wwwroot/js/$f.js" "$OUT/js/"; done
# Accounts: Neon's auth SDK, bundled into one browser module (the app has no JS bundler of its own).
OUT_ABS="$(cd "$OUT" && pwd)"
(cd src/AlgoSharp.Client/auth-js && npm ci --no-audit --no-fund && npx esbuild neon-auth.mjs --bundle --format=esm \
  --minify --target=es2022 --outfile="$OUT_ABS/js/neon-auth.js")

# Solve It compiles in the browser, which has no runtime files to compile against: ship the reference assemblies
# (the same set CodeCompiler.LoadReferences reads on a server) plus the tracing hooks, listed in refs/manifest.json.
DOTNET_DIR="$(dirname "$(readlink -f "$(command -v dotnet)")")"
REFPACK="$(ls -d "$DOTNET_DIR"/packs/Microsoft.NETCore.App.Ref/10.* | sort -V | tail -n 1)/ref/net10.0"
names=()
for n in System.Runtime System.Collections System.Linq System.Console System.Runtime.Extensions \
         System.Text.RegularExpressions System.Memory netstandard System.Collections.NonGeneric System.Numerics \
         System.Runtime.Numerics; do
  cp "$REFPACK/$n.dll" "$OUT/refs/$n.dll.bin"
  names+=("\"$n.dll.bin\"")
done
cp src/AlgoSharp.Tracing/bin/Release/net10.0/AlgoSharp.Tracing.dll "$OUT/refs/AlgoSharp.Tracing.dll.bin"
names+=("\"AlgoSharp.Tracing.dll.bin\"")
(IFS=,; echo "[${names[*]}]") > "$OUT/refs/manifest.json"

# The landing page.
cp -R src/AlgoSharp.Web/wwwroot/about "$OUT/about"
echo "Built $(find "$OUT" -type f | wc -l) files into $OUT"
