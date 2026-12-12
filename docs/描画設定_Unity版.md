# Unity 版 KMX の描画の設定（Godot 版と比べる条件をそろえるため）

2026-12-12 unity-コーダ君。refine-URP の今の設定・シーン・コードを読んで調べました（動かしての確認はしていません）。7603 を Windows（XR でない・WebGL でない）で表示している時に効いている物を書きます。

## 1. URP アセットと Quality

- Quality の段階：Ultra・Very High・High・Medium・Low・Very Low の 6 つ。どの段階も `customRenderPipeline` は空です。なので、使う URP アセットは Graphics Settings の 1 つだけです。
  - Windows（Standalone）の既定は **High**（3）。エディタで今選んでいるのも High です。
  - Editor の BuildAndRun も High にします。
  - URP では、Quality の段階の影・MSAA の値は使われず、URP アセットの値が効きます。
  - 例外は `vSyncCount`。High は 0（ロード中もコードで 0 にする）です。
- 使う URP アセット：`Assets/URP/Universal Render Pipeline Asset.asset`（レンダラー：`Universal Render Pipeline Asset_Renderer.asset`）

| 項目 | 値 |
|---|---|
| レンダリングの方式 | **Forward+**（m_RenderingMode 2） |
| HDR | **切**（m_SupportsHDR 0） |
| MSAA | **切**（m_MSAA 1＝なし） |
| レンダースケール | 1.0（Settings の「Render Scale」で 0.5〜1.0 に変えられる。PlayerPrefs `kmx.setting.renderScale`。実行時に URP アセットの renderScale を書き換え、エディタでは終了時に戻す） |
| アップスケールのフィルタ | 自動（0） |
| 主の光の影 | 入（解像度 2048） |
| 追加の光 | 入（1 物体あたり 4 つまで）・影は切 |
| 影の距離・カスケード | **5 m・1 段**、ソフトシャドウは切 |
| SRP Batcher | **入** |
| Dynamic Batching | 切 |
| **GPU Resident Drawer** | **入（Instanced Drawing。m_GPUResidentDrawerMode 1）**。Graphics Settings の BRG の変種は「全部残す」（m_BrgStripping 2）なので、実際に効きます |
| LOD のクロスフェード | 入（プレハブに LOD は無い） |
| デプス・不透明のテクスチャ | 切・切 |
| レンダーフィーチャー | **なし**（m_RendererFeatures が空） |
| 色空間 | リニア |
| 静的バッチ | Player 設定では入。ただし、機械は実行時に読み込むプレハブなので static ではなく、効きません |

- 影：URP は入ですが、シーンの光は 2 つとも影が「なし」です（3 章）。なので、**実際には影は描いていません**。

## 2. 材質（7603 のプレハブ 8 つ。Pixyz で作った物）

- プレハブの中の数（YAML を数えた値）：
  - GameObject 約 3.4 万、MeshRenderer **15,483**
  - メッシュ（固有）**3,287**、頂点（固有のメッシュの合計）約 466 万
  - 材質 416
- メッシュは使い回しが多く、1 つのメッシュを平均 4.7 個のレンダラーが使っています。
- プレハブに書かれているシェーダー：
  - KMX のシェーダーグラフ：OpaqueShader 310、TransparentShader 31、LinesShader 7
  - URP/Lit：68（材質の名前は「Standard」など）
- **実行時に全部置き換えています**（ParameterLoader.RefreshAllMaterials。読み込みが終わった時）。
  - 名前に「Default Line Material」を含む材質 → `Shader Graphs/LinesShader`。色は黒、`_Alpha`＝0.5（線の表示が切なら 0）。
  - それ以外で `_Surface` のある材質 → 0 なら `Shader Graphs/OpaqueShader`、1 なら `Shader Graphs/TransparentShader`。
  - スイッチ・シグナルタワーの中の材質は除きます。
- シェーダーグラフの中身（`Assets/Resources/Shaders`）：

| シェーダー | 種類 | 面 | 表・裏 | 影を落とす・受ける |
|---|---|---|---|---|
| OpaqueShader | URP Lit（Metallic） | 不透明 | 表だけ | 入・入 |
| TransparentShader | URP Lit（Metallic） | 半透明（アルファ） | 表だけ | 入・入 |
| LinesShader | URP Unlit | 半透明（アルファ） | 表だけ | 入・入。断面（DANMEN）用の `_ProjectorPos`・`_ProjectorF` も持つ |

- GPU Instancing：材質 416 個とも**切**（m_EnableInstancingVariants 0）。描画をまとめるのは、SRP Batcher と GPU Resident Drawer です。
- 半透明の材質：**ある**。`_Surface`＝1 が 45 個（色のアルファが 1 未満の材質も 45 個）。カバー・アクリルなどです。
- レンダラーの設定：15,483 個とも、影を落とす・受けるが入です（ただし、光の影が切なので描かれない）。

