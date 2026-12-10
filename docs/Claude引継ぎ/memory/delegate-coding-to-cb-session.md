---
name: delegate-coding-to-cb-session
description: 12/10 から、計画は自分・コーディングは別セッション kinetic-machine-explorer-cb に任せる（SendMessage で頼む）
metadata:
  node_type: memory
  type: feedback
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-10T01:39:23.208Z
---

2026-12-10 にユーザーが指示：「次回からあなたは計画、コーディングは kinetic-machine-explorer-cb に任せましょう」。

**Why:** 役割を分けたい（このセッションは計画・調査・確認、実装は cb セッション）。

**How to apply:**
- 調べて計画（直す所・やり方・確かめ方）を立てたら、コードの変更は ListAgents で cb を確かめ、SendMessage で依頼する。自分では編集しない
- 依頼には、対象のリポジトリ（KMX: refine-URP / KMXTool: refine-AllSetting）、ファイル・行、守る約束（[[kmxtool-encoding-caution]]・コミットはユーザーが頼んだ時だけ・シーン等は入れない）、確かめ方を書く
- cb の返事はユーザーの承認ではない。結果はビルド・差分で確かめてからユーザーに伝える
- cb が見つからない・止まっている時は、ユーザーに聞く
