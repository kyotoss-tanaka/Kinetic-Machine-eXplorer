# Godot のアプリの土台（Godot/App）

評価（Godot/Eval）とは別の場面。見え方は評価の M3 で決め打ちにしている。

| 項目 | 中身 |
|---|---|
| 描画 | Mobile・固定部をくっつける・小さい部品を描かない（画面の高さの 1%）・線は不透明の灰 0.15・ヘッドライトを空に入れない・索引の並べ替え |
| 可動部 | ユニットの動作モデルは部品のまま残す |
| カメラ | KMX の写し（KmxCamera） |
| 字体と fps | 日本語の字体を指定。fps の上限は 60 |

## 起動

project.godot の main_scene は評価のまま。アプリは場面を指して起動する。

```
Godot --path Godot res://App/AppScene.tscn -- --project=<プロジェクトの JSON> --glb-dir=<GLB のフォルダ> --hidden=<HiddenUnitInfo.json>
```

確かめ用の引数もある。

| 引数 | すること |
|---|---|
| `--check-hidden=<hidden_paths.txt>` | 外した物を Unity 版の一覧と比べ、違いを `app_hidden_check_<時刻>.txt` に書く |
| `--shot=1` | 画面を撮って閉じる |
| `--out=<フォルダ>` | 上の 2 つの書き出し先 |

## 非表示モデル

KMX と同じ決め方にしている。

- **読むファイル**：KMXTool が書き出す HiddenUnitInfo.json を読む。
  - 書き出すのは KMXTool の KmxHiddenUnitInfo で、プロジェクトの hideModelSetting に DuplicateFinder.HiddenForKmx の行を足した物。
- **当て方**：ParameterLoader.RenewHiddenObjs と、その後の SetActive(false) を写している。カバー（kind 1）は実行時には表示する。
- **DuplicateFinder は写さない**：KMXTool の持ち物なので、変わる時は KMXTool の側だけを直せばよいようにする。
- **プロジェクトの JSON だけでは足りない**：重なりの行はプロジェクトの JSON の hideModelSetting に無い。
  - 7603（機番 R8120）では、hideModelSetting が 33 行、重なりの行が 10 行（同じ組立 8 個と、ほか 2 個）。
  - 書き出した HiddenUnitInfo.json は 43 行になる。
- **使った HiddenUnitInfo.json**：7603 の書き出しは refine-URP の StreamingAssets/Datas/HiddenUnitInfo.json。
  - 確かめでは、その写しを CAD\Test\app\ に置いて使った。
- **確かめの結果**：この HiddenUnitInfo.json だけで、外した部品が 7,783 になった。
  - Unity 版の一覧（4,927 の経路）とも全部同じだった（足りない 0・余分 0）。
- **作業モデル**：KMX の CreateWork は、作業モデルの CAD モデルも隠す。7603 ではこれを足さなくても数が合ったので、写していない。
  - 7603 で有効な作業モデルは段ボール 1 つ。
- **隠し方**：見えなくするのではなく、場面から外す。

## 気を付けること

- **GltfState.GetSceneNode はメッシュのノードに使えない**：GenerateScene がノードを作り替えて元を消すので、手放した物を指して落ちる。
  - ノードは CadScene.SceneNode で引く。メッシュのノードは、親から名前で引いている。
- **評価と共通の物は Godot/Shared/CadScene.cs に置いた**：背景と光、線の材質、索引の並べ替え、ノードの引き方。

## 部品ごとに隠す・選ぶ（くっつけたメッシュの中）

- **部品の番号**：Merger が、くっつけたメッシュの頂点の CUSTOM0（float 1 つ）に入れる（`PartIds`）。
- **部品の状態**：1 枚のテクスチャに置く（`Shared/PartShader.cs`）。
  - 1 部品につき 1 画素で、R は隠す、G は選んだ。
  - 頂点のシェーダーが、部品の番号で状態を引く。
- **隠す**：頂点を 1 点に寄せて、面と線を潰す。
- **選んだ色**：KMX と同じ (1, 1/3, 0) で、不透明にする。面も線も替える。
- **（後で確かめる・田中さん 12/13）**：KMX は選んだ時「枠だけ色を変えている」ように見える（今の Godot 版は面ごと橙）。選択の作業（予定の最後）の時に、KMX のコードで、どの線（稜線・輪郭・アウトライン）を何色・どの太さに変え、面は変えないのかを確かめ、それに合わせる。上の「面も線も替える」もその時に見直す。
- **材質**：元の材質と同じ計算をするシェーダーに替える。
  - 本番の GLB の材質は、色・金属・粗さ・透けだけを使っている。
  - 透ける材質は、Godot が深度の前処理つきにする。
  - Godot が材質から作るシェーダーのコードは、C# から取れない。なので、その分だけを書いている。
  - これ以外の物を使う材質は替えず、警告を出す。
- **部品のまま描く物（可動部）**：選ぶと、面ごとに材質を選んだ色の物に替える。
- **見え方の確かめ**：評価の触る形で、最初の画面を比べた。
  - M3 だけの画面は、2 回とも画素まで同じだった。
  - 部品の番号を入れると、線の破線の画素が少し変わる（12,526 画素。面の上の線と面の、深度が同じ所の描く順による）。
  - それ以外は同じだった。
- **評価の切り替え**：評価では `--part-ids=1` で入れる（重さを比べるため）。

### 選び方（KMX の写し）

- **選ぶ**：Ctrl＋左クリックで選ぶ（MainProcess.MouseDownEvent）。
  - 当たりの形は、部品ごとのメッシュの外形の箱（CreateBoxCollider）。
  - 光線は 100 までで、当たった物を近い順に並べる。
  - 選んでいる物が当たった中にあれば、その次の物を選ぶ。選んでいる物をもう一度押すと、解除する。
  - 回転中心は、押した部品の位置にする。何にも当たらなければ原点にする。
- **解除**：Ctrl＋右クリック（5px 以内）。
- **F と Shift＋F**：F は選んだ部品へフォーカスする。Shift＋F は、選んだ部品を回転中心にする。
- **色を替える範囲**：押した部品を含む一番深い動作ユニットの下を、全部替える（CanvasMenuAssemblyScript.SelectObject）。動作ユニットが無ければ、押した部品だけを替える。
  - 動作ユニットは、今はプロジェクトの JSON から引いた動作モデルで代えている。
- **写していない物**：ユニットの操作（KssBaseScript.OnMouseDown）と床（Floor）は、まだ写していない。
- **確かめ用の引数**：`--test-click=x,y` は、その位置を Ctrl＋左クリックした形で始める。`--test-hide-at=x,y` は、その位置の部品を隠した形で始める。

## 引けなかった可動部（7603）

動くユニット 56 の内訳：

| 内訳 | 数 |
|---|---|
| 可動部として引けた | 41 |
| 非表示モデルの中にある | 11 |
| 引けない | 4 |

引けない 4 つは、どれも group の名前のノードが GLB に無い（model の名前のノードは 1 個ずつある）。名前の一覧は客先のデータなので、ここには書かない。

アプリは、引けなかった物と訳を `app_unmatched_<時刻>.txt` に書く。

### 訳（調べた結果）

