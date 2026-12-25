# 評価の再実行

[評価結果](README.md)を再測定するための手順。MODのビルドだけなら[開発手順](../development.md)を使う。

Ubuntu-22.04（WSL）のBashでリポジトリ直下から実行する。ゲーム v0.115.0、Linux版.NET SDK 9.0.321（`sdk/`）、SpireNet 192d5c6（`external/spirenet/`）、[Universal e323226](https://github.com/plebrother/SpireNet-Universal/tree/e32322687cc969b0a8e936cfa22da56ff1fc947a)（`external/universal/`）を使う。

既存の作業先には後続フェーズの変更や集計済みの結果が残る。毎回新しい作業先を用意し、以下は同じシェルで順に実行する。短い区間での学習・再開は動作確認用。生成した重みは配布用に使わない。

## Phase 1　環境構築と学習の再開

ゲームのパスは環境に合わせて変更する。移行した公開モデルは `universal115.pt`、学習の初期値は `init.pt` に分ける。

```bash
set -e
export SPIRE_WORK=$(mktemp -d "$HOME/spireteam-repro.XXXXXX")
uv venv --python 3.12.15 "$SPIRE_WORK/venv"
uv pip install --python "$SPIRE_WORK/venv/bin/python" -r scripts/requirements-wsl.txt
bash scripts/phase1.sh build "/mnt/d/AppFolder/steam/steamapps/common/Slay the Spire 2"
bash scripts/phase1.sh eval
bash scripts/phase1.sh prepare
bash scripts/phase1.sh train
bash scripts/phase1.sh resume
```

## Phase 2　通常モード

難易度と編成を変えて132戦を集計する。評価専用の4シードは以後の学習から除外する。

```bash
set -e
root=$PWD
work=${SPIRE_WORK:-$HOME/spireteam}
bash scripts/phase2.sh
(
  cd "$work/py"
  export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$work/runtime" OMP_NUM_THREADS=1
  export PATH="$DOTNET_ROOT:$work/venv/bin:$PATH"
  PYTHONPATH=. python -B "$root/scripts/check_ascension.py" > ../phase2/check.json
  python "$root/scripts/phase2_report.py" ../phase2 ../phase2/report
)
```

## Phase 3　ブリッツ

通常とブリッツを同じ難易度で混ぜ、各更新に両方のサンプルが入ることを確認する。

```bash
set -e
root=$PWD
work=${SPIRE_WORK:-$HOME/spireteam}
bash scripts/phase3.sh build
bash scripts/phase3.sh eval
(
  cd "$work/py"
  export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$work/runtime" OMP_NUM_THREADS=1
  export PATH="$DOTNET_ROOT:$work/venv/bin:$PATH"
  PYTHONPATH=. python -B "$root/scripts/check_blitz.py" > ../phase3/check.json
)
bash scripts/mix-blitz.sh
"$work/venv/bin/python" scripts/phase3_report.py "$work" "$work/phase3/report"
```

## Phase 4　カスタム

追加の入力をゼロ初期化し、元モデルとの出力の一致を確認してから学習する。比較用の32設定と学習後の評価用10設定を分ける。

```bash
work=${SPIRE_WORK:-$HOME/spireteam}
bash scripts/phase4.sh build
bash scripts/phase4.sh prepare
bash scripts/phase4.sh paired
bash scripts/phase4.sh train
bash scripts/phase4.sh trained
"$work/venv/bin/python" scripts/phase4_report.py "$work" "$work/phase4/report"
```
