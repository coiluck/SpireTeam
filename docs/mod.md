# MODの改造

`spiremate/` は [SpireMate](https://github.com/SupaNeko/SpireMate) v0.6.0（d9cbf77）のクローンで、改造は `spiremate` のGit履歴に4つのコミットとして記録した。`spiremate/` 自体はこのフォルダーのGitでは追跡しない。モデルの重みと通信の仕様は変えていないため、ホストだけが改造版なら公式版0.6.0の友達と遊べる。

## 変更点

| 対象 | 公式版 | 改造版 | 主なファイル（`spiremate/src/`） |
|---|---|---|---|
| 対応モード | 通常 | ブリッツ、カスタム、Dreadを追加 | `Lobby.cs`、`LobbyUI.cs`、`VotePicker.cs` |
| ルートと共通の選択肢 | ホストに合わせる | 人間全員の投票を待ち、無作為に選んだ1人に合わせる | `MapRouting.cs`、`EventVoting.cs` |
| 宝箱 | 待たずに選ぶ | 人間のあとに残りから選ぶ。ブリッツの2回目にも対応 | `Rooms.cs` |
| ブリッツの店 | 専用の品を認識しない | HP・デッキ・所持品・Actに応じて選ぶ | `Shop.cs`、`BlitzShop.cs` |

ブリッツではMODが20種類の商品を区別し、購入ごとに残りの候補を再評価する。通常品だけを取る場合と、呪い付きの品を取る場合を比較し、追加選択や削除に使う回数も考慮する。購入後のカード選択は従来どおり。[新規16シードでの比較](training/blitz-shop.md)

追加したモードは `#if STS2_BETA` で囲み、v0.115.0用のDLLだけに入る。正式版v0.111.1用のDLLは公式のものをそのまま使う。

## ビルドと導入

PowerShellで `SpireTeam` フォルダーから実行する。ビルドとオフラインテスト113件が走る。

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
| カスタム | 2人（1人は公式版）＋AI 2人で、ルールを変えて2回 | 合格（友達役は公式版） |
| Dread | 2人（1人は公式版）＋AI 2人で1回 | 2回目で合格 |

カスタムの16種類のルールは、すべて一度は動かした。ドラフトは33階、シールドデッキは15階、インサニティは4階までで、完走は未確認。カスタム＋ブリッツは5階まで合格した。

### 未確認

- 別のPCとのSteam経由の接続
- カスタム＋Dread
- ソースから作り直した正式版v0.111.1用のDLL

### 1回だけ起きた問題

どちらも原因は特定できておらず、再実行では起きなかった。

- Dreadの再開時に、Godotの `Handle is not initialized` という例外が出た。進行は続いた。
- 友達役のゲームが、開始時の素材の読み込みで止まった。