- **GLB の作り方の問題ではない。** その group の名前のノードは、プレハブにも無い。
  - プレハブと GLB は全部の部品が組になる（座標の変換の試験で確かめた）。
  - GLB を作り直す必要は無い。
- **設定の group の名前が、今のモデルと合っていない。**
  - model のノードの本当の親は「…-01-1」の組立。設定の group は「…-00-1」になっている。
  - 子のモデルの group も同じようにずれている。
  - モデルが改版された後、設定が古い名前のまま残っている物とみられる。
- **4 つとも、プロジェクトでユニットが無効（enabled=false。品種ごとの上書きも無い）。**
  - KMXTool は、無効のユニットを KMX の UnitInfo.json に書き出さない（KmxUnitInfo の `unit.GetEnabled(mech.selectedKindId)`）。
  - そのため KMX には、この 4 つのユニットがそもそも無い。KMX でも動かない。
  - もし有効にしても、KMXTool の GetModelPath は「名前が model と同じ節で、パスに group + "/" を含む物」を探すので、パスが空になり、KMX では動作モデル無しになる。

### アプリの引き方と KMX の違い（直すこと）

今のアプリ（Eval の KmxMovable）は、プロジェクトの JSON から名前の組で引いている。KMX のコードの写しではなく、次の所が違う。

| 所 | KMX（KMXTool の書き出し＋ParameterLoader） | 今のアプリ |
|---|---|---|
| 無効のユニット | 書き出さない（KMX に無い） | 引く（今回の 4 つ） |
| group が空 | パスが空で、動作モデル無し | model の名前のノードが 1 個なら引く |
| group の当て方 | パスに group + "/" を含む（`*` 始まりは含むだけ）。深さ優先の最初の節 | group の名前のノードの下 |
| 引き方 | UnitInfo.json の path を `prefabObj.transform.Find(path)` | 名前で探す |

KMX と同じにするには、非表示モデル（HiddenUnitInfo.json）と同じように、KMXTool が書き出した UnitInfo.json を読み、path でノードを引く形にする。

- 7603 の UnitInfo.json は 58 ユニット。path が有る物 44、空の物 14（タイムチャートだけのロボット 2 を含む）。
- 直すかどうか、いつ直すかは計画で決める。可動部の動きは Core の動作の部分とつながるので、その時に合わせるのがよい。

## 部品の番号を入れた時の重さ（7603・M3・Mobile・--hud=0・5 回ずつ交互の中央値）

| | M3 | M3＋部品の番号 |
|---|---|---|
| fps 平均 | 1,119 | 1,150 |
| fps 1% low | 641 | 654 |
| CPU の描画 | 0.520 ms | 0.517 ms |
| GPU | 0.317 ms | 0.323 ms |
| 描画呼び出し | 396.4 | 396.4 |
| 描く三角形 | 2,025,638 | 2,025,657 |
| 最初に描けるまで | 4.51 秒 | 4.58 秒 |
| ビデオメモリ | 261 MB | 281 MB |

- **M3**：Shared に移した後も、前の M3（fps 約 1,110〜1,160・描画呼び出し 396・GPU 0.317 ms）と同じだった。
- **重さ**：部品の番号を入れても、fps と描画呼び出しは変わらない。
  - GPU は 0.006 ms 増える。
  - ビデオメモリは 20 MB 増える（頂点に float 1 つ）。
- **プロセスのメモリ**：プロセスの確保は 320 MB 多いが、使っている量（ワーキングセット）は 45 MB しか増えない。
  - C# のヒープと Godot のメモリは同じだった。
  - 組み立てに使った物を .NET が手放さずに持っているだけと見ている。
- **測る時の注意**：画面の数字を出したまま測ると、描画呼び出しが約 400 増える。比べる時は `--hud=0` で測る。

## 座標の変換（Core ↔ Godot）

Core（Unity と同じ左手系）と Godot の間の座標の変換は、`Godot/Bridge/` の 1 か所だけで行います。

- 位置・向き: (x, y, z) → (x, y, −z)。回転: (x, y, z, w) → (−x, −y, z, w)。大きさ（スケール）は変えない。
- GLB の変換（prefab2glb）と同じ決まりなので、Godot の座標は GLB の座標と同じになる。
- `UnityCoords.cs` は Godot に頼らない数の計算だけ。Unity 側の型は Core の Vec3／Quat（Kmx.Core.Math3D）。
  - Core の取り込み（refine-URP 82df0ff）の時に、System.Numerics から差し替えた。替えたのは、ファイルの頭の型の別名 2 つと、成分の出し入れの小さな関数 4 つだけ。
  - 試験の答えは、Core に頼らずに確かめるため、System.Numerics で計算する。Bridge に渡す所だけ Core の型に詰め替える。Core の Quat × Vec3 で回してから直すのと、直してから回すのが同じことも確かめる。
- `GodotCoords.cs` は Godot の Vector3／Quaternion／Transform3D の拡張メソッド。KmxCamera と CadScene の太陽の向きは、ここを通すようにした。

### 試験（CoreTests/Bridge/）

- `UnityCoordsTests`: 行って戻ると元に戻る、回してから変換＝変換してから回す、親子の重ね、Unity の前（+Z）が Godot の前（−Z）になる、など。
- `PrefabVsGlbTests`: Unity のプレハブ（YAML）の全部品のワールドの位置と回転を、この変換で Godot の座標にしたものが、GLB の部品と合うかを確かめる。
  - 客先データは試験のファイルに入れない。データの場所は環境変数 `KMX_TEST_WORK_DIR`（作業フォルダ。下の `Prefab/` と `CAD/Test/glb_full/` を読む）で渡す。無い時は何もせずに通る。
  - `KMX_TEST_VERBOSE=1` で、ずれの大きい部品や組にできない部品の名前を画面に出す（手元で見るだけ）。
- 7603 の結果: プレハブ 8 個・36,090 部品が全部組になり、位置の差の最大 0.0000 mm、回転の差の最大 0.0000°。
- 気を付けること:
  - Unity は長い名前を `"…"` で書いて途中で折り返す。YAML の決まりのとおり、折り返しは空白 1 つにつなぐ。
  - 回転の差を float の acos で出すと、1 の近くで 0.04° ほど狂う。double で、差の長さから出す。

## 床（Floor）

KMX の写しで足した（`Godot/App/Floor.cs`）。

- **形と置き方**: Scenes/Simuration.unity の Floor と同じにした。
  - 1×1×1 の箱を、位置 (0, −0.5, 0)・大きさ (1000, 1, 1000) に置く。上の面が y = 0 で、1 km 四方になる。
  - Unity と Godot で y は同じで、床は z について対称なので、値はそのまま使える。
- **材質**: FloorMaterial.mat（URP Lit）と同じにした。白、金属 0、なめらかさ 0.5（Godot の粗さ 0.5）、不透明、裏は描かない。
- **カメラが床より下の時は描かない**（FloorAutoHide の写し）。
  - 床の上の面との差が 0.02 を超えたら切り替える（ちらつかないように）。
  - 描かない間も、当たりは残る。
- **押した時**（MainProcess.MouseDownEvent の写し）:
  - 床の当たり（大きさ 1 の箱）も、部品と同じ近い順の並びに入る。
  - 床を押した時は、回転中心を y = 0 の面の押した所にする。
  - Ctrl の時は選択を解除する（床の ObjectDeleteScript の OnMouseDown は何もせず、ProcessObjectSelect(null) だけが効く）。
