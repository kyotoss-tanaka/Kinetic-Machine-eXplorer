---
name: kmx-startup-assembly-load
description: KMX.exe の起動が遅い主因は Player.log の「Loaded All Assemblies」（Mono の DLL 227 個・70MB）。ネットワークドライブで数倍。2026-11-09 調査
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-11-09T00:28:51.209Z
---

2026-11-09、「ダブルクリックから画面が出るまで遅い」の調査。Player.log の `Loaded All Assemblies, in N seconds` が起動待ちの大半。パラメータのロード（Load Start→Load Finished）は 3〜17 秒で、そのあと。

- 同じ S1820：D: ローカル 27.9 秒 → K:（\\na-k-002-1\GDOC）68.4 秒。R8790 を K: から起動すると 67〜324 秒。
- ローカルでも 8〜35 秒とばらつき、続けて 2 回目に起動すると 0.19 秒の例あり → 処理ではなく DLL の読み込みと検査（Defender。[[pc-heavy-defender-monitor]]）が主と見ている。
- Windows は Mono（scriptingBackend の Standalone 指定なし）、managedStrippingLevel は既定。KMX_Data\Managed に 227 個。Meta XR・Oculus・OpenXR のテスト用・VisualScripting・XCharts.Examples・MongoDB・OPC UA なども入っている。
- 対策の候補：ローカルにコピーして起動／IL2CPP（DLL が一つの GameAssembly.dll になる。リフレクションを使うライブラリの link.xml が要るかも）／不要パッケージを外す・ストリップを上げる／起動中を出す小さなランチャー。
- 決定（2026-11-09）：パッケージ削減はやめ、ランチャー（B：KMX.exe の横に別の KMXLauncher.exe）を採用。ソースは Tools/KMXLauncher、Windows ビルド時に BuildAndRun.CopyLauncher が自動コピー。Player.log の行で段階を出す。KMX 6fe11aa でプッシュ済み、実機未確認。

**How to apply:** 起動が遅いと言われたら、まず Player.log の Loaded All Assemblies とどのドライブから起動したか（Loading player data from）を見る。関連 [[kmx-load-speed]] [[kmx-build-load-hang]]
