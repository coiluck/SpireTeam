#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
work=${SPIRE_WORK:-$HOME/spireteam}
cd "$work"
mkdir -p -m 700 runtime
export XDG_RUNTIME_DIR="$work/runtime" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_ROOT="$root/sdk"
export PATH="$DOTNET_ROOT:$work/venv/bin:$PATH" OMP_NUM_THREADS=1

case "${1:-}" in
build)
  test ! -e host || { echo 'Use a fresh work directory for build.' >&2; exit 1; }
  (cd "$root/external/universal/weights"; tr -d '\r' < SHA256SUMS | sha256sum -c -)
  git -C "$root/external/spirenet" archive 192d5c6 | tar -x
  bash "$root/scripts/build-host.sh" "${2:?Pass Steam game directory}"
  host/out/bin/SpireHost/release/SpireHost obs --selftest --cases public_inputs_v2 > obs.json
  cd py
python - "$root/external/spirenet/host/vocab/vocab.json" <<'PY'
from spire.vocab import Vocab
import sys,json,pathlib
p=pathlib.Path('configs/removal-ratings.json')
old,new=[json.load(open(f)) for f in (sys.argv[1],'../host/vocab/vocab.json')]
assert old['categories']['card']==new['categories']['card']
t=json.loads(p.read_text())
t.update(vocab_hash=Vocab.load('../host/vocab/vocab.json').hash,game_version=new['game_version'])
p.write_text(json.dumps(t,indent=1))
PY
  python -B scripts/migrate_vocab.py --in "$root"/external/universal/weights/*.pt --out ../universal115.pt --old-vocab "$root/external/spirenet/host/vocab/vocab.json" --new-vocab ../host/vocab/vocab.json --new-catalog ../host/vocab/catalog.json --removal-ratings configs/removal-ratings.json
  ;;
eval)
  cd py; python -B -m spire.habit_eval --checkpoint ../universal115.pt --panel "$root/scripts/panel.json" --host-config configs/hosts/linux.toml --habit baseline --commit-select on --removal-rule configs/removal-ratings.json --rules-mode free --envs 4 --gamelog-games 0 --out ../phase1-eval
  ;;
prepare)
  cd py
src="$root/external/universal/training/scripts"
sed '/cfg\["ppo"\] = copy.deepcopy(ppo_saved)/a\    cfg["ppo"].pop("kickstart", None)' "$src/make_config.py" > ../make_local.py
python ../make_local.py --ckpt ../universal115.pt --out ../tiny.json --run-name phase1 --hosts 4 --gpus 1 --no-compile --learner-graphs off --mix IRONCLAD+SILENT=1
python - <<'PY'
import json
p='../tiny.json'
c=json.load(open(p))
c.update(max_updates=1,duration_s=300)
c['ppo'].update(minibatch=512,micro_batch=32,micro_tokens=4096)
c['actor'].update(use_graphs=False,max_batch=4,min_group=1)
c['learner'].update(iteration_samples=512,ring_capacity_samples=8192,micro_tokens=4096,pipeline_prepare=False)
c['rollout'].update(segment_len=128,max_pending_steps=6000)
json.dump(c,open(p,'w'),indent=2)
PY
python "$src/convert_ckpt.py" --config ../tiny.json --ckpt ../universal115.pt --out ../init.pt
  ;;
train)
  test ! -e runs/phase1/ckpt/latest.pt || { echo 'Checkpoint exists. Use resume.' >&2; exit 1; }
  cd py; python -u -B -m spire.train --config ../tiny.json --resume --resume-from ../init.pt
  ;;
resume)
  cd py
  # Bound the resume test by releasing segments before the next game ends.
  sed 's/"max_pending_steps": 6000/"max_pending_steps": 256/' ../tiny.json > ../resume.json
  python -u -B -m spire.train --config ../resume.json --resume --max-updates 2
  ;;
*) echo 'Expected build, eval, prepare, train or resume' >&2; exit 2 ;;
esac
