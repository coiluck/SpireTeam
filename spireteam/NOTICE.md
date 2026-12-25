# SpireTeam

SpireTeam is a modified version of [SpireMate](https://github.com/SupaNeko/SpireMate)
v0.6.0 by SupaNeko and contributors, maintained by coiluck. The original notice follows.

# SpireMate · 尖塔搭子

SpireMate is an unofficial, independent co-op mod by SupaNeko and contributors.
Slay the Spire 2 and its game assets belong to Mega Crit. Players need their
own installation. Neither game binaries nor reference assemblies are included.

## Upstream acknowledgements

Thank you to **YuuLuo** for the work that made these AI teammates possible.

- [SpireAdvisor](https://github.com/YuuLuo/spire-advisor) © 2026 YuuLuo, MIT.
  The observation encoder, vocabulary, publicizer, supporting inference code
  and selected helpers are adapted from revision
  [836b795](https://github.com/YuuLuo/spire-advisor/tree/836b795ff775b351912c9b9ce98aeb3a9e04a3fa).
  The preview guard and v0.115.0 observation bindings also incorporate changes from
  [e4e55d5](https://github.com/YuuLuo/spire-advisor/tree/e4e55d5c72b6e3ef425ffd2249d6d971ad799e6a).
  See [vendor/LICENSE-SpireAdvisor.txt](vendor/LICENSE-SpireAdvisor.txt).
- [SpireNet](https://github.com/YuuLuo/spirenet) © 2026 YuuLuo, MIT.
  Model definitions and preprocessing derive from
  [192d5c6](https://github.com/YuuLuo/spirenet/tree/192d5c650e8156481db515c67fc5fa182e6c7a13).
  The six trained policies of the
  [v2.1 release](https://github.com/YuuLuo/spirenet/releases/tag/v2.1) are not
  shipped with SpireTeam. The team policy below is derived from them.
  Source weight digests are recorded in [engine/models.sha256](engine/models.sha256).
  See [vendor/LICENSE-SpireNet.txt](vendor/LICENSE-SpireNet.txt).
- [SpireNet-Universal](https://github.com/plebrother/spirenet-universal/tree/e32322687cc969b0a8e936cfa22da56ff1fc947a)
  © 2026 plebrother and YuuLuo, MIT. The team policy uses plebrother's
  six-character checkpoint `UNIVERSAL-distill-u3734-291M-ema.pt`, fine-tuned
  and distilled from YuuLuo's SpireNet v2.1 weights.
  See [vendor/LICENSE-SpireNet-Universal.txt](vendor/LICENSE-SpireNet-Universal.txt).

SpireMate adapts this work for multiplayer seats and implements a managed CPU
inference port. The build converts the policies to compiled C# methods and
float32 data tables. SpireMate did not train these models. The game package
includes the transformed weights and the full license texts in NOTICE.txt.
Python, PyTorch and NumPy are developer tools only. None ship with the mod.

本项目由 SupaNeko 与贡献者独立开发。感谢 YuuLuo 开源 SpireAdvisor 与
SpireNet 以及六个职业的预训练模型，感谢 plebrother 训练并开源 SpireNet-Universal
多人模型。上游作者和游戏开发商均未参与本模组的发布。