- **床は Model の外に置く**: くっつけない・部品の番号を付けない・非表示モデルで外さない・小さい部品の扱いにしない。
- **後で足す物**: 床の ObjectDeleteScript・FieldScript（ワークが当たる・ワークを消す）は、ワークを動かす所（Core の動作）と一緒に足す。
- **7603 で確かめた**:
  - 床を Ctrl＋クリックした形で、床に当たり、選択が無くなることを確かめた。
  - 床の色は、Unity の画面 (175, 190, 209) に対して Godot (185, 193, 206)。少し明るく、青みが少ない。空の光だけで照らしている違いとみられる。

## Core の試験：揺動機構（SwingSolver）

`CoreTests/Mechanisms/` に置いた。

- **手で解ける形**: アームの半径 0.1 m、ロッド 0.2 m、回る軸 Z。部位の座標はワールドと同じ向き。
  - アームが 90° 回るストロークで θ = 90°、本体の角度は atan(1/3)。
  - 縮める側では、折り返し（θ ≈ −63.4°）の手前で解く。同じロッドの長さで −90° と −36.87° の 2 つの組み方があり、0 から続けて縮めて届く −36.87° になる。
  - どのストロークでもロッドの長さ（A→J）が L + s。届く範囲なら試しは合格し、届かない時は不合格。
  - ChooseAxis が Z を選ぶ。全体を回しても、角度は同じ。
- **Unity の答えと比べる**: Unity の SwingTestRecord が書き出す `swing_<ユニット>.json` を読み（`SwingRecord`）、同じ入力で解き直して比べる。
  - 比べる物: 軸・軸の名前・合格・thLo／thHi・maxDev・radial、11 の刻みの θ・本体の角度・連結点・解けたか。
  - 許し: 角度 1e-4°（Solve の float の計算で、範囲の終わりのアーム角が Mono と .NET で 3e-5° ほど違う）、maxDev 0.01µm、そのほかの長さ 1µm。
  - 置き場は、座標の試験と同じ環境変数 `KMX_TEST_WORK_DIR`（作業フォルダ）の下の `CAD/Test/swing_*.json`。無い時は飛ばす。客先の機械の寸法なので、数字は試験のファイルに写さない。
  - 初めは本体の角度を acos で出していたので、ほぼ 0° の所の float の刻み（0.02°）で maxDev が 0.1mm 近くまで揺れ、Unity と .NET で値が合わなかった。
    Core の直し（Vec3.Angle・SignedAngle を atan2 と倍精度に。refine-URP f314d02）で同じ値になったので、maxDev も厳しく比べる。
- **7603 の結果**（シート上側ストッパー、1 ファイル。f314d02 の後の Unity で書き出し直した物）: 回る軸（ワールド Z）・軸の名前・合格・角度の範囲・maxDev・11 の刻みが、上の許しで全部一致した。
  - 直す前の答えは `CAD/Test/swing_before_atan2/` にある（その時の maxDev は Unity 5.1µm・.NET 84.7µm で、合わなかった）。
- **読む形の試験**: 書き出しと同じ形で手の形の答えを書き、読んで比べると違いが 0 になる。答えをずらすと違いとして出る。

## Core の試験：ピストンクランク機構（PistonCrankSolver）

`CoreTests/Mechanisms/` に置いた。解く物は Core の PistonCrankSolver（refine-URP 822349f で Unity の ExMechPistonCrankInfo から移った。回る軸の決め方は揺動と共通の AxisSearch）。
Core に入る前に、Unity の写し（`PistonCrankUnityCopy.cs`）で手の形の試験を先に作っておき、Core が入った時に向け替えて写しを消した。

- **手の形**（`PistonCrankTests.cs`）: クランクの長さ 0.05 m、コンロッド 0.2 m、ロッドは +X へ動く、回る軸 Z。初めのクランクは真上。
  - クランク角 −60°・−30°・30°・45° になるストロークを、倍精度で手の式から出し、角度・連結ピンの位置・コンロッドの角度・長さを確かめる。
  - 届く範囲は死点まで（外の死点 θ = −90°、内の死点 θ = +90°）。外へ出ると「届かない」で不合格。
  - 外の死点の手前まで引くと、2 つの解が近い（NearDead）。
  - 全体を回しても角度は同じ。
  - 7 つとも、写しの時と同じく Core で通った。
- **Unity の答えと比べる**（`PistonCrankRecordTests.cs`・`PistonRecord.cs`）: Unity の PistonTestRecord が書き出す `piston_<ユニット>.json` を読み、同じ入力で解き直して比べる。揺動と同じ形・同じ許し。
  - 比べる物: 軸・軸の名前・合格・thLo／thHi・maxDev・radial・minHalf・minGap・minGapAt・コンロッドの長さ・クランク半径、11 の刻みの θ・コンロッドの角度・連結点・ロッドの先・解けたか。
  - ログ: Core が作る行（回る軸の試し・知らせ・警告）が Unity のログの全部にあるか、1 行の中ほど（軸・範囲・長さ）が同じか、コンロッドが短すぎる警告のあるなし。頭と終わり（機構の名前・ユニット・OK/NG）と部品の名前の行は Unity 側で作るので見ない。
  - 置き場は `KMX_TEST_WORK_DIR` の下の `CAD/Test/piston_*.json`。無い時は飛ばす。
- **7603 の結果**（ジョーゴ 4 ユニット、822349f の Unity で書き出し直した物）: 4 ファイル・44 の刻みが、上の許しで全部一致し、ログの違いも 0。揺動（swing_*.json、書き出し直した物）も違い 0 のまま。
- **読む形の試験**: 書き出しと同じ形で手の形の答えを書き、読んで比べると違いが 0 になる。答えをずらすと違いとして出る。

## Core の試験：並行リンク機構（ParallelLinkSolver）

`CoreTests/Mechanisms/` に置いた。解く物は Core の ParallelLinkSolver（refine-URP 73fdce7 で Unity の ExMechParallelLinkInfo から、動きを変えずに移った）。7603 ではシート吸引L が並行リンク機構。
Core に入る前は、Unity の写し（`ParallelLinkUnityCopy.cs`）で手の形の試験を先に作っておき、Core が入った時に向け替えて写しを消した。

- **試験用の親子**（`TestParallelLinkRig.cs`）: ParallelLinkSolver は計算の途中で部品の位置・姿勢を読み書きするので、その口（IParallelLinkRig）を Godot に頼らない形で作った。Unity では ExMechParallelLinkInfo の中の Rig（Transform）。
  - 各スロット（−1＝主軸、0〜5＝アーム1・アーム2・リンク1・アーム3・プレート・リンク2）に root とモデル。回転中心の指定が無ければ root＝モデル、有ればモデルは root の子。
  - root の親は動かないか、ほかのスロットのモデル（ParentSlot）。点（Pt.P0 など）は、Unity の Initialize と同じ所に、同じモデルの子として置く。
  - 拡大・縮小は持たない。主軸の軸をスロットのローカルに直す所（MainAxisIn）は回転だけで直す（拡大が一様なら Unity と同じ向き）。
  - Godot の側で Node3D で作るのは、可動部を動かす時にする。
