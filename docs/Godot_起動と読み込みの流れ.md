# 起動と読み込みの流れ（KMX と Godot 版）

起動画面（スプラッシュ）を KMX と同じに出すため、KMX の起動から最初に描けるまでの流れを書き出し、Godot 版の読み込みの順を並べる。
KMX は refine-URP（読むだけ）のコードから。2026-12-13 時点。

## 1. KMX の流れ

### 1.1 Unity の起動画面は使っていない

- `ProjectSettings/ProjectSettings.asset`：`m_ShowUnitySplashScreen: 0`・`m_ShowUnitySplashLogo: 0`。Unity のロゴ（Made with Unity）は出ない。
  （`m_SplashScreenBackgroundColor` 0.137, 0.122, 0.125 は、起動画面を出さないので使われない）
- 起動の場面は `Assets/Scenes/Simuration.unity` の 1 つだけ（`EditorBuildSettings.asset`）。

### 1.2 自前の読み込み画面 `Assets/Scripts/Common/KmxLoadingScreen.cs`

- 作る時：`[RuntimeInitializeOnLoadMethod(AfterSceneLoad)] Bootstrap()`。場面を読んだ直後に作り、`DontDestroyOnLoad` で残し続ける。作った時から出ている（`visible = true`）。
- 見え方（`Build()`。仕様は refine-URP の `docs/KMXロゴ仕様.md`）：
  - 画面いっぱいの暗い背景 #0b0e15（上下 2 枚のカーテン）。Canvas は ScreenSpaceOverlay・sortingOrder 32000、基準 1920×1080。
  - 「K M X」の文字（96、字間 22、M だけ朱 #e8451e、K・X は #e9eef6）。中央より 70 上。画像ではなく文字。
  - 文字の右上に朱の点（16×16）、下に区切り線（360×2、明朱 #ff7a45・朱のにじみ）。点と線は 1.1 秒ごとに鼓動（20%〜50% で大きく明るく、70% で戻る。1.2 倍・明るさ 0.5〜1.0）。
  - 小さい字「kinetic   machine   explorer」（16、#6b6570）。
  - 進み具合の棒（320×4、溝 #161d29・明朱）と「NN%」（13）、その下に今している事の一言（14、#99a3b3、日本語は NotoSansJP）。
- 毎フレーム（`Update()`）：
  - 棒と % は `GlobalScript.loadProgress`（0〜1）になめらかに付いて行く（`Lerp(dt×8)`）。一言は `GlobalScript.loadLabel`。
  - `GlobalScript.isLoading && !isLoaded` になったら出し直す（`ReShow`。F5・動作設定の読み直し）。
  - `isLoaded` になり、出してから 1 秒以上たったら退場（カーテン分割）：文字などを 0.35 秒で消す → 中央の継ぎ目が青白く光る（0.9 秒）→ 上下に 0.8 秒で開く → 1.0 秒で消える。
  - 出ている間はマウスを受け止める（後ろの画面を触らせない）。

### 1.3 読み込み `Assets/Scripts/Common/ParameterLoader.cs`

起動の時の読み込み（`Start()` → `LoadParameter()`）。棒の段は `devMax = 4`（`SetProgress(段, 4, 段の中の割合)`）。

| 順 | 関数・所 | すること | 棒（段）・一言 |
|---|---|---|---|
| 0 | `Start()` | シェーダーを引く・断面の板・`CreateCanvas()` | 画面は出ている（0%） |
| 1 | `LoadParameter()` の始め | `isLoading = true`・`KmxEval.OnLoadStart()`（測る時の時刻 0）・`BeginLoadCulling()`（読み込み中はカメラが UI だけを映す。3D を描かない） | 段 0・「Loading Prefab Files」 |
| 2 | 同 | 前のデータを消す・入れ物を作る（`yield` で 1 フレームずつ） | |
| 3 | `LoadParameterFiles()`（Task を `WaitUntil`） | Datas の JSON を読む | |
| 4 | `LoadPrefabModel()` → `LoadAddressablePrefabs()` | プレハブ（モデル）を読む。1 つ読むごとに棒を進める | 段 0 の中で 0→1 |
| 5 | 同 | スイッチ・シグナルタワーのモデル、ワーク・段ボール、プレハブを場面に置く | |
| 6 | ユニットごとの繰り返し | ユニットの入れ物を作る・動作の種類ごとにスクリプトを付ける（`SetUnitSettings` → `PreModelRestruct`。拡張機構もここ）・動作モデルは非表示から外す・各設定を結ぶ。1 ユニットごとに `yield` | 段 2・「Loading Unit : ユニット名」 |
| 7 | 可動部の繰り返し | 取付先の付け替え・可動部を名前順に並べて動かす・最上流の物を取る | 段 3・「Organize Unit : 親の名前」 |
| 8 | 同 | 元のプレハブを消し、非表示の物を `SetActive(false)` | |
| 9 | 同 | 当たりの箱（BoxCollider）・静的バッチング・VR の時は透明を消す・全部の材質を更新 | |
| 10 | 終わり | `SetProgress(4, 4)`（100%）・メニューのイベント・言葉の置き換え・`isLoading = false`・**`isLoaded = true`**・fps を 60 に戻す・**`EndLoadCulling()`**（3D を描き始める） | 100% |
| 11 | `KmxEval` | 最初の 3D のフレームで「ロード（最初のフレームまで）」を測る | |
| 12 | `KmxLoadingScreen` | `isLoaded` を見て、出してから 1 秒以上なら退場（1.0 秒） | |

