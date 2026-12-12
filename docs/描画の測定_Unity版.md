# 描画の重さの測定（Unity 版）

Godot 版の測定（Godot/Eval/EvalMain.cs）と同じ項目を、同じ列名で書き出す仕組み。
`Assets/Scripts/Common/KmxEval.cs`（測る所）と `Assets/Scripts/Editor/KmxEvalMenu.cs`（Editor のメニュー）。
有効にした時だけ動き、ふだんの KMX の動きは変えない。

## 何をするか

1. ふだんどおりにロードする（プロジェクトの設定＋ServerData の Addressables のプレハブ。シーンにプレハブを置いてあればそちら）。
   どちらで読んだかは `load_path`（`addressables` か `scene`）に残る。
2. ロードの後の最初のフレームが描き終わった所で、ロードの時間とメモリを取る。
3. フレームの上限を外す（targetFrameRate=-1・vSync なし）。描画の設定（URP・材質・光）はふだんの KMX のまま。
4. カメラを、全部の MeshRenderer の外形（線のメッシュ・ユニットの基準点を含む。床だけ除く）が入る距離に置き、
   見下ろし 25°・18°/秒で回す。縦の画角は Godot と同じ 60°。Godot と同じ所から同じ向きに見えるように、Z を反転して置く。
5. 慣らし 3 秒 → 20 秒測る。これを 3 回くり返す（1% low は回ごとにばらつくため）。
6. 回ごとに JSON 1 個・画面の PNG 1 枚・`eval_results.csv` に 1 行。3 回の後に中央値を `eval_median_*.json` と `eval_results_median.csv` に 1 行。

測っている間はプロセスのメモリを読まない（1 回で数十 ms かかり 1% low を下げるため）。読むのはロードの前・後と各回の終わりだけ。

## 動かし方（Editor）

1. Game ビューの大きさを **1600x900** にする（Game ビュー上の解像度の欄で固定の大きさを追加して選ぶ）。
2. メニュー **Kyotoss ▸ 測定 ▸ 出力先を選ぶ…** で出力先のフォルダを選ぶ（最初の 1 回だけ。EditorPrefs に残る）。
3. メニュー **Kyotoss ▸ 測定 ▸ 測定する（全部のプレハブ）** か **測定する（C0 だけ）** を選ぶ。
4. 再生する。ロードの後、カメラが自動で回り出す。約 70 秒（慣らし 3 秒＋20 秒を 3 回）で終わる。
   **測っている間はマウスとキーに触らない**（触った回は `manual` が 1 になる）。
   Console に `[KmxEval] 終わりました` が出たら終わり。
5. 終わったら **Kyotoss ▸ 測定 ▸ 測定しない** に戻す（戻さないと次の再生でも測る）。

「終わったら再生を止める」に印を付けると、終わった時に再生が止まる。

Editor で測った数は Editor の重さを含む（`engine` に `Editor` と入る）。Godot と比べるのはビルドで測った数にする。

## 動かし方（ビルド）

GPU の時間はリリースのビルドでは Player Settings の **Frame Timing Stats** が無いと取れない。
メニュー **Kyotoss ▸ 測定 ▸ 測定用にビルド（…）** は、ビルドの間だけそれを入れて **Build and Run from KMXTool Config** と同じビルドを作り、
終わったら元に戻す（ProjectSettings は変わらない）。かかる時間はふだんの Build and Run from KMXTool Config と同じ。
ビルドが終わると KMX がふつうに起動する（測定はしない）ので閉じる。

できた `KMX.exe` を、次の引数で起動する（ランチャーではなく KMX.exe を直接）：

```
KMX.exe -kmxEval -kmxEvalOut "<出力先>" -kmxEvalQuit -screen-width 1600 -screen-height 900 -screen-fullscreen 0
KMX.exe -kmxEval -kmxEvalOut "<出力先>" -kmxEvalOnly C0 -kmxEvalQuit -screen-width 1600 -screen-height 900 -screen-fullscreen 0
```

終わると自分で閉じる。ロードの時間は 1 回の起動で 1 つなので、ロードの時間を 3 回取るなら 3 回起動する。

| 引数 | 既定 | 意味 |
|---|---|---|
| `-kmxEval` | | 測定する |
| `-kmxEvalOut <dir>` | persistentDataPath/eval_unity | 出力先 |
| `-kmxEvalOnly <C0,…>` | 全部 | 読むプレハブを絞る（名前に `-C0-` を含む物） |
| `-kmxEvalRuns <n>` | 3 | くり返す回数 |
| `-kmxEvalOrbitDeg` / `-kmxEvalPitchDeg` / `-kmxEvalZoom` | 18 / 25 / 1 | カメラ |
| `-kmxEvalWarmup` / `-kmxEvalMeasure` | 3 / 20 | 秒 |
| `-kmxEvalQuit` | | 終わったら閉じる |

## Godot と同じ物差しでない所

| 列 | Unity で入れている物 |
|---|---|
| `load_first_frame_ms` | ロードの始め（ParameterLoader の Load Start）から、ロード後の最初のフレームまで。KMX はプレハブを置いた後にユニットの組み立てなどがあるので Godot より長い。内訳は JSON の `load_param_ms`（設定の JSON）・`load_kmx_setup_ms`（置いた後の組み立て）・`load_marks` |
| `load_append_ms` | Addressables のプレハブを読む時間 |
| `load_generate_ms` | プレハブをシーンに置く（Instantiate）時間 |
| `files` / `file_mb` | 読んだプレハブの数 / 読んだバンドルの大きさ（バンドルは幾つかのプレハブをまとめているので、C0 だけでも他のプレハブの分を含むことがある） |
| `gltf_meshes` | 読んだプレハブの中の固有メッシュの数（`mesh_shared` はこれと比べる） |
| `godot_static_mb` / `godot_static_peak_mb` | Unity の確保量 / 予約量（Profiler.GetTotalAllocatedMemoryLong / GetTotalReservedMemoryLong） |
| `video_mb` | Unity の "Gfx Used Memory"（Unity が知っている GPU 側の確保。ドライバの分は入らない） |
| `cpu_render_ms_*` | 描画スレッドの時間（FrameTimingManager の cpuRenderThreadFrameTime）。メインスレッドは JSON の `cpu_main_ms_*`、合計は `cpu_frame_ms_*` |
| `gpu_ms_*` | FrameTimingManager の gpuFrameTime。取れない時は 0（JSON の `gpu_valid` が false） |
| `script_ms_*` | 測る仕組み自身の時間（Godot と同じ意味） |
| `draw_calls_avg` | "Draw Calls Count"。JSON に "Batches Count"・"SetPass Calls Count" も出す |
| `drawn_objects_avg` | 取れない（null） |
| `look` | `kmx`（ふだんの KMX の材質） |

## C0 だけの時

読むプレハブを C0 だけにする。プロジェクトの設定（ユニット・動作）は全部のまま読むので、
他のプレハブにある部品が見つからないという警告が Console に出ることがある（測定には差し支えない）。
