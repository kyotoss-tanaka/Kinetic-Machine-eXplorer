---
name: kmx-menu-behavior-survey
description: KMX のメニュー・パネルの挙動を一般的なデスクトップアプリと比べた調査（12/4）。Esc なし・前面に来ない・位置を覚えない・UI 上の右/中ドラッグがカメラに行く 等。直すかは田中さんの判断待ち
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-04T04:38:24.809Z
---

2026-12-04 田中さん「他のメニューの挙動も一般的なアプリケーションの挙動に合わせたいので調査も」。コードを読んだ調査の結果（未対応）：

- 共通の基盤 CanvasMenuBaseScript（設定・内部タイマー・直接通信・ActUnit・アセンブリ・断面・SysRec・タイムチャート・LinearInfo）：メニューバーのボタンで開閉し、開いている間はボタンが黄色。× と ▼（最小化）がある。タイトルバーでドラッグでき、画面内に収める。開くたびに KmxPanelLayout で重なりを避けるので、置いた位置から動くことがある。位置は起動中だけ残る（保存なし）。クリックしても前面に来ない。タイムチャートだけリサイズ可。
- 一般的なアプリとの差：
  1. Esc の処理がどこにも無い。
  2. クリックしても前面に来ない（ROS2 は sortingOrder 5000 で常に最前面、F9 は IMGUI で常に手前）。
  3. 位置・大きさを再起動後に覚えていない。
  4. × が無いのは UnitManualPanel と F9。
  5. UI の上での右・中ボタンのドラッグと Ctrl+クリックがカメラに伝わる（ホイールは止めている。F9 はホイールも伝わる）。
  6. F9 の入力欄では入力中もショートカットが効く。F9 キー自体も入力中に反応する。
  7. メニューバーのボタンにツールチップが無い。
  8. 閉じる・開くだけで状態が変わる（ActUnit は選択がリセット、SysRec はモード解除、ROS2 は開くとカメラが動く）。
  9. 見た目のばらつき：UnitManual は 14/12pt、ROS2 は文字サイズが混在、F9 は IMGUI。
  10. Tab で入力欄を移動できない。
- F5 の時：コード上は基盤のパネルの開閉・位置は残る（InfoMenu は起動時に 1 回だけ作る）。一方で田中さんは「他のメニューは F5 で消える」と言った（未確認の食い違い）。ROS2 のパネルは F5 で作り直されて閉じる。
- モータの負荷の表（MotorLoadMonitor）は F5 で閉じる・sortingOrder 4990（常に前面）。

- 12/4 田中さん「全て直しましょう」→ 実装（未コミット・ビルド 0 エラー・Unity 未確認）：
  - 新規 Canvas/KmxWindows.cs（登録・前面・位置の保存 PlayerPrefs kmx.window.{key}・IsTyping・IsPointerOverUI）、KmxWindowsDriver.cs（押した窓を前面・Esc で前面を閉じる・Tab で入力欄）、KmxTooltip.cs（メニューバーのボタンにパネル名）。窓は入れ子の Canvas（overrideSorting 2000〜2900）。
  - InputManager：UI の上で押したボタンは mouseDown を出さない（カメラ・選択に渡さない）。IsTyping は IMGUI も含む。
  - CanvasMenuBaseScript：登録（key=型名）・位置を覚える（OnEnable で戻す／OnDisable・ドラッグ終わりで保存）・タイトルのダブルクリックで最小化・Title。raycaster は自分の入れ子の物。
  - ROS 計画：F5 で作り直しても開いていれば開く（static lastVisible）・位置を覚える・文字 14→15・12/13→13・開いても視点を動かさず「ロボットへ移動」ボタン（田中さん決定）。メニューのボタン色はパネルの表示に毎フレーム合わせる。
  - UnitManualPanel：▼・×・幅 360・文字 16/15/13・位置を覚える。WorkAdjustPanel（F9）：IMGUI を UGUI に作り直し（入力中は F9 で開閉しない）。モータ表：F5 で閉じない・▼。タイムチャートのリサイズ：画面内に収める・大きさを覚える・カーソルは端の上だけ。
  - ActUnit：閉じても F5 でも選択を残す（田中さん決定）。システムレコーダーは閉じると再生モード終了のまま（田中さん決定）。
  - KmxUiStyle：SmallFontSize=13・AddInputField。

**Why:** メニューの操作を普通のアプリと同じにするため。
**How to apply:** 直す時は基盤（CanvasMenuBaseScript・InputManager・CameraController）でまとめて直すと全パネルに効く。関連 [[kmx-part-mass-metadata]] [[kmx-architecture-conventions]]