- 一言（`SetProgressLabel`）は英語の決まった言葉とユニット名（「Loading Prefab Files」「Loading Unit : 名」「Organize Unit : 名」）。段 1 は使われていない（0 の次が 2）。
- 前からある画面の中の棒（`uiProgress`・`prgSlider`）も同じ値で動くが、読み込み画面の後ろに隠れている。
- 読み直しも同じ画面を出す：
  - F5（`ReloadParameter()`）：`isLoading = true`・`isLoaded = false` → 前の物を消す → `LoadParameter()` をもう一度（上の流れと同じ）。
  - 動作設定の読み直し（`ReloadActParameter()` → `LoadActParameter()`）：通信の物を作り直し、Datas を読み直し、終わりで `isLoaded = true`。この間も画面が出る（`ReShow`）。

## 2. Godot 版の今の流れ（`Godot/App/AppMain.cs`）

| 順 | 関数・所 | すること | KMX の順 |
|---|---|---|---|
| 0 | 起動 | `project.godot` の boot_splash（既定のまま＝Godot のロゴ）。場面は引数で `res://App/AppScene.tscn` | 1.1（KMX は何も出さない） |
| 1 | `_Ready()` | カメラ・床・`BuildUi()`（左上の数字・左下の案内）→ `Load()` | 0 |
| 2 | `LoadCore()` の始め | 「読み込み中…（GLB N 個）」を 1 回描く | 1 |
| 3 | 同 | UnitInfo・HiddenUnitInfo・ExMechInfo・ActionInfo・UnitInfo（組み方）を読む | 3 |
| 4 | GLB ごとの繰り返し | GLB を読む・索引の並べ替え・線の材質・場面に置く・可動部を引く・非表示に印 | 4・5 |
| 5 | `BuildUnits()` | ユニットの入れ物・拡張機構の親子・腕に付ける部品（KmxUnitBuild） | 6 |
| 6 | `RemovePending()` | 非表示を外す（機構の部品を含む物は見えなくするだけ） | 8 |
| 7 | `ExMechRuntime` | 機構を Core の解き方につなぐ | 6（Initialize） |
| 8 | 可動部・子のモデル | 引けた動作モデル・子のモデルを集める | 7 |
| 9 | `Merger.Build` ほか | 固定部をくっつける・小さい部品を描かない仕組み・選ぶ部品 | 9 に近い（静的バッチング・当たりの箱） |
| 10 | 終わり | 確かめの引数・1 フレーム描くのを待って時間を測る・`_ready = true` | 10・11 |

## 3. 合っていない所

1. **起動の画面**：Godot は boot_splash に Godot のロゴが出る。KMX は Unity の起動画面を出さず、場面を読んだ直後から自前の読み込み画面。
2. **読み込み画面が無い**：Godot は左上に「読み込み中…」の字だけ。KMX の「K M X」・鼓動・棒・%・一言・カーテン分割の退場が無い。
3. **読み込みの間に画面が止まる**：Godot は 2〜10 を 1 回の続きで行い、GLB の繰り返しとくっつける所でフレームを返さない（窓が固まって見える）。KMX は `yield` で 1 フレームずつ返し、プレハブ 1 つ・ユニット 1 つごとに棒を進める。
4. **読み込み中の 3D**：KMX はカメラが UI だけを映す（3D を描かない）。Godot は読み込み中も場面を描く（組みかけの物が見えうる）。
5. **棒の段と一言**：Godot には段も一言も無い。KMX の段（0：プレハブ、2：ユニット、3：可動部の整理、4：終わり）と英語の一言に合わせる所が要る。
6. **終わりの合図**：KMX は `isLoaded = true` の後、出してから 1 秒以上で 1.0 秒かけて退場。Godot は `_ready = true` だけ。
7. **読み直し**：KMX は F5・動作設定の読み直しでも同じ画面。Godot には読み直しがまだ無い（作る時に同じ画面を使えるようにする）。
8. **順の違い（画面には効かない）**：Godot は機構をつなぐ（7）のが可動部を集める（8）の前。KMX は機構の Initialize がユニットの繰り返し（6）の中。非表示を外す（6）は KMX の 8 と同じ位置（組んだ後）。

