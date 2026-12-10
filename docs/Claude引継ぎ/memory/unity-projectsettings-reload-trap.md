---
name: unity-projectsettings-reload-trap
description: Unityは起動中 ProjectSettings/*.asset の外部変更を読み直さない。編集もプルも反映されず、逆に上書きされる
metadata: 
  node_type: memory
  type: reference
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-09-06T23:55:38.643Z
---

**Unityは起動中、`ProjectSettings/*.asset` を外部で書き換えても読み直さない。**
メモリ上の値を持ち続け、次の保存でファイルを古い値で上書きする。
`Assets/` 配下の `.asset` は通常のアセットなのでリフレッシュで反映される。**`ProjectSettings/` だけが例外。**

このセッションだけで3回踏んだ:
- `TagManager.asset` に Pick レイヤーを追加 → 3回連続で「未定義」のまま
- `TimeManager.asset` の Maximum Allowed Timestep 変更 → 反映されず
- 別PCで `git pull` 後に `GraphicsSettings.asset` の `m_BrgStripping: 2`（Keep All）が
  Inspector に反映されない → **Unity再起動で解決**

**How to apply:**
- ツールからの編集は「Unityを閉じてから」か、**Inspectorで設定してもらう**
- 編集前に Unity が起動中か確認する（`tasklist | grep Unity.exe`）
- 別PCでの `git pull` は **Unityを閉じてから**。開いたままプルすると設定が戻ったように見え、
  さらに保存で古い値に上書きされる
- 症状が出たら `git checkout ProjectSettings/<file>` で戻してから Unity を起動し直す
- 数値の実体はファイルを直接読んで確認するのが確実（Inspector表示は当てにならない）

**Why:** 「ファイルは正しいのに反映されない」を毎回ゼロから疑い直すのは時間の無駄で、
実際に原因の切り分けに何度も時間を使った。

[[kmx-architecture-conventions]] [[kmx-pending-items]]