## 3. 光・環境光・背景

- 平行光源は **2 つ**。どちらも**影なし**です。
  - 「Directional Light」：強さ 0.3、少し黄色み（0.99, 1, 0.93）
  - 「Camera」の GameObject に付いた平行光源（ヘッドライト。カメラと一緒に向きが変わる）：強さ 0.2、白
- 光の強さはリニアの強さ、色温度は入（Graphics Settings）。
- 機械のプレハブにも、シーンのほかのプレハブ（17 種）にも、光とカメラは無いです。コードで光を足している所もありません。
- 環境光：**Skybox**（m_AmbientMode 0、強さ 1）。反射は Skybox（強さ 1）。フォグは切です。
- ライトマップ：ベイクは入の設定ですが、Lighting Data は既定のままです（機械は実行時に読むので、ベイクの光は当たらない）。
- 背景：カメラの Clear Flags は **Skybox**。Skybox の材質は Unity の既定の Procedural Skybox（Default-Skybox）です。
- 床：シーンに「Floor」があります。カメラが床より下にいる間は、FloorAutoHide が消します。

## 4. カメラ・ポストプロセス

- メインカメラ：
  - 透視、視野角 27°（縦）、ニア 0.1 m、ファー 1000 m
  - MSAA 切・HDR 切
  - ポストプロセス **切**（m_RenderPostProcessing 0）、アンチエイリアス **なし**（m_Antialiasing 0）
  - 影の描画は入、デプステクスチャは URP の設定に従う
- URP の **Volume は無い**です（シーンにも、そのほかのプレハブにも無い）。ポストプロセスは何も効いていません。
- 古い Post Processing Stack v2 の部品の名残：LedScript が実行時に PostProcessVolume を足しますが、URP では効きません。カメラに付いた EdgeDetectionEffect（OnRenderImage）は切で、URP ではそもそも呼ばれません。

## 5. 垂直同期・フレームレート

- ロード中：`QualitySettings.vSyncCount = 0`、`Application.targetFrameRate = LoadingFrameRate`（3D の描画は止めて UI だけ）。
- 読み込みが終わった後：`targetFrameRate = 60`（Windows・エディタ）。
  - XR の時は 120、WebGL の時は設定の値（既定 15）です。
- vSync は 0 のまま（High の段階も 0）です。なので、**Windows では「vSync なし・60 fps で止める」** です。
- Godot で比べる時は、`Engine.max_fps = 60`・`DisplayServer.window_set_vsync_mode(VSYNC_DISABLED)` にそろえるか、両方とも 60 の制限を外して測るのがよいです。

## 6. 輪郭線（稜線）

- **描いています。**
- 方法は、**Pixyz で取り込んだ線（CAD の面の境目）を、メッシュの線のサブメッシュ（トポロジー Lines）として、LinesShader で GL の線（1 ピクセル）として描く** 形です。
  - 取り込みの設定：ImportLines・ImportPatchBoundaries
  - 固有のメッシュ 3,287 のうち 3,244 に線のサブメッシュがあります。レンダラーの多くは材質 2 つ（面＋線）です。
  - 線の色は黒、アルファ 0.5（半透明）です。
  - Settings の「線の表示」（PlayerPrefs `kmx.setting.useLines`。既定は入）で、アルファを 0 にして消します（描画の呼び出し自体は残ります）。
- レンダーフィーチャーや後処理での輪郭（エッジ検出）は使っていません（4 章のとおり、EdgeDetectionEffect は切）。
- 気を付ける所：線の材質のうち名前が「Default Line Material」でない物（「Line #a3aaad00」など）は、LinesShader にならず、`_Surface` に従って Opaque／Transparent になります。

## 7. Godot 版でそろえる時の要点

- 光：平行光源 2 つ（0.3 と、カメラに付いた 0.2）・影なし・環境光は空（Procedural Sky）・背景も空
- 描画：HDR なし・MSAA なし・ポストプロセスなし・リニア・レンダースケール 1.0
- 材質：不透明は Lit（Metallic）、半透明はアルファブレンド（45 材質）、片面
- 輪郭線：線のサブメッシュを Unlit の黒・アルファ 0.5 で描く（Godot では、ArrayMesh の PRIMITIVE_LINES の面＋unshaded・半透明の材質）
- まとめ描き：Unity は SRP Batcher と GPU Resident Drawer（同じメッシュの使い回しをインスタンス描画）。Godot は同じメッシュ・同じ材質を自動でまとめるので、メッシュを使い回したまま取り込むのがよいです（GLB でメッシュが別々に複製されていないか）。
- フレームレート：60 fps で止める・vSync なし（測る時は両方とも制限を外す）
