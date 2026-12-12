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
