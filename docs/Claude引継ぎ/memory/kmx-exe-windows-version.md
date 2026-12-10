---
name: kmx-exe-windows-version
description: KMX.exe は Windows 10 21H1（19043）以降が必要。古い PC では「SetThreadDescription が UnityPlayer.dll から見つかりません」で起動しない
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-02T10:02:46.922Z
---

2026-12-02、KMX の実行フォルダ（R8120_リニューアルKTB初号機）を別の PC に移したら「エントリ ポイント SetThreadDescription が UnityPlayer.dll から見つかりません」で起動しなかった。田中さんが確かめて、その PC の Windows が古かった（版の番号は未確認）。

- SetThreadDescription は Windows 10 1607 から。KMX は Unity 6000.3 で、Unity 6 の実行ファイルは Windows 10 21H1（ビルド 19043）以降が必要。
- 直し方は、OS を上げるか、別の PC で動かす。古い Unity で作り直すのは現実的でない（URP・Unity 6 の機能）。

**Why:** 装置に付いた古い PC へ KMX を持っていく時に、同じエラーで迷わないため。
**How to apply:** 「別の PC で起動しない」と言われたら、まず winver で版を見てもらう。関連 [[kmx-build-load-hang]]
