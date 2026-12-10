---
name: kmx-load-speed
description: スプラッシュ中のパラメータロードが遅い件（1fps で yield 1回≒1秒）と、カメラの描画を止めて 60fps にした対策（2026-10-08、効果は未計測）
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-08T05:23:18.892Z
---

ロード（ParameterLoader.LoadParameter）は、以前はロード中に targetFrameRate=1（WebGlSetting.loadFrameRate）にしていた。重いシーンの描画が CPU を取り合うのを防ぐためで、当時の実測で速くなったとコメントにある。
ただ、コルーチンの yield や非同期の完了待ち（設定タスク・Addressables の4段階）のたびに約1秒待つ。2026-10-07 の Player.log では Load Start→Load Units が 11.3秒、Organize→Finished が 4.7秒。エディタでは 12.5／6.2／11.4秒だった。

2026-10-08 に変えた（未コミット・効果は未計測）：
- ロード中は全カメラの cullingMask を UI だけにする（BeginLoadCulling）。ローディング画面は ScreenSpaceOverlay なので影響しない。
- targetFrameRate は 60 のままにする。完了時（と設定が無くて中断した時）に EndLoadCulling でカメラを戻す。
- Unit 整理の区間だけ 30fps にしていた処理と、loadFrameRate の使用はやめた（設定項目は残した）。
- 区切りのログ（Parameter Loaded／Load Prefab Model／Set Database／Units Organized）を、isDebug でなくても出すようにした。

**How to apply:** 遅いと言われたら、Player.log の「NNN(差分)msec : *****」の区切りで、どこが長いかを見る。待ちが主ならフレームレート、処理が主なら中身（コライダー 3万個の Pick レイヤ設定など）を疑う。関連: [[kmx-performance-profiling]]
