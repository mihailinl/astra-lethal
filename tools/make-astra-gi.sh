#!/bin/bash
# Lay out astra-gi.zip LOCALLY exactly as GAME-INTEGRATION-MANIFEST.md §3/§5 describe, from a local
# foundation build and a local BepInEx distribution — no CI needed to test the layout.
#
# Usage: tools/make-astra-gi.sh
#   FOUNDATION_DIR=<dir>   the foundation's Mono install folder, i.e. the content of
#                          BepInEx/plugins/Astra/ (default: ../astra-bepinex/artifacts/foundation-mono
#                          — build it there first with `tools/pack.sh`, from this repo's sibling checkout)
#   BEPINEX_DIST=<dir>     an unpacked BepInEx_win_x64_5.4.23.5.zip (default: ./bepinex-dist)
#   CONFIG=<Debug|Release> this repo's own build configuration to ship (default: Release)
#
# .github/workflows/release.yml does the same layout in CI, from a BepInEx zip it downloads and
# verifies by digest and the foundation's release asset (astra-gi.zip), digest-pinned the same way.
set -euo pipefail
cd "$(dirname "$0")/.."

ASSEMBLY_NAME=AstraLethal
PLUGIN_FOLDER=AstraLethal
TFM=netstandard2.1
CONFIG=${CONFIG:-Release}

FOUNDATION_DIR=${FOUNDATION_DIR:-../astra-bepinex/artifacts/foundation-mono}
BEPINEX_DIST=${BEPINEX_DIST:-./bepinex-dist}

for need in astra/context.json astra/SKILL.md "$FOUNDATION_DIR/BepInEx/plugins/Astra/Astra.Unity.dll" "$BEPINEX_DIST/BepInEx/core/BepInEx.dll" "bin/$CONFIG/$TFM/$ASSEMBLY_NAME.dll"; do
  [ -f "$need" ] || { echo "make-astra-gi.sh: missing '$need' — build the foundation (tools/pack.sh in astra-bepinex), unpack BepInEx into BEPINEX_DIST, and 'dotnet build -c $CONFIG' this repo first" >&2; exit 1; }
done

OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT

mkdir -p "$OUT/BepInEx/core" "$OUT/BepInEx/plugins/$PLUGIN_FOLDER" "$OUT/licenses"

# BepInEx 5's core (preloader, Harmony, …) — never its config: BepInEx writes BepInEx.cfg itself
# on first run, with its own real defaults.
cp -r "$BEPINEX_DIST/BepInEx/core/." "$OUT/BepInEx/core/"

# The foundation — one copy; every integration's zip bundles it (manifest §5).
cp -r "$FOUNDATION_DIR/BepInEx/plugins/Astra" "$OUT/BepInEx/plugins/Astra"

# This integration's own build.
cp "bin/$CONFIG/$TFM/$ASSEMBLY_NAME.dll" "$OUT/BepInEx/plugins/$PLUGIN_FOLDER/"
cp "bin/$CONFIG/$TFM/astra-item.json" "$OUT/BepInEx/plugins/$PLUGIN_FOLDER/"

# Beside the exe: Doorstop's proxy (verified by the digest astra-gi.toml pins) and our own
# doorstop_config.ini (shipped with enabled = false — see that file's own comment).
cp "$BEPINEX_DIST/winhttp.dll" "$OUT/winhttp.dll"
cp doorstop_config.ini "$OUT/doorstop_config.ini"

# Licences for everything bundled (manifest §2): this integration's own, BepInEx's LGPL-2.1 (with
# a link to its source), and the foundation's MIT. Not named by any [[files]]/[[game_files]] row,
# so Astra's installer ignores them — they ship in the zip for compliance, and
# astra-gi.toml's [integration].license is what Astra shows on the consent sheet.
cp LICENSE "$OUT/licenses/astra-lethal-LICENSE.txt"
cp licenses/BepInEx-LICENSE.txt "$OUT/licenses/BepInEx-LICENSE.txt"
cp licenses/astra-foundation-LICENSE.txt "$OUT/licenses/astra-foundation-LICENSE.txt"

cp astra-gi.toml "$OUT/astra-gi.toml"
# The foundation this zip carries, named as its own manifest names it, so the two never differ. Astra
# may then put a newer release of it (the same major version) in its place, with no release here.
# A foundation built locally has no manifest beside it: that zip is a test, and claims nothing.
if [ -f "$FOUNDATION_DIR/astra-gi.toml" ]; then
  { printf '\n[integration.foundation]\n'; grep -E '^(id|version|engine) = ' "$FOUNDATION_DIR/astra-gi.toml"; } >> "$OUT/astra-gi.toml"
fi
# Astra Link's schemas and skill, which [integration.link] in astra-gi.toml names.
cp -r astra "$OUT/astra"
# Her game pack (animpack.toml only: it plays the engine's compiled-in game moves), which the
# ${astra_pack_inbox} row of astra-gi.toml hands to the companion.
mkdir -p "$OUT/packs"
PYA=$(command -v python3 >/dev/null && python3 -c 'pass' 2>/dev/null && echo python3 || echo py)
"$PYA" -I tools/make-animpack.py "$OUT/packs/astra.lethal-company-actions.astrapack"

rm -f astra-gi.zip
if command -v zip >/dev/null; then
  ( cd "$OUT" && zip -qr - . ) > astra-gi.zip
else
  # No zip (Git Bash on Windows): Python's zipfile, the same layout.
  "$PYA" - "$OUT" astra-gi.zip <<'PYEOF'
import os, sys, zipfile
root, out = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for d, _, files in sorted(os.walk(root)):
        for f in sorted(files):
            p = os.path.join(d, f)
            z.write(p, os.path.relpath(p, root).replace(os.sep, "/"))
PYEOF
fi
echo "wrote $(pwd)/astra-gi.zip:"
unzip -l astra-gi.zip