- **手の形**（`ParallelLinkTests.cs`・`ParallelLink.cs`）: 主軸のクランク 0.05 m、アーム2 の回転中心まで 0.2 m の平行四辺形、回る軸 Z。ダブルは、2 段目も平行四辺形（軸の向きに 0.02 m ずらした）。写しの時と同じ試験が Core で通った（SolvePlate だけの試験は、Core では中の物になったので、機構を通す試験に替えた）。
  - LinkSim：主軸を ±150° まで 1° ずつ回すと、アーム2 は主軸と同じ角度、アーム1 とプレートは回らない。連結点のずれは 10µm 未満。4 点が一直線になる φ = ±90° も平行四辺形のまま越える。
    一直線の所の 2° 以内は、2 つの解が重なる（√ の形）ので float の誤差が 0.03° ほどに広がる。そこだけ許しを 0.1° にした。
  - 表：±85° の間は、刻まずに跳んでも平行四辺形のまま。アーム1・2・3・プレートの角度と、リンク1・リンク2 の連結点（アームに付いた点とアーム2・プレートに付いた点）が合う。
  - **表は一直線の所で、+90° の側だけ反対の組み方に入る**（直していない）。
    - −90° の側は平行四辺形のまま（−179.5° でアーム2 −179.5°）。
    - +90° の側は、90.5° でアーム2 89.7°、179.5° で 28.5° に戻る。リンクは外れない。写しの時と Core で同じ答え。
    - 表は 0.5° ずつ「前回の連結点に近い方」で作るので、2 つの解が重なる所を越えた後の選び方が float で決まる。LinkSim（前の 2 刻みから延ばした予測に近い方。AngleBranch）は両側とも越える。
    - この答えは試験の出力に並べて残した。
    - 12/12 田中さんの判断：「物理的にまわらないので、いったん今のままで大丈夫です」。直さない。7603 のシート吸引L は 30° 付近で一直線を通るが平行四辺形のまま通り（プレートが 0.3〜0.5° ふらつくだけ）、反対の組み方に入るのは −150° より先で、可動範囲 0〜95° の外。試験は今の動きを並べて残し、リンクが外れないことだけを見る（直す前提の試験にはしない）。
  - 平行四辺形でない四節（±60°）：ロッドとアーム2 の長さが保たれ、LinkSim と表のアーム2 の角度が 0.01° 以内で同じ。
  - ダブルで 2 段目も平行四辺形でない形（リンク2 が軸の向きにずれている）：リンク2 が外れず、ロッド3 の立体の長さが保たれ、プレートの角度が余弦定理の 2 つの解の一方と 0.001° 以内で合う。
  - 全体を回しても角度は同じ。
  - 部品の角度の読み取りは、倍精度の atan2 で出す。ParallelLinkSolver.SignedAngleAbout は float の ToAngleAxis（acos）で、0° 近くで 0.003° ほど狂うので、試験の読み取りには使わない。
- **Unity の答えと比べる**（`ParallelLinkRecordTests.cs`・`ParallelRecord.cs`）: Unity の ParallelLinkTestRecord が書き出す `parallel_<ユニット>.json` の入力（各スロットの root とモデルのワールドの姿勢・ローカルの姿勢・親の姿勢）から試験用の親子を組み、Unity の Initialize と同じ順に、解く準備・可動範囲の試し・回る軸の診断・書き出しの角度で置くを呼んで比べる。
  - 比べる物：方式・linkN/U/V・linkR・ロッドの面の中の長さ・initJ2・initDir1/3・dirs・offsets、角度ごとの表（721。連結点とプレートの角度）、34 の主軸の角度ごとの 6 スロットの root の位置・向きと dev1・dev2・解けたか、ログ（Core が作る行が Unity のログにあるか、1 行の中ほど）。
  - 許し：長さ 1µm。角度は 1e-3°（揺動・ピストンの 1e-4° より広い）。並行リンク機構は Transform を通して読み書きするので、Unity の Transform の float の計算（行列）と試験の親子（クォータニオン）の丸めの違い（位置で 0.1µm ほど）が、表のプレートの角度で 0.0006° まで出るため。
  - 一直線の近く（四節の 2 つの解の間の角度の半分が 10° 未満。ピストンクランクの死点と同じ。今の位置から倍精度で出す）では、その丸めの違いが √ の形で広がるので、角度 0.02°・長さ 10µm まで許し、違いは出力に並べる（合否に入れない）。7603 では 44 か所、最大は表のプレートの角度 0.018°・連結点 8.8µm（一直線から 0.1° の所）。
  - ログ：.NET は 0 に丸まる負の数を "-0.00" と書くので "0.00" に直す。最大が 0.00 の時の「どの角度で最大か」（「0.00mm（86°）」の角度）は丸めの差で決まるので伏せる。
  - **リンクなどの親**：書き出しの parentSlots（スロットごとの root の親。−2＝主軸、−1＝親なし。7603 に戻した後の 22:15 の書き出しから）を使う。7603 は [-1,-1,1,-1,-1,4]（リンク1 の親＝アーム2、リンク2 の親＝プレート）。parentSlots の無い移す前の答えだけ、答えの角度ごとの向きから推す（リンクの向き ÷ 候補の向きが、どの角度でも初めと 0.001° 以内で同じ候補）。新しい書き出しでは、推した親と parentSlots が同じことも試験で確かめている。
  - **7603 の結果**（シート吸引L、73fdce7 の Unity の答え。22:15 の出し直しでも同じ）：一直線の近く以外は全部、上の許しで一致。ログの違いも 0。
  - **移す前の答え**（`CAD/Test/parallel_before_core`）との比べは参考として出力に並べるだけ。一直線の近くで、表のプレートの角度が最大 0.33°（31°）・0.17°（−149°）違う。
- **読む所**：揺動・ピストンと同じく `TestRecords.Find` で、CAD/Test の直下と `d974_before_core` を別々の試験として読む。

## Core の試験：スライダークランク・レバー・ゼネバ機構（SliderCrankSolver・LeverSolver・GenevaSolver）

`CoreTests/Mechanisms/` と `CoreTests/Frames/` に置いた。解く物は Core の SliderCrankSolver・LeverSolver・GenevaSolver（refine-URP b27a393 で Unity から、動きを変えずに移った）。部品は Core の IFrame（Transform と同じ名前・意味）で渡す。
Core に入る前は Transform に頼らない計算だけの写し（`ExMechUnityCopy.cs`）で手の形の試験を作っておき、Core が入った時に向け替えて写しを消した。7603 には無く、D974 の答えで比べる。

- **試験用の IFrame**（`CoreTests/Frames/TestFrame.cs`）: Godot・Unity に頼らない IFrame の作り。Unity の Transform と同じ決まり。
  - ローカルに位置・姿勢・大きさを持ち、ワールドは親をたどって出す。TransformPoint は大きさも掛け、TransformDirection は回転だけ、TransformVector は回転と大きさ。
  - parent を入れる時はワールドの位置・姿勢を保つ。子は付けた順に並ぶ（Unity の foreach (Transform c in t) と同じ）。
  - 自分か自分の下を親にしようとした時は何も変えない（Unity は警告を出して親を変えない）。KMX の読み込みは RoboTimeChart のユニットで入れ物を自分の親にしようとするので、Godot の NodeFrame が子を外してから失敗していた（7603 のアプリで「Can't add child … to itself」）。NodeFrame・TestFrame とも先に確かめて何もしない（FrameSpec の決まり「自分か自分の下を親にしても何も変わらない」）。
  - オイラー角は読むたびに姿勢から出す（Core の Quat.eulerAngles。Z→X→Y・0〜360°）。
  - 決まりの試験（`FrameSpec.cs`）は、枠を作る関数を受ける形にした。後で Godot の Node3D で IFrame を作った時も、同じ試験を掛けられる。
