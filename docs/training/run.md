# 再実行の手順

WindowsのPowerShellでリポジトリ直下から `wsl -d Ubuntu-22.04` を起動する。以下はそのBash内で実行する。ゲームのSteam設定やセーブには触れない。

WSLの `~/spireteam/host` にはPhase 4までの差分が入っている。Phase 2や3を当時と同じ条件で測るには、[別の作業先](#別の作業先に再構築)を使う。

## Phase 1

再開試験の保留上限は256ステップ。未完の区間では勝敗などの補助損失がマスクされるため、本学習には流用しない。

```bash
root=$PWD
bash scripts/phase1.sh eval
```

評価は移行直後の固定モデルを使う。既存評価と同じ出力先を利用するので、結果を比較するときは作業ディレクトリを分ける。初回学習と再開の確認は実施済みの作業先で繰り返さない。スクリプトは小規模試験専用。

- Windowsの `external/spirenet/` にSpireNet 192d5c6のソース（このリポジトリに含む）、`external/universal/` に [Universal e323226](https://github.com/plebrother/SpireNet-Universal/tree/e32322687cc969b0a8e936cfa22da56ff1fc947a) のクローン（含まないので別に取得する）、`sdk/` にLinux版.NET SDK 9.0.321。パスはプロセス内で設定する。
- WSLの `~/spireteam` にSpireNetの展開先、Python環境、学習用ゲームファイル、出力。実行ファイルやモデルをGitに含めない。
- `universal115.pt` が移行済み重み、`init.pt` が学習開始用、`runs/phase1/ckpt/latest.pt` が学習の再開用。元モデルには書き戻さない。

## 別の作業先に再構築

このPCの既存のSDKとクローンを使用する。空のWSLディレクトリを指定する。ゲームはv0.115.0専用で、別版はビルド前に対応状況を見直す。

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

`prepare` は公開EMAから学習用チェックポイントを作り、Adamの状態と更新番号を初期化する。元の研究環境の教師ファイルは同梱されていないため、今回のPPO試験では教師損失を無効にする。上流の生成スクリプトは元の重みの設定に残った教師パスを引き継ぐので、ローカルコピーで除外する。評価の詳細ログは単独席でアサートするため `--gamelog-games 0` で無効にし、試合ごとの集計は残す。

## Phase 2 の再実行

Phase 1のbuild済みディレクトリを使う。WSLのBashで、SpireTeam直下から以下を実行する。出力は今回の記録と分ける。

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

評価スクリプトは2パネルをWSLの `eval/panels/` に登録し、今後の学習から4シードを除外する。各パネルについて `phase2/0` または `phase2/1` にsummary.jsonがあれば既存の結果を使う。新規計測には別のビルド済み作業先を指定する。集計は全132条件の過不足、異常終了、モデルの版、判断回数、入力検査の結果を確認する。完了前の出力は採用しない。

上流の関連テストはWSLの作業先のpy/から以下で実行する。

```bash
../venv/bin/python -B -m pytest -q tests/test_lineup_ascensions.py tests/test_actor.py::test_seed_codec tests/test_metrics_eval.py::test_panel_generation_is_frozen
```

## Phase 3 の再実行

WSLのBashで、Phase 1のbuildとprepareまで済ませた別作業先を使用する。元のゲームはv0.115.0。評価に使う重みは `universal115.pt`、混合試験の初期値は `init.pt`。Phase 2の学習除外パネルがある場合は維持する。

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

buildはWSL側のホストと学習コードに差分を適用する。evalは2方式を各16環境で同時に起動する。上流のhabit_evalは評価終了時に標準エラーログを削除するため、診断用コピーでこの削除だけを省いて集計する。既存の `phase3/final` と `runs/phase3-mix` は上書きしない。各ログは `phase3/final/{model,priority}.log` と `phase3/mix.log` に残る。

混合試験は1 actor、4環境の専用設定。偶数環境が通常、奇数環境がブリッツで、難易度は両方A5。各モードのサンプル数は進行速度で変動する。集計は各更新に両モードが含まれることを検査する。短い区間で更新する検証専用のため、長期学習の設定や実戦用の重みには使わない。

## Phase 4

Phase 3 の build と Phase 1 の prepare を済ませた環境を使う。WSLのBashでプロジェクト直下から実行する。再測定には別の作業先を使う。既存の paired、trained、runs/phase4-mix がある場合は該当ステップを停止する。

```bash
work=${SPIRE_WORK:-$HOME/spireteam}
bash scripts/phase4.sh build
bash scripts/phase4.sh prepare
bash scripts/phase4.sh paired
bash scripts/phase4.sh train
bash scripts/phase4.sh trained
"$work/venv/bin/python" scripts/phase4_report.py "$work" "$work/phase4/report"
```

build で差分を適用し、初期状態・排他制約・席数を検査する。prepare は比較用 universal115.pt を読み、追加重みをゼロにしたモデルを作成し、CPUで出力を比較する。paired は元モデルで32設定、trained は試験学習後のオンライン重みで留保10設定を評価する。各2シード。ログは作業先の phase4/ 以下。train の実行順や環境ごとのサンプル数、GPUの演算結果は変動する。集計は全12環境からの学習、評価条件の重複・欠落、シード分離、保存重みの有限性と更新列を検査する。
