# Godot で KMX の 3D 表示を速く・軽くする案（調査メモ）

2026-12-12 godot-プランちゃんの依頼で調べた物。対象は 7603（R8120 の 8 本）を Godot 4.8 .NET・Forward+ で表示した時の、描画の速さ・GPU・メモリ。測った数字は `D:\Work\…\CAD\Test\eval_godot\`（リポジトリの外）、評価のコードは `Godot/Eval/`（6cacb64）。まだコードは書いていない。案を見て決める。

## 1. 結論（順位）

| 順 | 手 | 効く見込み | 手間 | KMX の使い方との相性 |
|---|---|---|---|---|
| 1 | **稜線（線）の描き方を変える**（§3.1） | 描画呼び出しの約 8 割が線。線を不透明にするだけで呼び出しが大きく減り、GPU も約 3 分の 1 減る見込み | 小（材質 1 つ）〜中（線を別ノードにして距離で消す） | 見た目が少し変わる（黒 α0.5 → 暗い灰の不透明）。田中さんに見て決めてもらう |
| 2 | **可動部をユニット（剛体）ごとにくっつける**（§3.2） | 残り約 2,500 の呼び出し → 数百。CPU 描画 1.5 ms → 1 ms 前後 | 中（Merger の流用） | 動かすのはユニットの根 41 個の Transform だけ。毎フレーム動かすのに向く |
| 3 | **くっつけた部品の選択・強調・非表示を、部品番号＋シェーダで作る**（§3.3） | 作り直しなしで 1 部品ずつ隠す・色を変える。切り替えは 1 ms 以下 | 中（シェーダ 1 つ・部品の表・選ぶ判定） | KMX の使い方（部品を選ぶ・強調・非表示）をそのまま満たす。1・2 と組み合わせる前提 |
| 4 | **深度の前処理（depth prepass）を切る**（§3.4） | 固定部の三角形を 2 回描いている分が減る。GPU・CPU とも 1〜3 割減の見込み（要測定） | ごく小（設定 1 行、実行時にも変えられる） | 影響なし |
| 5 | **メモリ：くっつける時に頂点を圧縮・使い回しの多い形は MultiMesh に残す・読み込みのデータをすぐ捨てる**（§3.5） | くっつける形の +1,336 MB → +700 MB 前後の見込み | 小 | 影響なし（線と面の圧縮の基準が違うと線が面に沈む可能性。要確認） |
| 6 | **小さい部品を距離で消す・三角形の LOD を実行時に作る**（§3.6） | GPU は描く三角形の数にほぼ比例（§2.1）。GPU の弱い PC で効く | 小（visibility_range）〜中（LOD） | 遠くで小物が消える。全体を見る時だけ。線には LOD が効かないので 1 と組 |
| 7 | **測り方の見直し**（§3.7） | 「GPU が Unity の 4.6 倍」は Unity 側の数字が怪しい。追う前に検算 | 小 | ― |
| 8 | Mobile 描画に替える（§3.8） | 前処理なしで GPU は減るが、自動インスタンス描画がなく呼び出しが増える。くっつけた後なら試す価値あり | ごく小（起動引数） | 影響なし |
| 9 | 線分の間引き（§3.9） | 線分 251 万 → 推定 6〜7 割。GPU・メモリ | 中 | 見た目はほぼ同じ |
| 10 | 同じ形の重複を探す（§3.10） | 不明（GLB の作り方しだい） | 小 | 影響なし |
| － | 描画を別スレッドに（§3.11） | 実験的で落ちることがある | － | 本番では見送り |
| － | 遮蔽カリング（§3.12） | 格子単位では効きにくく、CPU を食う | 中 | 可動部が動くと BVH を作り直す |
| － | RenderingServer を直接使う（§3.13） | 描画の CPU の主は RS の中なので、ノードを省いても小さい | 大 | 選択・親子の管理を自前にする |

まず試す順（Godot を起動して測るので、始める前にプランちゃんに一言）：

1. 設定だけ：深度の前処理を切る（4）→ 線を不透明に（1 の軽い形）→ Mobile（8）。どれもコードは数行。
2. 測り方（7）：Unity の GPU を NVIDIA の表示（GPU 使用率）で検算、Godot はエディタの Visual Profiler でパスごとの GPU 時間。
3. 作り込み：可動部のくっつけ（2）→ 部品番号のシェーダ（3）→ メモリ（5）→ 距離で消す・LOD（6）。

## 2. 今日の数字から分かること

### 2.1 GPU の時間は「描いた物の数」にほぼ比例する（固定の手間ではない）

eval_godot の工夫なしの回を、描いた物（三角形＋線分。Godot の `RenderTotalPrimitivesInFrame`）の数で並べると、ほぼ直線に乗る：

| 回 | 描いた物（百万） | GPU（ms） |
|---|---|---|
| 13:30:26（一部の GLB） | 1.67 | 0.47 |
| 13:55〜13:58（非表示を外した後） | 7.75 | 1.38 |
| 13:39〜13:50（非表示を外す前） | 15.39 | 2.47〜2.64 |

→ GPU ≒ **0.24 ms ＋ 0.147 ms × 百万**。Forward+ の 1 フレームの固定の手間は約 0.25 ms で、残りは三角形 524 万＋線分 251 万を描く分。だから GPU を減らすには「描く数を減らす」（線・LOD・小物を消す・前処理をやめる）しかなく、まとめ描きでは減らない（くっつけても 1.43 ms のまま、という今日の結果と合う）。

この見方は GPU の弱い PC でそのまま効く。RTX 5070 で 1.4 ms なら、ラスタの力が 10 分の 1 の内蔵 GPU で 10〜15 ms（60 fps の限界）になりうる。

### 2.2 描画呼び出し 9,916 の内訳は、ほとんど線

Godot の Forward+ は、**不透明**の面で「同じメッシュ・同じ材質」が並ぶと自動で 1 回のインスタンス描画にまとめる（docs「Use automatic instancing」。Forward+ だけ。半透明は決してまとめない）。半透明は奥から順に並べ替えて 1 つずつ描く。

7603 の線は黒 α0.5 の半透明なので、部品 7,700 個の線の面 ≒ 7,700 回が、まとめられずに残る。三角形の面は自動でまとまって約 2,200 回。合わせて約 9,900 ≒ 9,916 と合う。MultiMesh（6,401）・くっつける b（3,529）で減った分も、主に線がまとまった分。

くっつける b の残り 3,529 のうち、約 2,500 が可動部（2,103 部品 × 線＋面。線は 1 つずつ）。

### 2.3 Unity の「GPU 0.31 ms」は、そのまま信じない方がよい

- RTX 5070 の三角形のラスタは理論で毎秒 150 億個前後。三角形 524 万＋線分 251 万を 0.31 ms で描くには毎秒 250 億個が要り、理論の上限を超える。
- Unity の測定（KmxEval）は `FrameTimingManager.gpuFrameTime` と ProfilerRecorder「Triangles Count」。「描いた三角形 231 万」が場面の 524 万より少ない（全体が画面に入っているのに）ので、GPU Resident Drawer（BatchRendererGroup）で描いた分を数えていない疑いがある。GPU 時間も同じ仕組みで取りこぼしている可能性がある。
- Unity 側の設定は確認した：GPU 遮蔽カリングは**切**（`m_GPUResidentDrawerEnableOcclusionCullingInCameras: 0`）、深度プライミング切、Forward+、HDR 切。なので Unity が描く量を減らしているわけではない。
- 検算の仕方（§3.7）：NVIDIA アプリのオーバーレイで GPU 使用率を見る。Godot（くっつける b）は 1.43 ms × 426 fps ≒ 61%、Unity が本当に 0.31 ms なら 0.31 × 398 ≒ 12%。ひと目で分かる。

### 2.4 メモリの内訳（工夫なし・--free-gltf、eval_20261212_143611.json）

| 時点 | プロセス private（MB） | Godot static（MB） | ビデオ（MB） |
|---|---|---|---|
| 読み込み前 | 831 | 87 | 57 |
| 読み込み後 | 1,939 | 801 | （更新前） |
| glTF を捨てた後 | 1,577 | 305 | 177 |

- glTF の読み込みデータ（GltfState・ImporterMesh・GLB のバッファ 160 MB）で約 500 MB（static 801 → 305）。本番では読んだらすぐ捨てる。
- Godot はメッシュの頂点データを CPU 側に写しとして持たない（RD の mesh_storage は GPU のバッファだけ持ち、読み出す時は GPU から戻す）。残る static +218 MB はノード 14,743・glTF の名前・材質・Variant の配列など。
- プロセス +746 MB のうち static +218・ビデオ +120 を引いた約 400 MB は、Vulkan ドライバ（NVIDIA）・VMA の確保・ステージングバッファ（既定で最大 128 MB）・.NET の分。ここは Godot からは減らしにくい。`RenderingServer.GetRenderingInfo(BUFFER_MEM_USED)` と `RenderingDevice.GetMemoryUsage` を一緒に出せば切り分けられる。
- くっつける形で +1,336 MB になるのは、頂点が 2.1 倍になるのに加えて、**Merger が作る面は非圧縮**だから。GLB を読んだ時は Godot が既定で頂点を圧縮している（gltf_document.cpp の `_parse_meshes` は `ARRAY_FLAG_COMPRESS_ATTRIBUTES` を既定で付ける。位置 16 bit・法線 16 bit の八面体で、1 頂点 20 バイト → 12 バイト程度）。くっつけた面は `AddSurfaceFromArrays` に flags を渡していないので、元より 1 頂点あたり重い。

## 3. 各案の詳しい話

### 3.1 稜線（線）の描き方を変える

今：各メッシュの線の面（PRIMITIVE_LINES）を unshaded・黒・α0.5 の材質で描く。半透明なので奥から並べ替え・1 つずつ・自動インスタンスなし。線分 251 万は GPU の約 3 分の 1（0.147 × 2.51 ≒ 0.37 ms）。

案（軽い順）：

- **a. 線を不透明にする**：`Transparency = Disabled`・色を暗い灰（例 0.25）にする。不透明の面として扱われ、自動インスタンス描画が効く（同じメッシュが並べば 1 回）。くっつける b と組み合わせれば、線の呼び出しは格子ごとに 1 回。見た目：黒 α0.5 は「下の色を半分に暗くする」なので、灰色の部品では暗い灰の不透明とほぼ同じ。色の濃い部品では少し違う。深度の前処理にも線が入るので、GPU の節約は不透明化だけでは小さい（4 と組む）。
- **b. 線を別の MeshInstance3D に分け、距離で消す**：`visibility_range_end`（例 3 m）で、全体を見る時は線を描かない。Forward+ なら `visibility_range_fade_mode = Self` でじわっと消せる。全体表示の GPU は約 0.37 ms 減、メモリは変わらない。見た目：全体を見る時に線がない。KMX の設定「線の表示」の第 3 の値（近くだけ）として出せる。
- **c. 稜線をスクリーン空間の後処理で出す**（深度・法線の差分で輪郭）：線のデータ（頂点 350 万・索引）を持たない。GPU は画面の大きさだけで決まる（1600×900 で 0.1〜0.2 ms）。メモリは線の分（推定 CPU・GPU とも 60 MB 前後）が消える。見た目：CAD の面の境目（フィレットの端など）は出ず、形の輪郭だけになる。Unity 版 KMX とは見え方が変わる。GPU の弱い PC 向けの選択肢。
- **d. 線分の間引き**（§3.9）。

相性：線の表示の切り替え（KMX の設定 useLines）は、どの案でも材質か visibility で切れる。選択の強調（3.3）で線の色を変える時も、部品番号の仕組みをそのまま使える。

### 3.2 可動部をユニット（剛体）ごとにくっつける

今：可動部 41 ユニット・2,103 部品は部品のまま描き、約 2,500 回（主に線）。MultiMesh に入れて毎フレーム `SetInstanceTransform` を 2,103 回呼ぶ形（--batch=all）は、C# からの呼び出しが重くてかえって遅かった。

案：可動部の根（動作モデル）ごとに、その下の部品を材質ごとに 1 つのメッシュにくっつける（Merger と同じ。ただし焼き込む座標は根のローカル）。根の下にさらに根がある時は、内側の根の部品は内側に入れる（根ごとに「自分の直属の部品」でくっつける）。動かす時は根の Transform を書くだけ（41 回）。呼び出しは 41 × 材質数 × 2（面・線）≒ 300〜500 回。

- 手間：Merger の流用で中。KMX の機構（動作モデル）の親子は KmxMovable で引けている。
- 相性：KMX は可動部を毎フレーム動かすが、動くのは根の Transform だけなので、今の Unity 版と同じ考え方。
- 注意：ユニットの中の部品を選ぶ・隠す・色を変えるのは 3.3 と同じ仕組みで。ユニットの組み替え（KMXTool で動作モデルを変える）は読み込み直しになるが、今も同じ。

### 3.3 くっつけた部品の選択・強調・非表示（作り直さない形）

報告では「1 部品を隠すには格子を作り直す」としている。作り直さない形：

- くっつける時に、各頂点に**部品番号**を書く（`ARRAY_CUSTOM0`、R32 の uint か RGBA8。部品 7,700 なら 16 bit で足りる）。
- 部品の**状態の表**を 1 枚のテクスチャ（部品数 × 1、RGBA8：色の上書き・強調・非表示のフラグ）に持ち、変えた時だけ `ImageTexture.Update`（7,700 部品でも数十 KB）。
- 材質はシェーダ 1 つ（Lit のまま）：頂点で部品番号から状態を引き、非表示なら `discard`（または頂点を NaN にして捨てる）、強調なら色を混ぜる。材質 416 は色の違いなので、色も表から引けば**材質を 1 つ**にでき、格子ごとの面が 1 つになる（呼び出しが格子の数 ≒ 44 ＋ 線）。半透明 45 材質は別の面（半透明のシェーダ）にする。
- 部品を**選ぶ**：
  - CPU：読み込み時に部品ごとの AABB と、メッシュの参照・Transform を表に残す（ノードは残してもよいが、描かないならノードは要らない）。クリックのレイを AABB で絞ってから三角形で当てる（C# で `Geometry3D.RayIntersectsTriangle`）。7,700 部品・524 万三角形でも、AABB の木で絞れば 1 ms 台。
  - GPU：部品番号を色で描く SubViewport を 1 枚持ち、クリックした画素を `GetImage` で読む。1 クリック数 ms。実装は小さいが、画面の大きさのビューポートがもう 1 枚要る（メモリ）。
- 「部品を 1 つだけ動かす」（KMX の手動操作で可動部の中の部品を動かすことがあるなら）は、その部品を格子から外して部品のまま描く（切り替えた瞬間に格子を作り直す。44 分の 1 なので 20〜30 ms）。

相性：KMX の部品の選択・強調・非表示の切り替えをすべて満たし、切り替えは表の更新だけ。くっつける b の土台（計画 §4）と両立する。

### 3.4 深度の前処理を切る

Forward+ は既定で、不透明の面を先に深度だけ描いてから色を描く（`rendering/driver/depth_prepass/enable`＝true。docs は「重なりの多い場面で効き、隠れる面が少ない場面では損になる」「実行時にも変えられる」）。CAD の表示は材質が単純で（Lit・テクスチャなし）、重なりの損より「全部の三角形を 2 回描く」損の方が大きい見込み。

- 試し方：`project.godot` に `[rendering] driver/depth_prepass/enable=false`、または起動直後に `ProjectSettings.SetSetting`。
- 見込み：固定部の三角形（最大 524 万）を 1 回分減らす → GPU 0.3〜0.7 ms、前処理の分の呼び出しも消える。
- 注意：SSAO・SSR・接触影を使うと前処理は強制で戻る（KMX は使わない）。Mobile 描画にはそもそも前処理がない。

### 3.5 メモリ

- **くっつける時に `ARRAY_FLAG_COMPRESS_ATTRIBUTES` を付ける**：Merger の `AddSurfaceFromArrays(prim, arr, flags: ...)`。GLB を読んだ時と同じ圧縮になる（1 頂点 20 → 12 バイト程度）。くっつけた 1,000 万頂点で 80 MB 以上減る見込み。注意：位置は面ごとの AABB を基準に 16 bit に丸めるので、**線の面と三角の面の基準が違うと線が面に沈んで点線に見える**可能性がある。今の GLB も圧縮されているので既に同じ条件のはず（画面の写しでは問題なさそう）。確かめ方は `ArrayMesh.SurfaceGetFormat` に flag が立っているか。沈むなら線のシェーダで深度を手前にわずかにずらす。
- **使い回しの多い形は MultiMesh、1 回しか使わない形だけくっつける**（混ぜ方）：今日の数字では使い回しが 737 種類 4,679 個。これを MultiMesh（1 種類 1 回の呼び出し）に残し、残り 3,021 個だけ格子にくっつければ、頂点は増えない（+741 MB のまま）。呼び出しは 737 ＋ 格子 ＋ 可動部。3.1a（線を不透明に）と組めば、MultiMesh の線も 1 回ずつ。
- **読み込みのデータをすぐ捨てる**：GltfState・GltfDocument は場面を作ったら Dispose（--free-gltf と同じ。約 500 MB）。C# の `Godot.Collections.Array`（`SurfaceGetArrays` の戻り）は GC まで native を持つので、使い終わったら `Dispose`。
- **面を 65,536 頂点以下に分ける**：Godot は頂点が 65,536 以下なら索引を 16 bit にする（mesh_storage.cpp `is_index_16`）。くっつけた格子の面は超えるので 32 bit になっている。分ければ索引が半分。呼び出しは増えるが自動インスタンスの対象（不透明）なので小さい。
- `RenderingServer.GetRenderingInfo(BUFFER_MEM_USED)` と `RenderingDevice.GetMemoryUsage(MEMORY_TOTAL)` を評価に足すと、ビデオ・ドライバ・Godot の切り分けができる。

### 3.6 小さい部品を距離で消す・三角形の LOD

GPU が描く数に比例するので、GPU の弱い PC では「描かない」が一番効く。

- **小さい部品を距離で消す**：読み込み時に部品の AABB の大きさで組を分け（例：最大辺 20 mm 以下のねじ・ワッシャ類）、格子ごとに「小物」の面を別の MeshInstance3D にして `visibility_range_end`（例 2〜4 m）を付ける。CAD では小物が三角形の大半を占めることが多い（要測定：部品の大きさごとの三角形の数を出せば見込みが分かる）。見た目：全体を見る時に小物が消える（Forward+ なら fade で目立たなくできる）。
- **三角形の LOD を実行時に作る**：`GltfState.GetMeshes()[i].Mesh`（ImporterMesh）に `GenerateLods(角度, 角度, [])` を `GenerateScene` の前に呼ぶ。meshoptimizer が面を減らした段を作り、画面上の大きさで自動で切り替わる（`Viewport.MeshLodThreshold`・`lod_bias`）。条件：**索引のある面だけ**（索引なしだと作られない。フォーラム 4.4 の報告の原因）。線の面には作られない。くっつけた面にも効く（ArrayMesh の `lods` 引数）が、くっつける前の形で作ってから焼き込む方が簡単。読み込みが数秒延びる。見た目：遠くでわずかに粗い（既定の 1 px で見た目はほぼ変わらない、と docs）。
- 実行時 LOD は KMXTool の GLB（面を減らした物）とは別の話。本番で細かい GLB を使う前提なら効く。

### 3.7 測り方の見直し

- Unity：NVIDIA アプリのオーバーレイ（GPU 使用率）で 0.31 ms を検算（§2.3）。別の手は Intel PresentMon（GPU Busy を出す。入れるなら先に聞く）。
- Godot：エディタの Debugger → Visual Profiler で、深度の前処理・不透明・半透明・空などパスごとの GPU 時間が見える（コード不要）。線と前処理がどれだけかはこれで分かる。
- Godot の固定の手間：GLB なしの空の場面を 1 回測る（§2.1 の 0.24 ms を確かめる）。評価に `--glb=` 空の時でも測る道が要る（小さな直し）。
- RenderDoc・Nsight は入れるなら先に聞く。Visual Profiler で足りる見込み。

### 3.8 Mobile／Compatibility 描画

- Mobile：深度の前処理がない・バッファが軽い。ただし自動インスタンス描画がなく、1 面 1 回。工夫なしだと呼び出しが 16,000 に増えて CPU が悪化する。**くっつけた後**なら呼び出しが少ないので、GPU・メモリで勝つ可能性がある。起動引数 `--rendering-method mobile` で試せる（コードなし）。
- Compatibility（OpenGL）：前処理あり・自動インスタンスなし・呼び出しの CPU が重い。期待薄。GPU の弱い PC の最後の手として残す。

### 3.9 線分の間引き

CAD の稜線は円や曲線を細かい折れ線にしているので、折れ線を角度（例 5°）で間引けば線分は 3〜4 割に減る見込み（要測定）。読み込み時に C# で処理（LineStrip なら隣り合う線分、Lines なら端点でつないでから）。GPU 0.2 ms 前後・メモリ 40 MB 前後。見た目はほぼ同じ。

### 3.10 同じ形の重複を探す

3,355 メッシュのうち、頂点配列が同じ（ハッシュが一致）物があれば 1 つにまとめる。Pixyz の書き出しが同じ形を別メッシュにしていれば、MultiMesh の効きとメモリが良くなる。効果は不明。読み込み時にハッシュを取るだけなので手間は小。

### 3.11 描画を別スレッドに（thread_model＝2）

docs：「実験的。粒子・窓の大きさの変更で落ちる既知のバグがある。本番には勧めない」。KMX の機構の計算と描画の準備を重ねられる利点はあるが、見送り。

### 3.12 遮蔽カリング

OccluderInstance3D ＋ ArrayOccluder3D を実行時に作れるが、CPU で毎フレーム描く（embree）。格子単位でくっつけた後は、格子 1 つが隠れることは少なく効きにくい。可動部が動くと BVH を作り直す。低い。

### 3.13 RenderingServer を直接使う

ノード 14,743 を持たずに `InstanceCreate2` で描く。描画の CPU（1 呼び出し 0.5 µs 前後）は RS の中の並べ替え・コマンド作成なので、ノードを省いても減らない。選択・親子の管理を自前にする手間が大きい。今はしない。ノードは残して描くのだけ止める今の形（`InstanceSetVisible(false)` は BVH からも外れる）でよい。

## 4. 次にすると決まった時の、評価コードへの小さな追加（コーダ君へ回す候補）

- `--depth-prepass=0|1`（設定を切る）
- `--line-mode=alpha|opaque|range|none`（3.1 の a・b を試す）
- `--merge-movable`（3.2。可動部を根ごとにくっつける）
- `--merge-compress`（3.5。くっつけた面に圧縮 flag）
- `--merge-mixed`（3.5。使い回しは MultiMesh、1 回だけの物は格子）
- 部品の大きさごとの三角形・線分の数を JSON に出す（3.6 の見込みを数字で）
- `RenderingServer.GetRenderingInfo(BUFFER_MEM_USED)`・`RenderingDevice.GetMemoryUsage` を mem に足す
- GLB なしでも空の場面を測れる道（固定の手間）

## 5. 出典（読んだ物）

- Godot 4.8 docs：ProjectSettings（depth_prepass/enable・disable_for_vendors・threads/thread_model・mesh_lod・occlusion_culling・staging_buffer）、Optimizing 3D performance（Use automatic instancing：Forward+ だけ・半透明はまとめない）、Mesh LOD、ImporterMesh（generate_lods）、GLTFDocument（IMPORT_FLAG_FORCE_DISABLE_MESH_COMPRESSION）、MultiMesh（1 つずつの非表示はない。visible_instance_count・use_custom_data・use_colors）、GeometryInstance3D（visibility_range_*・lod_bias・instance_shader_parameter）、RenderingServer（RenderingInfo）、Occlusion culling
- Godot のソース（master）：render_forward_clustered.cpp（`_fill_instance_data` の repeat：sort_key1/2 が同じ隣の要素をまとめる。半透明は `sort_by_reverse_depth_and_priority`）、render_forward_mobile.cpp（前処理なし・repeat なし）、mesh_storage.cpp（CPU の写しは持たない・`is_index_16 = vertex_count <= 65536`）、gltf_document.cpp（`_parse_meshes` の `ARRAY_FLAG_COMPRESS_ATTRIBUTES` は既定で付く）
- フォーラム：ImporterMesh.generate_lods が索引のない面に LOD を作らない件（4.4）
- Unity 側：refine-URP の `Assets/URP/Universal Render Pipeline Asset.asset`（GPU 遮蔽カリング 0・深度プライミング 0）、`Assets/Scripts/Common/KmxEval.cs`（FrameTimingManager・ProfilerRecorder）、docs/描画設定_Unity版.md
- 測った結果：eval_godot の eval_results.csv・eval_results_old_*.csv、eval_20261212_143611.json

## 6. 追記（2026-12-12 夕方）：Unity の GPU 0.31 ms は本物だった。差の理由の見立て

godot-プランちゃんの検算（Windows の GPU Engine 3D の使用率を 20 秒平均）：Unity 13.8%・約 410 fps → 1 フレーム約 0.34 ms。Godot（くっつける b）64.3%・438 fps → 約 1.47 ms。どちらも各エンジンの測定値と合うので、**§2.3 の「理論の上限を超える」は誤り**。背面の三角形と画面で 1 画素に満たない三角形は、ラスタの前の段で速く捨てられるので、三角形 524 万＋線分 251 万を 0.34 ms で描けないとは言えなかった。GPU の差（約 4.3 倍）は本物として扱う。

Godot の「描いた物 775 万」は三角形＋線分で、深度の前処理の 2 回目は数えていない。前処理を入れた実際の量は三角形 524 万 × 2 ＋ 線分 251 万 ≒ 1,300 万なので、1 プリミティブあたりの差は 4.3 倍ではなく約 2.5 倍。

差の理由の見立て（効きそうな順。どれも Visual Profiler か 1 つずつの試しで切り分けられる）：

| 見立て | 根拠 | 見込み | 確かめ方 |
|---|---|---|---|
| **A. 深度の前処理で固定部を 2 回描いている** | Unity の URP は深度プライミング切で 1 回。Godot は既定で 2 回 | 最大 0.5 ms 前後 | 設定で切る（コーダ君が測定中） |
| **B. 索引の並びが頂点キャッシュに向いていない** | Unity のプレハブは取り込み時に Optimize Mesh で並べ替え済み。細かい GLB は Pixyz の中間ファイルから Unity を通さずに作ったので、Pixyz のままの並びの可能性。並びが悪いと三角形 1 つあたりの頂点シェーダの回数が 1.5〜2.5 倍になる | 頂点処理が 1.5〜2 倍 | GLB を gltfpack（KMXTool の変換で使っている meshoptimizer の道具）に面を減らさず通す（`-noq` で量子化なし、並べ替えだけ）か、読み込み時に `SurfaceTool.OptimizeIndicesForCache` を通して測る。Nsight なら「頂点シェーダの起動回数」で直接分かる |
| **C. 空を毎フレーム描き直している** | ヘッドライト（平行光源）がカメラの子で毎フレーム向きが変わる。ProceduralSkyMaterial は平行光源の向き・色が変わると空のキューブマップを描き直して反射用に畳み直す。Unity の Procedural Skybox はヘッドライトを太陽にせず、反射プローブも固定 | 固定の手間 0.24 ms の一部（0.1〜0.2 ms） | ヘッドライトの `SkyMode = LightOnly` にする（1 行）。Visual Profiler に空の項目が毎フレーム出ていれば確定 |
| **D. 線の頂点が面と別** | Unity のメッシュは面と線が同じ頂点バッファを共有。GLB は線が別プリミティブで位置を重複して持つ。線分 251 万で GPU 約 0.37 ms | 0.1〜0.2 ms | `--lines=0` で測る（直線なら 1.0 ms 前後になるはず） |
| **E. Forward+ の頂点・断片シェーダが URP Lit より重い** | Godot のシーンシェーダは汎用（インスタンスのデータを SSBO から引く・法線の展開・多くの分岐）。CAD の見た目なら必要な処理は少ない | 不明 | Nsight のシェーダ別時間。手当ては、CAD 用の軽い spatial shader（平行光源 2 つのランバート＋一定の環境光）を自前で書く |
| **F. 専用パイプラインの用意が間に合わず、汎用（ubershader）で描いている** | 4.4 以降は専用のパイプラインができるまで分岐の多い汎用シェーダで描く | 通常は慣らし 3 秒で解消 | `RenderingServer.GetRenderingInfo(PIPELINE_COMPILATIONS_*)` が測定中に増えていないか |

Unity の「描いた三角形 231 万」が場面の 524 万より少ない理由は未解明（GPU Resident Drawer の分を数えていない可能性が高いが、GPU の時間には影響しない）。

B が当たっていれば、**本番の GLB を作る時に索引を並べ替える**だけで Godot の GPU がかなり縮む。KMXTool の変換（meshoptimizer）は既にこれをしているので、細かい GLB にも同じ道を通すだけ。
