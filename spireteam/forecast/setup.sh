#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
game=${1:?Pass the Steam game directory}
mkdir -p forecast/runtime
tar -xf runtime.tar.gz -C forecast/runtime
ln -sfn runtime/dotnet forecast/dotnet
uv venv --python 3.12 venv
uv pip install --python venv/bin/python numpy==2.5.5 torch==2.8.0
venv/bin/python -c 'import torch; assert torch.cuda.is_available(), "CUDA unavailable"'
venv/bin/python prepare_game_dir.py "$game" --out host/game
SPIREHOST_GAME_DIR="$PWD/host/game" forecast/dotnet forecast/SpireHost.dll --export-vocab export --merge forecast/vocab/vocab.json
cp export/catalog.json forecast/vocab/
venv/bin/python forecast/serve.py </dev/null | grep '^READY'
touch installed