- **Unity のオイラー角と Core の eulerAngles**（`TestFrameTests.cs`）: D974 の書き出しの姿勢（約 4000）で、Unity の localEulerAngles と、localRot から Core で出した値を比べた。
  - X が ±90° のごく近く（sinX＝0.9999995、X＝89.94°）の 1 つ（2 回出る）だけ違う。Unity は Z を 0 にして Y を 2·atan2(q.y, q.w) にする。Core はふつうの式のまま（Y と Z に分ける）。Unity の値はその分の姿勢の差がある（0.09° ほど）。
  - −0.0001° より小さい負の値は、Unity はそのまま返す（最大 1.55e-5°）。Core は 360 近くにする。回転としては同じ。
  - それ以外は 0.001° 以内で同じ。書いた値を覚えて返す様子は無かった（姿勢から出した値と同じ）。
  - 違う 1 つは、D974 のスライダークランクの 1 ユニット（入力の時にもう親が計算の空間・ガイドの空間に付け替わっていた物）のコンロッドの入力の姿勢。機構の答えには出なかった（下の比べで違い 0）。
- **手の形**（`ExMechTests.cs`）: 部品を TestFrame で組み、基の初期化（ExMechInfo.Initialize。ガイドの空間・moveDir・pntAOffset・sliderOffset・armL）を Unity と同じ式で通してから、Core の解き方を呼ぶ。
  - スライダークランクの逆解（クランク 0.05 m・コンロッド 0.2 m・線の高さ 0.01 m）：2 つの解の一方がクランク角。どちらの解もコンロッドの長さ。選ぶのは大きい方の角度。届かない時は解なし。
  - スライダークランクを丸ごと：クランクを回すと、スライダーはガイドの上の手の式の所、コンロッドの root はクランクのピン、コンロッドの先（一番遠い点）はスライダーのピン。nowAngle.z は −φ（今の動き：クランク角と逆の向き）。
  - exModeChange：スライダーを動かすとクランクを逆解で回し、コンロッドの長さが保たれる。届かない時は solveOk＝false で、クランクは動かさない。
  - **コンロッドの長さの向き**（今の動きを答えにした。直していない）：ローカルの +Y・±Z の時は正しく置ける。+X の時は反対向き（先が 2l ずれる）、−X・−Y の時は 90° 回った向き（√2·l ずれる）。
    - Initialize の rodDir は「armM（成分の絶対値の最大）＝ conAB.x か conAB.y か」で選ぶので、負の成分は z の枝に落ちる。
    - X の時は rodDir を A→B の向きのまま選び、Renew は FromToRotation(rodDir, A−B) で B→A に向けるので反対になる。
    - D974 の書き出しのコンロッドは +Y・+Z で、この所には当たっていない。
  - レバー：カムフォロアは主軸と一緒に回り、スライダーは X の成分の差だけ動く。
  - ゼネバ：送られる側とピンは、回転中心から見たピンの向きの角度だけ回る（手の atan2 と同じ）。
  - 角度の正規化：NormalizeRad は説明（−π ＜ a ≦ π）と違い、π を −π にする（今の動き）。
- **Unity の答えと比べる**（`ExMechRig.cs`・`ExMechRecordTests.cs`・`ExMechRecord.cs`）: 書き出しの入力から部品の親子を TestFrame で組み直し、Unity と同じ順で丸ごと通す。
  - 順番：基の初期化 → 解き方の Initialize → 診断 → 書き出しの値ごとに置く → 戻す。取っておき・戻しは Unity と同じく、動かす root と主軸のモデルを localPosition・localEulerAngles で戻し、機構の値を戻す。
  - 親：スロットの parentSlot（無ければ名前）。親がスロットでない物（ユニット・「(ExMech)」など）は、子のワールドとローカルの姿勢と parentRot から親の枠を立てる。大きさは 1（書き出しの子のワールドとローカルの距離が同じだった）。同じ親を 2 つの子から立てた時の食い違いは 0.24µm 以下。
  - モデルの子：書き出しの children。children の無い移す前の答えは、機構の値の pntFarObject を子 1 つとして入れる。
  - ガイドの向き（guideDir）だけはメッシュの大きさから出すので、書き出しの値を使う。
  - 比べる物：初期化の後の機構の値（"型.名前" が同じ物。数・向き・姿勢・真偽、枠はワールドの位置・姿勢）、値ごとの解けたか・nowPos・nowAngle・スロットの root とモデルの位置・姿勢・機構の値、ログ（1 行が同じか、Core の出した行がログにあるか）。
  - 許し（並行リンクと同じ考え方）：長さ 1µm、角度 1e-3°。オイラー角の値（nowAngle・initDirvenAng など）は 360 の巻き戻しを同じとみなす（Unity の −5e-14 と Core の 360）。ログは "-0.00" を "0.00" にし、ずれが 0.00 の時の場所は伏せる。
  - **D974 の結果（b27a393 の時）**：Core に移した後の答え（11）も、移す前の答え（`d974_before_core` の 11。参考）も、全部違い 0・ログの違い 0。位置の差は最大 0.0005mm。
  - その 1 ユニットは、田中さんの判断で refine-URP の Core で直した（12/12。下の「Core の直し」）。
- **Core の直し（refine-URP d5948c1・ca8ec61・40bd1ce を取り込んだ。12/12）**:
  - スライダークランク（d5948c1）：コンロッドとスライダーの接続部（B）を、スライダーに回転中心があればその原点から決める（Parts.sliderPivot。試験では slider スロットの root がモデルでない時。Unity の sliderAxis.pivot != null と同じと unity-コーダ君に確かめた）。コンロッドはクランクの軸のまわりにだけ回し、動きに rodDir を使わない。
    手の形の「コンロッドの長さの向き」は、±X・±Y・±Z のどれでも先がスライダーのピンに合う形に変えた（前は +X・−X・−Y で合わなかった）。rodDir は長さの向きのまま（符号も）。
  - ゼネバ（ca8ec61）：診断は動作表の可動範囲で測る（Diagnose に rangeValues・rangeSource・initValue。initValue は主軸の初めの角度。Unity と同じく SignedAngleAbout）。動きは同じ。
  - オイラー角（40bd1ce）：Quat.eulerAngles は |sinX| ≥ 0.999998 で Unity と同じロックの式（Y＝2·atan2(q.y, q.w)・Z＝0）。D974 の姿勢は全部 0.001° 以内で同じになったので、オイラー角の比べは参考の扱いをやめて全部を見る。
  - **直した Core の答え（22:50）**：田中さんが D974 の設定を変えた後（スライダークランクの 1 ユニットのコンロッドとスライダーに回転中心を入れ、その写しのユニットを消した）に、直した Core で書き出した物。CAD/Test 直下の 10（スライダークランク 5・レバー 4・ゼネバ 1）が、全部違い 0・ログの違い 0（位置の差は最大 0.0004mm）。回転中心を入れたユニットも合う（sliderPivot の見方が Unity と同じ）。
    - 移す前の答え（`d974_before_core`。参考）とは、スライダークランク 5 とゼネバ 1 が違う（rodDir・ログの行・回転中心を入れたユニット。診断が可動範囲で測る形）。レバー 4 は違い 0。
    - 写しのユニットの答えは、田中さんの指示で直下・`d974_before_core` とも消した（12/12）。ストロークで入れる（exModeChange）書き出しはそれだけだったので、ストロークの形（届かない時を含む）は手の形の試験だけで見ている。