## 4. 作り方の案（田中さんと見てから進める）

- boot_splash：背景 #0b0e15・ロゴを出さない（`show_image = false`）。Godot のロゴも Unity のロゴも出さない。KMX が場面を読むまで何も出さないのと同じ見え方。
- 読み込み画面：`KmxLoadingScreen` を写した Godot の画面（`Godot/App/KmxLoadingScreen.cs`）。最初の場面の一番上に置き、場面が始まった時から出す。字は Windows の字体（文字の「K M X」は細いサンセリフ。KMX の仕様の字体の並びから Windows にある物）。
- 進み具合は KMX と同じ `loadProgress`・`loadLabel`・`isLoading`・`isLoaded` を持ち、`LoadCore()` の段で同じ値・同じ一言を入れる（GLB 1 本ごと＝段 0、ユニットの組み方＝段 2、可動部の整理＝段 3）。
- 重い所で 1 フレーム返す（GLB 1 本ごと・組む所・くっつける所の前後）。読み込み中は 3D を描かない（カメラの cull_mask を 0 に。KMX の BeginLoadCulling）。
- 最初に描けるまでの時間は今と同じ測り方（最初の 3D のフレーム）。退場の 1 秒はその後。

## 5. 作った結果（12/13）

- `Godot/App/KmxLoadingScreen.cs`：`KmxLoad`（`IsLoading`・`IsLoaded`・`Progress`・`Label`、`SetProgress(段, 段の数, 値)` は KMX と同じく 3% を超えて変わった時だけ true＝1 フレーム返す）と、画面（`KmxLoadingScreen`）。見た目・鼓動・棒・%・一言・最低 1 秒・カーテン分割の退場（中身 0.35 秒・継ぎ目の光 0.9 秒・開き 0.8 秒、計 1.0 秒）は KMX の数字のまま。大きさは KMX の CanvasScaler（1920×1080・match 0.5）と同じ計算。
- `LoadCore()`：段 0「Loading Prefab Files」（GLB 1 本ごと）、段 2「Loading Unit : {名前}」（ユニット 1 つごと・腕に付け替えた後は必ず 1 フレーム返す）、段 3「Organize Unit : {名前}」、最後に段 4。読み込み中はカメラの cull_mask を 0（KMX の BeginLoadCulling）。例外の時も画面を閉じて cull_mask を戻す。
- 3 の 8（順の違い）：機構の Initialize をユニットの繰り返しの中へ移した。KMX の `ExMechScript.Start` と同じく、AddComponent した次の 1 フレーム（繰り返しの yield の後）、非表示を外す前に行う（`KmxUnitBuild.Steps()` → `StartExMech` → `ExMechRuntime.Init`）。非表示の部品に入った機構は外した後で止める（`ApplyHidden`）。
- boot_splash：背景 #0b0e15・ロゴなし。
- 読み直し（F5・動作設定）は、`KmxLoad.Begin()` から同じ流れを呼べば同じ画面が出る（画面は消さずに持っている）。
- 7603 で数は変わらない：非表示 7,783・可動部 44・子のモデル 34・機構 6・付け替え 18。fps 60。
- 最初に描けるまで：5.5 秒 → 6.2 秒（約 0.7 秒増）。1 フレーム返す所が約 50 回あり、読み込み中は 60fps に合わせるため。KMX も読み込み中は `LoadingFrameRate = 60`・vSync 0 で同じ返し方をしているので、KMX と同じ形にした結果。軽く速くする作業で見直す。
- 見比べ：`CAD\Test\app\splash_compare.png`（KMX と Godot の、読み込みの途中と退場の途中）。撮り方は `--shot-splash=1`（Godot）、KMX.exe は窓を 0.25 秒ごとに写し取り。
