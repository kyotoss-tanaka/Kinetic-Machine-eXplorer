---
name: kmx-performance-profiling
description: KMXの負荷調査で判明した支配要因と対策・計測の勘所（2026-09-04時点。描画側が次の本命）
metadata: 
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-09-04T12:17:47.043Z
---

2026-09-04 実施。`PlayerLoop` を **101.69ms → 33.08ms（約3倍）** まで削減してpush済み（`52e81d7`）。

**2026-11-06 R8120（Batches 4.3k・SetPass 461・Tris 3.7M）の再調査:**
- 44fps で画面の大きさ・Render Scale・輪郭線を変えてもほぼ不変＝塗りではない。ビルドは描画スレッド約85%＋Intel DX11ドライバ(igd10um64xe)約80%が律速、メインは約20%
- **DirectX 12 を採用**：同じ視点（Rキー＝起動時のカメラ位置・100%）で D3D11 48fps → D3D12 57fps。BuildAndRun で Windows は [D3D12, D3D11] を明示。
  最初は視点をそろえずに比べて 44→32fps と逆の結論を出しかけた（ユーザー指摘）。**FPS比較は必ずRキーで視点をそろえる**
- DX11だけのビルドを -force-d3d12 で起動すると GRD の計算シェーダー(MainUploadScatterInstances)が無く真っ黒（Blitter例外が毎フレーム）
- エディタの EditorLoop は Meta XR SDK の OVRProjectSetupUpdater（5秒おき・再生中は動かない）。PlayerLoop は 15ms 前後で9月並み
- 未調査：FixedUpdate.ScriptRunDelayedFixedFrameRate（BaseBehaviour.MyFixedUpdate の束）で 16〜24KB/フレームの GC

**計測の勘所（毎回ここでハマる）**
- 全スクリプトの `MyFixedUpdate` は `BaseBehaviour.UpdateProcess` コルーチン1本に合算表示される。
  実体クラス名の `ProfilerMarker` を仕込んであるので `ConveyorScript.MyFixedUpdate` 等で内訳が見える。
  `using` はイテレータ内に置けないので別メソッド経由にしてある
- `EditorLoop` / `Application.Message` / `GUIView.RepaintAll` は全てエディタのオーバーヘッド。見るのは `PlayerLoop` の中だけ。
  スクショを撮るクリックで `HostView.OnLostFocus` が数十ms乗るので、比較には Record をOFFにしてフレームを固定する
- サブステップ数（`Calls`）がフレームごとに変わるので、**1サブステップあたりに正規化**しないと比較を誤る
- `Semaphore.WaitForSignal` はメインスレッドの待ち時間。CPU処理ではない
- `ScriptRunBehaviourFixedUpdate` と `CoroutinesDelayedCalls` はUnityが標準でスクリプト別内訳を出す

**解消済みの支配要因**
| 原因 | 対策 | 効果 |
|---|---|---|
| `Maximum Allowed Timestep` 0.333 → 1フレーム最大16サブステップの死のスパイラル | 0.06（最大3回）へ | 47.08→16.90ms |
| クリック選択専用の `isTrigger` コライダ8,867個がブロードフェーズに載っていた | `Pick` レイヤ(6)へ移し `Physics.IgnoreLayerCollision` で全レイヤ無効化 | `Simulate` 7.27→1.09ms、`SendTriggerEvents` 3.14→0.12ms |
| `ConveyorScript.GetWorldRect` が全コンベア×全ワーク×サブステップで `GetComponentsInChildren<MeshFilter>()` | 静的Dictionaryでキャッシュ（F5時にClear） | GC 95.3→10.5KB |
| `GetComponent<T>()` がnullを返すとエディタ専用のエラー文字列を生成（`EditorOnly[GetComponentNullErrorMessage]`） | `TryGetComponent` へ置換 | GC 15.3KB削減 |
| `entries`/`byF`/`WorkEntry` を毎フレームnew | 使い回し＋インスタンスプール | MyFixedUpdate 3.64→1.62ms/サブステップ |

**Pick レイヤの設計（重要）**
- Layer Collision Matrix はレイキャストに影響しない → クリック選択は不変。`MainProcess.cs` のマスクは `GetMask("Default","Pick")`
- マトリクスの手編集はしない。`m_LayerCollisionMatrix` は16進連結でバイト順を誤ると静かに壊れる。コードから `IgnoreLayerCollision`
- `isTrigger=false` に反転したもの（collision=1ユニット／ROS2障害物）は Default に残す。センサはプレハブ自身がコライダを持つので対象外。XRモードも除外
- カメラ3台とURPのOpaque/Transparentマスクは全て Everything なので描画影響なし

