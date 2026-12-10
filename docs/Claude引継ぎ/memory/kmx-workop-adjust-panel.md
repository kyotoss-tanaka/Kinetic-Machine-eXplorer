---
name: kmx-workop-adjust-panel
description: ワーク位置調整パネル(F9)と削除位置の基準規則、ワーク操作設定に項目を足すとき直す4箇所
metadata: 
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-09-04T08:55:47.498Z
---

2026-09-04 実装。KMX上で位置を合わせてKMXToolへ転記する往復ワークフローを整備した（両リポジトリpush済み）。

**F9 調整パネル（WorkAdjustPanel.cs、自己生成・シーン編集不要）**
- 対象: 生成位置 / 削除位置 / 変換元オフセット / 変換先オフセット。`WorkAdjustPanel.Register()` で
  MultiObjectFactoryScript がロード時に登録。値の読み書きはデリゲート（設定クラスが private のため）
- 軸ラベル(青字)の左右ドラッグでスクラブ。**GUIイベントではなく Input System の実マウス座標**で
  差分を測る（GUI の mousePosition はウィンドウ内でしか更新されず、外に出ると止まる）。
  反映は `EventType.Repaint` で1フレーム1回。Shift=×10 / Ctrl=×0.1
- ＜＞は 10mm・1° 刻み。「値をコピー」→ KMXTool の該当欄を**ダブルクリック**で6項目一括取り込み
  （`AppDefine.ReadOffsetFromClipboard`。カンマ/タブ/空白区切り、6個ちょうどでないと無効）
- 表示中は `BacketPathOverlay.ForceShow = true` で Ctrl+Shift の確認表示を維持（ボタン操作中は
  キーを押しっぱなしにできないため）
- ゴースト/削除球のクリックで対象切替。**表示物はコライダを持たない**のでパネル専用の
  レイキャスト（レンダラ境界のAABB、LineRendererは除外）。パネル開時のみ動作
- 原点XYZ軸は「パネル開=選択中のみ / 閉=全対象」。選択状態の目印を兼ねる
- F キー: 通常オブジェクト未選択なら `WorkAdjustPanel.TryGetSelectedPosition()` の対象へフォーカス

**削除位置の基準は機構別（重要）**
| 機構 | 基準 |
|---|---|
| コンベア | 搬送面の最上流(fMin)×天面(uMax)×幅中央 = `ConveyorScript.TryGetSurfaceOrigin()`。X=横/Y=上/Z=流れ |
| バケット | 経路上の固定点（`IsFixedDeletePos` / `TryGetBacketDeletePoint`）。objBaseは失敗時フォールバック専用 |
| 通常機構 | 動作部（moveObject）。生成・変換と同じ |

- `ConveyorScript` は削除設定の登録より後に付与されるため**遅延解決**が必須
- 確認表示の球はコンベア基準が動的なので、表示中のみ毎フレーム再配置する
- 判定中心のオフセットは全て「ワールド位置＋姿勢回転」の実寸規約。`TransformPoint` を使うと
  親スケール(1/25.4)が掛かって約1/25に縮む（アタッチ/変換にこのバグがあり修正済み）

**ワーク操作設定に項目を足すときに直す4箇所（2回踏んだ）**
1. `CmpPrmWorkOp.cs` の読み込み（設定→WorkOpData）
2. `CmpPrmWorkOp.cs` の保存（WorkOpData→各設定）＋ `IsCellEnabled`＋Designerの列
3. `CmpPrmWorkFlow.cs` の `ToOpData`（設定→ダイアログ）
4. `CmpPrmWorkFlow.cs` の書き戻し（ダイアログ→設定）＋ `FrmWorkOpEdit`（別画面。グリッドとは独立）

グリッドだけ直してもフロー図の「編集...」ダイアログ経由では保存されない。`new WorkTransferSetting.WorkTransferData`
と `new WorkOpSetting.WorkOpData` を grep して全箇所を確認するのが確実。
`CmpPrmWorkTransfer.cs` はツリーにノードが追加されなくなっており到達不可（レガシー）。

**Why:** 「ツールで入力→出力→F5→確認→修正」の往復が重かった。KMX上で見ながら合わせて転記する形にした。

**How to apply:** ワーク位置系の調整依頼はまずF9パネルの対象追加で足りるか検討する。
[[kmx-work-handling-roadmap]] [[kmx-conveyor-feature]] [[kmxtool-encoding-caution]]
