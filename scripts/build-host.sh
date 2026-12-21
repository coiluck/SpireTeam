#!/usr/bin/env bash
set -euo pipefail
# Run in a dedicated Linux copy of SpireNet 192d5c6.
game=${1:?Pass Steam game directory}
sed -i \
  -e 's/ddceb87905b6096deb7be975922e24a53992453675df26df545b1c46b1826c5d/395dc11003ea6abed934d9ce13cec62c151715b30399a0d7805978a4e3bdbbf0/g' \
  -e 's/930ad636b677c4088f68aa3490191884b474cc43877fa27d872951e9524fd6eb/8032728c0cbe221caa4208aabb7773d76cced0a9ad1981beb87661beae56cf3f/g' \
  -e 's/v0\.114\.0/v0.115.0/g' -e 's/a7b9a9c0/5b7e59a8/g' \
  host/tools/prepare_game_dir.py host/make-publicized.sh host/SpireHost.Core/Boot/{GameAssemblies,Bootstraps}.cs
patch -p1 < "$(dirname "$0")/host-115.patch"
python host/tools/prepare_game_dir.py "$game"
bash host/make-publicized.sh
build() {
  dotnet build host/SpireHost/SpireHost.csproj -c Release -nodeReuse:false -p:UseSharedCompilation=false
}
build
host/out/bin/SpireHost/release/SpireHost --export-vocab host/out/vocab-export --merge host/vocab/vocab.json
cp host/out/vocab-export/{catalog,vocab}.json host/vocab/
build