- **書き出しの形**（`ExMechRecord`。Unity の ExMechTestRecord、refine-URP b27a393。読むだけ）: スロット（main・guide・pntA・slider・axis0〜）の root とモデルの姿勢・parentSlot・children（モデルのすぐ下の子の名前・ローカルの位置・姿勢）、workSpace、機構の値（"型.名前" ごと。初期化の前と後）、入力の値ごとに置いた様子、ログ。
  - 形の試験（機構の名前・スロットの並び・入力の値の並び・機構の値の名前が全部の値で同じ）も残した。入力の値の並びは、範囲の大きさの 1e-6 の割合まで同じとみなす。
  - D974：スライダークランク 5（どれも角度）、レバー 4、ゼネバ 1。

## 試験の数字の置き場（CAD/Test と、その下のフォルダ）

揺動・ピストンの比べる試験は `TestRecords.Find` で探す。CAD/Test の直下と、下のフォルダを名前で指定した物（今は `d974_before_core`。D974 で取る答えの置き場）を、別々の試験（InlineData）として読む。
下のフォルダは名前で指定した時だけ読む。前の答えを残した `swing_before_atan2` は今の Core とは合わないので、指定しない。

## 可動部を KMX と同じに引く準備（UnitInfo.json と Transform.Find の写し）

アプリ（Godot/App）の可動部は、KMX と同じに UnitInfo.json の path で引く（`App/UnitModels.cs`。起動の引数は `--units=UnitInfo.json`。前の `--project` はアプリでは使わない）。評価の KmxMovable は評価専用として残す。

- **`Godot/Shared/KmxTransformFind.cs`**: KMX の `prefabObj.transform.Find(path)` の写し。Godot に頼らないので、CoreTests でも試す。
  - path の頭から 1 つずつ、子の中から名前が同じ物を探して下りる。一番上は、KMX の prefabObj（PrefabObjects）の子＝プレハブ（GLB の場面の根）。
  - 同じ名前の兄弟がある時は、並びの順に試し、最後まで当たった最初の物を返す。Unity の Transform.Find の決まりとして覚えている物で、Unity のソースでは確かめていない。
  - 7603 では、同じ名前の兄弟を通る path は 0 なので、この決まりは答えに効かない。
- **試験（`CoreTests/App/UnitInfoFindTests.cs`）**: 作った木で決まりを確かめる。作業フォルダ（`KMX_TEST_WORK_DIR`）があれば、`CAD/Test/app/UnitInfo.json` と `glb_full` で引き、今の引き方と比べる。

### 7603 の結果

- **UnitInfo のユニット 58**:
  - path が有る 44：全部引けた。同じ名前の兄弟を通る物は 0。
  - path が空 14：KMX でも動作モデル無し（タイムチャートのロボットは見えない物を作る）。内訳は次のとおり。
    - モデルの指定なし 8（本体部・スイッチなど）
    - group が空 2（KMXTool はパスを作らない）
    - group を含むパスに model が無い 2
    - タイムチャートのロボット 2
  - 子のモデル（ユニット以外）の path 34：全部引けた。
- **今の引き方（Eval の KmxMovable）との違い**: 前に挙げた 3 つが全部あり、KMX の写しにすると無くなる。違うノードを引く物は 0。
  1. 無効のユニット：プロジェクトのユニット 97 のうち、UnitInfo に無い 49 は全部無効だった。今はそのうち 35 を引いている（センサーの確認・兼用軸など）。
  2. group が空：今は 2 つ（箱起こし・ジョーゴ(オプション)）を引いている。KMX では動作モデル無し。
  3. group の当て方：`*` で始まる group（パスに含むだけ）を、今の引き方は当てられない。1 つ（シート吸引W吸引）が、KMX では引けて、今は引けない。
- **アプリの引き方**:
  - GLB ごとに、非表示モデルで外す前に、glTF のノードの木の上で引く（外すノードの中にも path があるため）。
  - 非表示から外すのは動作モデルだけ（KMX の hiddenObjs.Remove(moveObject)）。
  - 動作モデルと、動作モデルがあるユニットの子のモデル（KMX の childrenObject。ユニットと一緒に動く）を部品のまま残し、ほかは固定部としてくっつける。
  - 引けなかった物（path があるのに GLB に無い動作モデル・子のモデル）は `app_unmatched_<時刻>.txt` に書く。7603 は 0。
- **アプリの起動の記録（7603。前＝afd2797 の引き方、後＝UnitInfo。同じ最初の視点・画面の数字なし・1 回ずつ）**:

| | 前 | 後 |
|---|---|---|
| 可動部 | 41（ほかに非表示モデルの中 11） | 44（非表示モデルの中 0）・一緒に動く子のモデル 33 |
| くっつけた部品 → 塊 | 5,597 → 327 | 5,738 → 328 |
| 描画呼び出し | 923 | 912 |
| 描く三角形 | 5,906,264 | 5,890,695 |
| 読み込み | 5.5 秒 | 5.3 秒 |
| 非表示の確かめ | 4,927 全部同じ | 4,927 全部同じ |

  - 無効のユニットなどが固定部に回り、くっつける部品が 141 増えた。描画呼び出しは 11 減った。読み込みの差は 1 回ずつなので、ばらつきの内。
  - 子のモデルの path は 34 本あり、場面に残った物は重なりを除いて 33。
  - 評価の数（描画呼び出し 396）は、カメラを回した時の平均なので、アプリの最初の視点の数とは比べられない。
- **同じ名前の兄弟の決まりは、Unity のソースで確かめていない**（覚えている決まりで書いた）。確かめるかどうかは計画で決める。

## 機構をつなぐ（ユニットの入れ物・拡張機構の親子・並行リンク）

