#!/bin/bash
# Fetch what this integration builds against and bundles, from the Astra foundation's GitHub release,
# each file checked against the SHA-256 pinned below:
#   nuget-local/   the Astra SDK package (Astra.Unity.Sdk is not on nuget.org; nuget.config names this)
#   foundation/    the foundation's "Astra for any Unity game" zip, unpacked
# Run it once before the first local build, and again after a bump. The release workflow pins the
# same files by the same digests.
#
# A newer foundation: set <AstraVersion> in AstraLethal.csproj, add its line to the table below (the
# digests are on the release's page, or sha256sum the downloaded files), run this, then
# `dotnet restore --force-evaluate` (it rewrites packages.lock.json: commit it), and bump
# ASTRA_SDK_* / FOUNDATION_ASSET_* in .github/workflows/release.yml to the same files.
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION=$(sed -n 's:.*<AstraVersion>\(.*\)</AstraVersion>.*:\1:p' AstraLethal.csproj | head -1)
RUNNER=astra-gi.zip
case "$VERSION" in
  0.10.0) SDK_SHA256=c4f157823f04fa7dc17a2ab1c6f0849c808fa94973cf35f203a6fde11350c0f6; RUNNER_SHA256=c7ea81f88663cdce701f42220e045e773e6e8c8b9c30ab3563b05ecd19bd39f1 ;;
  0.11.0) SDK_SHA256=6be3e2f75aa600ed1067f106fdf2ef130deb2c23d7de432274835b2333623100; RUNNER_SHA256=0c2a6c85dab28cfb4425e6a31d5d01436ee0993b3910b360d4f56058799b004c ;;
  0.11.2) SDK_SHA256=140ad7e1e8f22374bffdca2c229e5332ea7b39ffbab95f3aa97b0f5fc6a3e271; RUNNER_SHA256=cf1fc18330e38236e3a225fdca0911a6bb8e098f5ea7717d7d6dd0c2815ead2f ;;
  0.11.3) SDK_SHA256=d1bc4694a9ed84a2957adf0faea4cae3bb065750c69b38d8956660f2d4f1fc98; RUNNER_SHA256=198bda24256b350a9a34daf8c24b6e5c67d4a302807e0e89ddd0a265b4b8006e ;;
  0.11.6) SDK_SHA256=735237ba227d557dcb829819d081b90d0490c9a6bd951e3faaf887c0b92f10c5; RUNNER_SHA256=700ed0db45e99420b208c33e046979e1f79b8d49fd926fd184c13f7e47b33fbe ;;
  0.11.7) SDK_SHA256=742b739a370417bfa4616deb2546fa9678be4553de418d2fe860a94e13c87c82; RUNNER_SHA256=4462f56153e307c03895bb74475506aee35f13d0b7e118c493b3ae1c781df046 ;;
  *) echo "fetch.sh: no digests for Astra '$VERSION' (AstraVersion in AstraLethal.csproj): add its line to this script's table" >&2; exit 1 ;;
esac
BASE=https://github.com/mihailinl/astra-bepinex/releases/download/v$VERSION

# fetch <url> <sha256> <file>: download unless the file is already there with that digest.
fetch() {
  if [ -f "$3" ] && echo "$2  $3" | sha256sum -c --quiet >/dev/null 2>&1; then return; fi
  curl -fsSL -o "$3.part" "$1"
  if ! echo "$2  $3.part" | sha256sum -c --quiet >/dev/null 2>&1; then
    rm -f "$3.part"
    echo "fetch.sh: $1 is not the file this repository pins (sha256 $2)" >&2
    exit 1
  fi
  mv "$3.part" "$3"
}

mkdir -p nuget-local foundation
fetch "$BASE/Astra.Unity.Sdk.$VERSION.nupkg" "$SDK_SHA256" "nuget-local/Astra.Unity.Sdk.$VERSION.nupkg"
fetch "$BASE/$RUNNER" "$RUNNER_SHA256" "foundation/$RUNNER"
rm -rf foundation/unpacked
mkdir foundation/unpacked
unzip -q "foundation/$RUNNER" -d foundation/unpacked
echo "fetched Astra $VERSION: the SDK into nuget-local/, the foundation's $RUNNER into foundation/"
