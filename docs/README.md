# SpireTeam

Slay the Spire 2（public-beta v0.115.0）を、友達とAIの仲間を入れて遊ぶためのプロジェクト。AIは [SpireMate](https://github.com/SupaNeko/SpireMate) v0.6.0の改造版がゲーム内で動かす。

## 現状（2026-12-21）

| モード | AIの追加 | 確認状況 |
|---|---|---|
| 通常 | できる | 人間1人＋AI 3人の実プレイでA0とA10をクリア |
| ブリッツ | できる | 自動テストで完走 |
| カスタム | できる | 自動テストで完走。一部のルールは途中まで |
| Dread | できる | 自動テストで完走 |
| デイリー | できない | スコアがランキングに載るため対象外 |

別のPCにいる友達とのSteam経由のプレイは未確認。詳細は[確認できた範囲](mod.md#確認できた範囲)を参照。

## 文書

| 知りたいこと | 文書 |
|---|---|
| 遊び方、友達の準備、セーブ、困ったとき | [play.md](play.md) |
| 目標、決めたこと、次にやること | [plan.md](plan.md) |
| AIに取らせない品を設定する機能の実装計画 | [pick-rules.md](pick-rules.md) |
| 敵を強化する取得物と味方を巻き込む効果 | [shared-costs.md](shared-costs.md) |
| MODの変更点、ビルド、テスト | [mod.md](mod.md) |
| モデルの評価と学習の記録 | [training/](training/README.md) |

現状はこのページ、判断の理由は `plan.md` だけに書く。`training/` は測定時点の記録なので、後から分かったことは追記として残す。
