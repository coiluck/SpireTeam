# MODの改造

`spiremate/` は [SpireMate](https://github.com/SupaNeko/SpireMate) v0.6.0（d9cbf77）に改造を加えたもの。モデルの重みは共通。既存の通知に予測表示用の種別を追加した。予測表示と悪臭ポーション換金後の購入同期には、ゲストも同じ改造版を使う。

## 公式0.7.0との比較

以下は機能を選ぶための比較で、0.7.0との接続は未検証。

| 機能 | 公式0.7.0 | SpireTeam |
|---|---|---|
| Universal・Smart | 対応 | 対応 |
| 宝箱の人間優先 | 設定で有効化 | 常に有効 |
| ルート投票・共通イベント | ホスト追従または独立 | 人間全員から無作為に1人を選んで追従、または独立 |
| 取得の好み | カード | 独自の[取得ルール](pick-rules.md)でカードとレリックを指定 |
| 推論タイムアウトからの復旧 | 強化済み | 0.6.0のまま |
| 日本語 | 対応 | 取得ルールなど一部のみ |
| ブリッツ・カスタム・Dread | 対応の記載なし | 対応 |

## 改造箇所

`spiremate/src/` のモード追加は `Lobby.cs`、`LobbyUI.cs`、`VotePicker.cs`、投票は `MapRouting.cs` と `EventVoting.cs`、宝箱は `Rooms.cs` にある。ブリッツの2回目の宝箱にも対応する。

`Shop.cs` と `BlitzShop.cs` では20種類の商品を区別し、購入ごとに残りの候補を再評価する。通常品だけを取る場合と、呪い付きの品を取る場合を比較し、追加選択や削除に使う回数も考慮する。購入後のカード選択は従来どおり。[新規16シードでの比較](training/blitz-shop.md)

`Unlocks.cs` は、新しいランに渡す解放状況の写しに全エポックを加える。モード選択画面では進行条件を外し、ロビーでは通常とカスタムのA10、ブリッツのA5を選べるようにする。デイリーはその日の指定レベルで始まる。プレイ時の挙動は[遊び方](play.md#準備)を参照。

AIは戦闘中に悪臭ポーションを使わず、必要に応じて捨てられる。店では残っている分をすべて商人に投げ、入金後に商品を選ぶ。ゲストにも同じ版が必要。[悪臭ポーションの扱い](shared-costs.md#悪臭ポーションの扱い)

追加したモードと全開放は `#if STS2_BETA` で囲み、v0.115.0用のDLLだけに入る。正式版v0.111.1用のDLLは公式のものをそのまま使う。

## ビルドと導入

PowerShellで `SpireTeam` フォルダーから実行する。ビルドとオフラインテストが走る。

```powershell
wsl -d Ubuntu-22.04 -- bash scripts/phase5.sh
```

ゲームを閉じてから、できた `spiremate/bin/Beta/net9.0/SpireMateBeta.dll` をゲームの `mods\SpireMate` に上書きする。`spiremate/dist/SpireMate` にも同じDLLを置き、導入用の一式として保つ。

## 実機テスト

`spiremate/.work/lab` に置いたゲームのコピーを、Steamと実際のセーブから切り離して動かす。Git Bashで `spiremate` フォルダーから実行する。結果は `.work/<名前>.txt`、ログは `.work/logs/` に残る。

```bash
# 2人＋AI 2人で、カスタムを最後まで進める。友達役は公式版0.6.0
bash .work/guest.sh c-flight -Model universal -Human IRONCLAD -Scenario journey \
  -GameMode custom -Modifiers AllStar,Specialized,Hoarder,Flight,DEFECT,Terminal \
  -Mode host -WithClient -Mates 2 -Bot NECROBINDER -Timing smart -Seconds 2400 -Seed CUSTI
```

- `lab.sh` は全員が改造版、`guest.sh` は友達役だけが公式版になる。引数は共通。
- `-GameMode` は `standard`、`blitz`、`dread`、`custom`。カスタムの土台は `-Base` で選ぶ。
- 途中から再開するには `-Mode load -ResumeProfile <保存した回のLab番号>` を指定する。
- `.work/` はGitの管理外。消すとテスト用のゲームのコピーと `guest.sh` も失われる。

## 確認できた範囲

完走テストの人間役は、途中で倒れないように強化してある。確かめたのは進行が止まらないことと記録の一致で、AIの強さではない。

| モード | 完走 | 保存と再開 |
|---|---|---|
| 通常 | 実プレイでA0とA10をクリア | 合格（友達役は公式版） |
| ブリッツ | 1人＋AI 3人、2人＋AI 2人。友達役が公式版でも合格 | 合格 |
| カスタム | 2人（1人は公式版）＋AI 2人（2種類のルール構成） | 合格（友達役は公式版） |
| Dread | 2人（1人は公式版）＋AI 2人 | 合格 |

カスタムの16種類のルールは、すべて一度は動かした。ドラフトは33階、シールドデッキは15階、インサニティは4階までで、完走は未確認。カスタム＋ブリッツは5階まで合格した。

### 未確認

- 別のPCとのSteam経由の接続
- カスタム＋Dread
- ソースから作り直した正式版v0.111.1用のDLL

### 1回だけ起きた問題

どちらも原因は特定できておらず、再実行では起きなかった。

- Dreadの再開時に、Godotの `Handle is not initialized` という例外が出た。進行は続いた。
- 友達役のゲームが、開始時の素材の読み込みで止まった。