**触ってはいけないもの**
- `ObjectScript.MyFixedUpdate` の `rigi.WakeUp()`。吸盤の `OnCollisionStay` は接触ペア両方が寝ると呼ばれないため、
  静止ワークを拾えなくなる。全廃不可。やるなら「稼働中の吸盤から一定距離内だけ起こす」か `Physics.OverlapBox` への置換

**次の本命＝描画側（未着手。詳細は[[kmx-pending-items]]）**
- Draw Calls **19.9k** ／ Batches 19,929（同数＝バッチング皆無）／ SetPass Calls 214 ／ **Triangles 43.4M** ／ Vertices 47.0M ／ Shadow Casters 0
- `Semaphore.WaitForSignal` が `PlayerLoop` の55%（18.08ms）＝レンダースレッド待ち
- `ParameterLoader.cs` の `StaticBatchingUtility.Combine` はコメントアウト済み。かつ**実行時の `isStatic = true` は静的バッチングに効かない**（ビルド時かCombine明示のみ）ので `isRelease=True` でも未適用
- 順序案: ①SRP Batcher / GPU Resident Drawer が効いているか確認（設定のみ）→ ②Combine復活を実測（メモリ増懸念あり）→ ③根本はLOD/メッシュ簡略化。`Open Frame Debugger` で19,929回の中身を特定するのが当て先の絞り込みに有効

**Why:** 「以前から負荷がかなり上がっている」という体感の原因調査から。当初の仮説（static colliders）は正しく、しかも支配的だった。

**How to apply:** 負荷の相談が来たらまずこの記録の「解消済み」を確認し、描画側の項目から続ける。
[[kmx-architecture-conventions]] [[kmx-conveyor-feature]] [[kmxtool-encoding-caution]]

---

**2026-09-06〜07 の最終結果（ビルド実測・Intel Arc内蔵GPU / 2160x1440）**

| 段階 | PlayerLoop | GC |
|---|---|---|
| 開始時（エディタ） | 101.69ms | 95.3KB |
| 物理対策後 | 33.08ms | — |
| 描画設定後（Forward+ / GRD） | 18.02ms | 14.3KB |
| スクリプト対策後 | 17.41ms | **1.3KB** |
| **ビルド・MSAA無効・ウィンドウ小** | **16.63ms（60fpsキャップ到達）** | |
| ビルド・MSAA無効・最大化 | 34.48ms（約29fps） | |

**律速はフラグメント（塗り）。三角形ではない。**
ウィンドウサイズを変えた計測から、最大化時の内訳は**塗り約30ms・形約4ms**と逆算できた。
→ **LOD対応は不要と確定**（Pixyz再有効化もPrefabMeshMerger改造も回避）。

**効いた順:**
1. **MSAA 2x 無効化** — 26.84→16.63ms。`DXGI.WaitOnSwapChain` 19.37→0.00ms
2. Forward+ ＋ GPU Resident Drawer — Draw Calls 19.9k→6.5k
3. スクリプト（LINQ全走査・アロケーション除去）

**却下: GPU Occlusion Culling。** 2回測って2.2〜3.2倍に悪化。
深度ピラミッド生成と2パス描画のコストが遮蔽の効果を上回る。
Shadow Casters 0・SetPass 792 の構成では効かない。再検討不要。

**さらに詰めるなら:** Render Scale（実行環境に内蔵GPU機と外部GPU機の両方があり得るので
実行時切替が望ましい）と、透明マテリアルの削減（内蔵GPUではオーバードローが致命的）。

**計測の勘所（このセッションで何度も嵌った）:**
- **Profilerは一度フレームを選ぶと追従しない。** 数字が前回と1桁まで一致したら同じフレームを見ている
- **Play中のコンパイルは実行中のコードに反映されない**（Recompile After Finished Playing）
- 段ボールの個数・物理サブステップ数でフレームが揺れる。**1回あたりで正規化して比較する**
- ビルドのProfiler接続には `Kyotoss/Build and Run from KMXTool Config(Debug)` が必要。
  ただし **isRun=false なので自動起動しない**。エクスプローラーから手動起動する
- `Application.targetFrameRate = 60`（Windows）。**`WaitForTargetFPS` が出れば余裕あり**の合図
- [[unity-projectsettings-reload-trap]]