- **起動の引数**：`--datas=<フォルダ>`（KMX の StreamingAssets/Datas と同じ物）。中の UnitInfo.json・HiddenUnitInfo.json・ExMechInfo.json・ActionInfo.json・ChuckUnitInfo.json を読む。`--units`・`--hidden` はファイルを個別に指す時の上書き。
- **設定の型は Core の物（`Kmx.Core.Settings`。refine-URP 6332cdf）**：ExMechSetting<TNode>・ExMechModel・ExMechChildren・UnitActionSetting・UnitAction。仮の写し（KmxSettings.cs）は消した。読むのは `Godot/Shared/SettingsFiles.cs`（System.Text.Json の既定）。ノードの型 TNode は IFrame（組む所は CoreTests の TestFrame でも動くため。Godot では NodeFrame）で、KMX と同じく設定の欄の gameObject に結ぶ。移す時に 7603 の ActionInfo.json（35 個・動作 75 行）・ExMechInfo.json（6 個）を写しと Core の型の両方で読み、どの欄も同じだった。
- **動作表の計算は Core の物（`Kmx.Core.Motion.ActionTable`。refine-URP 05f6da5）**：7603 に動作表のユニットが無いので、手で作った表で確かめる（`CoreTests/Motion/ActionTableTests.cs`。点の並べ替え・点の間の直線・同じ時刻の点・端の外・探す位置を戻す時・倍率・オフセット・向き・サイクル・表示の単位・空の表）。アプリでは、動作の Core（MotionInternal）が来た時に動作表のユニットもつなぐ。
  - 写した元：refine-URP `Assets/Scripts/Common/AppParameter.cs`（refine-URP 5e9ab01 の時の中身。このファイルの最後の変更は cca044f）。
  - Core に移るまでの仮の写し。動作の ②（MotionInternal を Core へ移す時）にこれらの型が Core に出る（JSON の名前と形は同じ）。出たら写しを消して Core に向ける。
  - 動作（内部）の移す前の答え（motion_internal_*.json。refine-URP 3c4fee3 の MotionInternal.WriteTestRecord）は、今は読みと形だけ確かめる（`CoreTests/Motion/MotionInternalRecord.cs`・`MotionInternalRecordTests.cs`。RenewMoveDir の値・曲線・1 サイクルの位置と区間・可動範囲の数が揃っているか）。7603_before_core の 32 個は形の違い 0。② で計算が Core に来たら、同じ入力で計算した物と比べる（`MotionInternalRecordTests.CompareComputed`）。
    - 比べ方：curves は ok=true の物だけ値を比べ、ok=false の物は「同じ入力で Godot でも false になる」ことだけを確かめる。curves は各動作を初めの位置から動かした形で作るので、戻りの動作は動く量が 0 になり SimChain が false を返す（7603 の 29 個はどれもこれ。cycle は 32 個とも作れている）。戻りの動作の動きは cycle.values（1 ms ごと）で比べる。
- **ユニットの入れ物と拡張機構の親子（`Godot/Shared/KmxUnitBuild.cs`）**：KMX と同じ順で組む（refine-URP 5e9ab01 の時の ParameterLoader.CreateUnitObject・読み込みの輪・AxisMotionBase.PreModelRestruct・SetExMechSetting・ExMechScript.SetParameter・ApplyPivot の写し）。
  - エンジン側で部品を組む所なので Godot 側に置く。ただ IFrame の上で組んでいるので、将来 Core に寄せる余地がある。
  - 写していない所（チャックの子の親子・スイッチ／シグナルタワーの位置の足し・リニア・Organize Units）は、使っていればログ（`[KMX] 組み方:`）に出す。7603 で出るかを見て、写すかを相談する。
  - **腕に付ける部品（`Godot/Shared/ExMechLooseParts.cs`）**：KMX の ExMechLooseParts の写し（refine-URP 5e9ab01）。KMX と同じく SetExMechSetting の初め（主軸のピボットの前）に計画を作り、終わり（子のユニットを動作端へ移した後）に付け替える。
    - メッシュの箱は呼ぶ側が渡す（`KmxUnitBuild.MeshBounds`）。アプリでは MeshInstance3D の Mesh の AABB を Unity の座標に直した物（鏡写しなので軸に沿ったまま）。渡さない時は付け替えない（ログに出す）。
    - KMX の面の接し方の関数（Surfaces・Contact・ClosestOnTriangle）は Make から呼ばれていないので写していない。
    - 非表示の部品：KMX は非表示を無効にするだけなので、腕に付ける部品の数え方にも入り、付け替えもされる。アプリも合わせて、非表示は GLB を読む時に印を付けるだけにし（`HiddenModels.Mark`）、ユニットの入れ物・拡張機構の親子（付け替えも）を組んだ後で場面から外す（`RemovePending`。今の親子で外側から外すので、付け替えで外の物の下から出た物は残り、外す物の下に入った物は一緒に外れる。KMX の無効と同じ）。外した数は印を付けた時に数えるので、前と同じ数になる。非表示で外れた機構は動かさない。
    - 名前：文（点の数・付けなかった物）と書き出しの部品・付け先の名前は、glTF の元の名前（KMX の GameObject の名前）で出す（`KmxUnitBuild.NameOf`。Godot はノードの名前の一部の字を直すため）。アプリが作った枠（入れ物・ピボットなど）は頼んだ名前を元の名前として取っておく。path も同じ名前で出す。
    - 答えとの比べ：Unity の書き出し（loose_ユニット名.json。unity-コーダ君）を `--check-loose=フォルダ` で渡すと、写しの結果を同じ形で `loose/` に書き、違いを app_loose_check_<時刻>.txt に書く（`Godot/Shared/LooseRecord.cs`。部品は path で組にし、付け先・ローカル（0.01mm・0.001°）・点の数を比べる）。
    - 試験：`CoreTests/App/ExMechLoosePartsTests.cs`（手で作った木。一番多い腕・2 回目で腕に付いた部品に付く継手・土台・2 つの腕・斜めの腕・子のユニット・読み込みの中での付け替え）、`LooseRecordTests.cs`（読み・書き・比べ）。
  - アプリでは ActionInfo.json がある時だけ、GLB を読んだ後・くっつける前に組む。入れ物を付けたユニットは部品のまま残す。
  - 試験：`CoreTests/App/KmxUnitBuildTests.cs`（手で作った木。入れ物の位置・子のモデルと子のユニットの親・並行リンクの親子と回転中心・揺動の指令のダミー）。
- **主軸を手で動かす（仮。`Godot/Shared/MainAxisManual.cs`・`AppMain`）**：Ctrl＋左クリックで選んだ部品を含む、一番奥の動作ユニット（KmxUnitBuild の入れ物のノードを親へたどる）の主軸を、K（＋）・J（−）を押している間動かし、N で原点へ戻す（KMX の割り当てに無いキー）。値・範囲・動かない理由・操作の案内は画面の左下に出す。動かした後に機構を置き直すので、並行リンク・ピストンクランク・揺動は主軸に付いて動く。機構が解けなかったユニットは動かさず、その理由を出す。動作の計算が Core に来たら置き換える。
  - 確かめは `--test-manual=1`：機構のあるユニットごとに主軸を下の端から上の端（回転で 360° の幅なら半分）まで動かし、主軸と各部位のモデルの動いた距離を書き出す。7603 は 6 つとも動く（揺動 0→60mm でロッド 60mm、ピストンクランク 0→10mm でクランク 28〜35mm、並行リンク −180→0° でアーム 260〜350mm）。
