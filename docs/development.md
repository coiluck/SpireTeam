# 開発・テスト・配布

SpireTeam は [SpireMate v0.6.0](https://github.com/SupaNeko/SpireMate/tree/v0.6.0) をもとにした独立したMOD。モデルは SpireNet-Universal のみを使う。`spireteam/` 内のREADMEと説明書は上流版の資料。現行の仕様は[遊び方](play.md)を参照する。

## 判断と同期

- `Team.Update` はホストだけで動く。各席の通信と必須選択を先に処理し、最後に全員共通の `JointCombat.Step` を1回呼ぶ。戦闘の推論とSmartの5秒間は全員で共有し、メニューの判断履歴は席ごとに分ける。
- `CombatPause` はホストの現在のターンだけ有効。手動停止中はターン終了の取り消しを含む自発的な行動を保留する。停止前の推論結果は使わない。ゲストには `Journal` の待機通知で伝え、セーブには残さない。
- `Policy` は1回の推論を2.5秒待ち、同じ判断を最大3回再試行する。応答がない場合はその判断だけ既存のルールを使う。遅れた処理には専用の履歴を残し、未完了の処理が同じPolicyに4件ある間は新たな推論を開始しない。
- モデルの読み込みは別に15秒待つ。読み込みが続いている場合は次の判断でも完了を確認する。ファイル欠損などで読み込み自体が失敗した場合や、タイムアウト以外の推論エラーが3回続いた場合は、従来どおりそのPolicyを無効にする。
- 取得ルールはモデルが全候補を評価した後に適用し、補正後の選択を次の判断に渡す。開始したランにはルールの内容を保存し、ロビー側の変更が進行中のランに波及しないようにする。
- 攻撃予測はホストが別環境で盤面を復元して計算し、ゲストに通知する。ゲームの乱数やAIの進行に干渉しないよう、古くなった結果は破棄する。イベント由来の戦闘など、復元できない盤面では表示しない。

## ビルド

Windows x64 のゲーム v0.115.0 と Ubuntu-22.04（WSL）を使う。以下はリポジトリ直下のPowerShellで実行する。開発用PCには `sdk/` にLinux版.NET 9、WSLの `~/spireteam` にPython環境とモデル、`spireteam/.work/` に上流の重みと隔離テスト環境がある。これらはGitの管理外。

```powershell
# MOD、テスト用MOD、投票・設定のテスト
wsl -d Ubuntu-22.04 -- bash scripts/phase5.sh
# 戦闘・待機・タイムアウトのテスト
wsl -d Ubuntu-22.04 -- ./sdk/dotnet run --project spireteam/tests/Combat -c Release -p:Beta=true
# 予測用ホストを変更した場合
wsl -d Ubuntu-22.04 -e python3 spireteam/forecast/build.py
```

`vendor/Encoder/` に旧ゲーム版の分岐が残るため、ビルド時は `STS2_BETA` を有効にする。

## 配布と導入

1. 配布ごとに `spireteam/SpireTeam.csproj` と `spireteam/SpireTeam.json` の版を揃えて更新し、上記のビルドを行う。ゲームは参加時にMODのIDと版を照合する。
2. Ubuntu-22.04のリポジトリ直下で以下を実行する。既存の評価環境（PyTorch 2.8、v0.115.0用のホストと重み）を使用する。ゲーム由来のDLL、英語テキストとカタログは利用者の環境で準備する。

```bash
uv pip install --target /tmp/spireteam-export-deps --python ~/spireteam/venv/bin/python onnx==1.24.0 onnxruntime==1.24.4
PYTHONPATH=/tmp/spireteam-export-deps ~/spireteam/venv/bin/python spireteam/forecast/export_onnx.py
python3 spireteam/forecast/bundle.py
```

続いてPowerShellで配布物を生成し、チェックサムを確認する。

```powershell
python spireteam/tools/Package.py
python spireteam/tests/smoke.py
```

3. `spireteam/dist/SpireTeam-<版>-win64.zip` を全員に配布する。ホストも同じZIPから[導入手順](play.md#導入手順)に従って更新する。希望者には同じビルドの `SpireTeam-GPU.tar.gz` も渡す。WSL版は追加パッケージを優先し、未導入なら従来の `~/spireteam` を探す。

## 隔離テスト

`spireteam/` で以下を実行する。Steamと実際のセーブを使わず、配布用の内容でホストとゲストを起動する。ゲームの場所は環境に合わせて指定する。

```powershell
.\tests\Run-Lab.ps1 -GameDir 'D:\AppFolder\steam\steamapps\common\Slay the Spire 2' -FromPackage -Scenario recovery -Mode host -WithClient -Mates 2 -Floors 3 -Seconds 210
```

一時停止と再開、ゲストへの通知、4回連続の推論遅延後に予備の判断を1回だけ使って復帰すること、両端の状態と履歴の一致を確認する。ログは `.work/logs/` に残る。モデル欠損を再現する `-ExpectFallback` はこのテストと併用しない。

別PC間のSteam接続とカスタム＋Dreadは未検証。
