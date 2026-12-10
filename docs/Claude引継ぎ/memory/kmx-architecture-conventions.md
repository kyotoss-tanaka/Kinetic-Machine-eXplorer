---
name: kmx-architecture-conventions
description: KMX/KMXToolの全体構造・データフロー・単位/スケールの約束事・デバッグ手段（コードから読み取りにくい横断知識）
metadata: 
  node_type: memory
  type: project
  originSessionId: 974b1e22-8647-4fa6-8608-fb770659bc6d
  modified: 2026-08-30T02:19:06.389Z
---

KMX（Unityシミュレータ, c:\Users\ky11249\Unity\Kinetic-Machine-eXplorer, ブランチrefine-URP）と KMXTool（WinForms設定ツール, C:\Users\ky11249\source\repos\KMXTool, ブランチrefine-AllSetting）の横断知識。

**データフロー**
- KMXTool（機番→ユニット→各設定ページ、SettingBase/CmpPrmBaseパターン）→ `AppDefine.OutputSettingFile` 登録の Kmx*Info が JSON 出力（UnitInfo/BacketInfo/PathInfo/WorkInfo等）→ Unity の `ParameterLoader.LoadParameter`（コルーチン）が `GlobalScript.LoadListJson` で読込・GameObject解決（prefabObj.transform.Find）→ `AxisMotionBase.SetUnitSettings`（PreModelRestruct→SetCollision→RenewUnitSetting）
- オプションファイル（PathInfo等）は try/catch→空リストのパターンで後方互換
- 実行時再読込: F5=全ロード、Shift+F5=パラメータのみ

**単位・スケールの約束事（重要・毎回ハマる）**
- KMXTool入力はmm、JSON出力は基本m（/1000）。ただしPathInfoのloopLengthはmm出力（Unity側で/1000）
- 機械プレハブは約1/25.4スケール（lossyScale≈0.0394）のものと、スケール1のユニットが混在。**「実寸で扱う」ときは必ずlossyScaleで打ち消す**（判定はワールドm比較、表示はlocalScaleに1/lossyScale）
- LineRendererの線幅はuseWorldSpace=falseでもワールド単位（スケール非適用）。位置はローカル
- Unityワールド距離(m)≈実寸。ワークの判定は境界ボックス（Renderer.bounds、pivotズレ対策）

**確認表示・デバッグ手段（自己生成方式、シーン編集不要）**
- Ctrl+Shift押下中のみ: 周長オーバーレイ（画面左上）・バケット経路ライン（黄）・ワーク削除範囲球（赤半透明）。切替はBacketPathOverlay（staticに登録、F5でClear）
- Ctrl+Shift+L: Player.log/Editor.logを既定アプリで開く（ParameterLoader.OpenLogFile）
- 選択軸表示: Ctrl+クリック選択でXYZ軸。Aキーで表示トグル（素のAなので誤爆しやすい）
- 干渉チェッカは"SafetyZones"配下と"WorkDeleteZone"名を除外。確認表示オブジェクトを追加する時は除外要否を確認
- 半透明/線マテリアルは SafetyZoneScript.MakeZoneMaterial / URP Unlit方式を再利用

**Unity側の主要スクリプト分担**
- AxisMotionBase: ユニット動作の基底＋バケット循環（経路生成/配置/MoveBacket）
- MotionInternal: 内部デバイス（ST曲線生成、駆動値は1サイクルで0リセット）
- MultiObjectFactoryScript: ワークの生成/削除/受渡/変換（タグ立ち上がりでUpdateObject、works=名前別プール+activeObjects）。リニアのシャトル削除だけObjectDeleteScript
- InputManager.RegisterKey(Key, handler): Ctrl/Shift修飾付きグローバルキー配信

**Why:** 単位系・スケール・データフローはコード断片からは読み取りにくく、削除範囲・経路ライン・軸表示で同じスケールバグを3回踏んだため。

**How to apply:** 位置・距離を扱う新機能では最初に「設定値の単位(mm/m)」「対象transformのlossyScale」「判定空間（ワールドか親ローカルか）」を確認する。表示と判定は必ず同じ空間・同じ値を使う。[[kmx-backet-path-feature]] [[kmxtool-encoding-caution]] [[kmx-work-handling-roadmap]]