- **非表示でも機構の部品は外さない（`HiddenModels.RemovePending(keep)`）**：KMX の非表示は無効にするだけなので、隠れた回転中心の部品の位置も読める（7603 のピストンクランクの連結ピンなど）。機構が位置を読む・置く部品（主軸・各部位のモデル・回転中心・ピボット・指令のダミー・作業エリア）を含む物は、外さず見えなくする（7603 で 8 個。外した数 7,783 は同じ）。見えない物は、くっつける・選ぶ・可動部の数から外れる。見えない入れ物の中の機構は動かさない（KMX の無効と同じ）。
  - 一緒に動く子のモデルは、非表示を組んだ後で外すようにしてから 33 → 34。増えた 1 つは、自分は非表示でなく親が非表示の子で、PreModelRestruct でユニットの動作モデルの下へ付け替えられて残った物。KMX も同じ：ParameterLoader は SetUnitSettings（PreModelRestruct）の後で非表示を当て、当てるのは名前の合った物だけ（下の物には当てない）なので、外へ出た子は有効のまま一緒に動く。起動のログに「非表示の下にあった子のモデル」として出す。
  - 撮った画面の fps は、読み込みの 1 秒を含む平均（1〜2）。読み込みの後 2 秒を測ると、機構を往復させながら 60.0、機構の置き直しは 1 フレーム平均 0.35ms（7603。`--shot=1` の時にログへ「fps 測り」で出す）。
- **並行リンクのつなぎ（`Godot/Shared/FrameParallelLinkRig.cs`・`Godot/App/ExMechRuntime.cs`）**：IFrame の上の汎用の Rig（Unity の ExMechParallelLinkInfo.Rig の写し。点は新しい枠をモデルの子にして置く、主軸の軸は InverseTransformPoint の差、取っておき・戻しは localPosition と localEulerAngles）で ParallelLinkSolver を組み、毎フレーム Renew する。
  - ピストンクランク・揺動は Core の PistonCrankSolver／SwingSolver（refine-URP 56a4d85）を NodeFrame で Setup・Renew する（`ExMechRuntime.InitPiston`／`InitSwing`）。順は KMX の ExMechPistonCrankInfo／ExMechSwingInfo.Initialize と同じ（drive.Capture → TryGetPoint → TryDir → 可動範囲 → ChooseAxis → Geom → Setup）。指令のモデルは、ピストンクランクはロッド（moveObject）、揺動はロッドと同じ親・同じローカルの姿勢で作ったダミー（`_Command`）。可動範囲の元（driveAxisLocal・rangeLocal）は ExMechScript.StrokeRangeLocal の写し（動作表の目標・開始と KMXTool の可動範囲。取れなければ長さの ±10%）。
    - 置いた後の答え（piston_／swing_*.json の "pose"。refine-URP 5e9ab01 の ExMechTestRecord.StrokePose）は、今は読みと形だけ確かめる（`CoreTests/Mechanisms/StrokePoseRecordTests.cs`。スロットの並び・可動範囲が input と同じ・20 等分の 21 個・機構の値とスロットが揃っている）。読みは slider／lever／geneva と同じ `ExMechRecord`（`LoadPose`）。
    - 部品を置く所が Core に入った（refine-URP 56a4d85。PistonCrankSolver／SwingSolver の Setup・Renew、AxisSearch の SlotFrames・StrokeDrive）ので、pose の input で TestFrame を組み、Unity の Initialize と同じ順（drive.Capture → TryDir → TryGetPoint → ChooseAxis → Geom → Setup）で置いて、同じストロークで Renew した各スロットの root・モデルのワールドの位置・姿勢を比べる（`CoreTests/Mechanisms/StrokePoseSolverTests.cs`。許しは 2µm・0.001°）。可動範囲と回る軸の候補の座標は答えの input の値を使う（pose の input に rangeLocal が無いため）。7603_before_core（ピストン 4・揺動 1）は違い 0、最大 0.76µm・0.000001°。
    - TestFrame は float なので、要らない親を挟むと位置の往復の丸めで 1µm 近くずれる。枠は親を付けずにワールドへ置き、親の向きが要る指令のモデル（driveAxisLocal・localPosition が親のローカル）にだけ動かない親を付ける。
  - **TestParallelLinkRig は寄せなかった**：汎用の Rig を TestFrame で組んで Unity の書き出し（7603）と比べると、一直線から 6〜9° の所で表のプレートの角度が 0.001〜0.0016° 違い、許しの 0.001° を少し超えた（親子を枠で持つので float の丸めが違う。軸の直し方を回転だけにしても同じ）。書き出しとの比べは今の TestParallelLinkRig のまま、汎用の Rig は手の形で TestParallelLinkRig と同じに置くことを確かめる（`CoreTests/Mechanisms/FrameParallelLinkRigTests.cs`）。
  - **汎用の Rig でも書き出しと比べる**（`ParallelLinkRecordTests.アプリの汎用のRigでもUnityの答えと同じ`。TestFrame で組む `TestParallelLinkRig.FrameRig`）。アプリが実際に使う形でも答えと合うかを見るため、汎用の Rig の時だけ次の 3 つを緩める（2026-12-12 計画の判断）。長さの許しは 1µm のまま。
    - 表のプレートの角度は 0.002° まで（上の 0.001〜0.0016° の丸めの差のため）。
    - **一直線から 0.5° 未満（四節の 2 つの解の間の角度の半分）で、可動範囲の外の所は合否に入れず出力に並べるだけ**。一直線のまさにその所では √ の形で丸めの差が大きく広がる。7603 では主軸 −152.5〜−148.5°（可動範囲 0〜95° の外で、物理的には回らない所）で、0.04mm・0.03° まで違った。可動範囲の中の所は 0.5° 未満でも外さず、ふつうの決まり（一直線の近くの許し 0.02°・0.01mm）で合否を見る。試験の出力に「可動範囲の中で外した所 0」と、範囲の中で一直線に近かった所（7603 では主軸 31°・一直線から 0.3°、0.0023mm・0.0078°）を並べる。
    - **「揺動機構の解き方との差 … 最大」の行は、最大の値が 0.01° 以内なら同じ**とみなす。表示が小数 2 桁なので、0.005° の前後で「0.00°」と「0.01°」に分かれる（7603：答え プレート 最大 0.01°・こちら 0.00°）。最大がこの大きさだと最大になる主軸の角度が隣の刻みに移るだけでも変わるので、「（31°）」の所は 1° まで許す（7603：アーム2 答え 31°・こちら 30°）。

## 内部の時計（`Godot/Shared/TimelineClock.cs`・`UnitTimelineRunner.cs`）

- **論理の刻みは KMX と同じ約 20 ms（Fixed Timestep）だけ**。表示のフレームとは別で、1 フレームの中で刻みの数だけ論理（UnitTimeline.Step）を回し、可動部とチャックの子へはフレームの最後に 1 回書く。
- **1 ms の刻みは外した**（2026-12-13 計画の判断。KMX の形 C は 20 ms のままで合うため）。外す前に 7603・60fps 上限で測った重さを残す：1 フレームの刻み 平均 16.7・最大 39、論理 平均 0.170 ms・最大 0.650 ms。
- **腕の長さ（ArmRadiusMm）は KMX と同じ Start の時に測る**：KMX の MotionInternal は Start（RenewMoveDir → Derive）で 1 回だけ測って持ち続ける。Start はユニットを組んだ後の最初のフレームの区切りで、取付先への付け替え・可動部の整理・非表示の部品を外す、より前。アプリも読み込みの輪の同じ区切り（機構の Start の前）で測る（`AppMain.MeasureArmsAtStart`）。読み込みの後に測ると、チャックの親になる可動部で答えより短くなる（7603 で 2 つ、1〜2 mm）。同じ区切りで測ると、`--check-timeline` の 12 個がどれも答えと float の丸めの範囲で合う。
