# Pixyz への依り方と、Library を作り直して確かめる手順

2026-12-12 unity-コーダ君。Pixyz の Industry のライセンスや Industry Toolkit が無い PC でも KMX のコンパイルが通るように直した時の調べと、田中さんが後で確かめる手順です。

## 1. 今の依り方

| パッケージ | 入り方 | ライセンス | 使っている所 |
|---|---|---|---|
| `com.unity.industry.toolkit` 3.2.2 | manifest.json に直接 | **要る**（`packageAccessControlList.xml` にある。起動時の 401 はこれ） | `Assets/Scripts/Editor/PixyzImport/PrefabImporter.cs`：名前空間 `UnityEditor.PixyzPlugin4Unity`（RuleSet・PixyzProjectSettings・Importer・LODs・Toolbox など）<br>`Assets/Asset Transformer/Editor/Actions/ToolboxMenuItems.cs`：Pixyz が自動で作った物。`#if PIXYZ_PLUGIN_FOR_UNITY` で守られている<br>**この PC では入っていない**（Library/PackageCache に無い） |
| `com.unity.pixyz.unity-sdk` 5.0.1 | 前は Toolkit の依存（depth 1）だけだった。**今回 manifest.json に直接足した** | 要らない（一覧に無い。単体で取れる） | Metadata（`UnityEngine.Pixyz.UnitySDK.Components.Metadata`。asmdef `Unity.Pixyz.UnitySDK.Runtime`。autoReferenced なので Assembly-CSharp から見える）<br>実行時：StrokeEstimator・MotorLoadMonitor・XRCanvasScript<br>Editor：LineArtNavigationExporter・PrefabImporter（`UnityEngine.Pixyz.UnitySDK`・`UnityEditor.Pixyz.UnitySDK`） |
| `com.unity.pixyz.sdk-plus` 7.0.0 | unity-sdk の依存 | 要らない | PrefabImporter（`UnityEngine.Pixyz.API`・`Algo`・`CAD`・`Core`・`Geom`・`IO`・`Material`・`Polygonal`・`Scene`。asmdef `Unity.Pixyz.SDKPlus.Editor` と PiXYZAPI.dll など。Editor だけ） |

- `GlobalScript.CreateInitialModel` の `Resources.LoadAll("Pixyz")` は、`Assets/Resources/Pixyz` のフォルダの名前です。パッケージには依っていません。
- `PrefabRegistrar.cs` の Pixyz の using は、コメントアウトと `#if false` の中にあります。

### asmdef の versionDefines

| asmdef | 場所 | versionDefines |
|---|---|---|
| `Unity.Pixyz.Plugin4Unity.Actions` | Assets/Asset Transformer/Editor/Actions | `com.unity.industry.toolkit` `[3.2.2]` → `PIXYZ_PLUGIN_FOR_UNITY` |
| **`Kmx.PixyzImport.Editor`（今回足した）** | Assets/Scripts/Editor/PixyzImport | `com.unity.industry.toolkit` `0.0`（どの版でも）→ `KMX_PIXYZ_TOOLKIT` |
| `Unity.Pixyz.UnitySDK.Editor` | パッケージ | URP → `USING_URP`、HDRP → `USING_HDRP`、`com.unity.pixyz.dev-toolkit` → `PIXYZ_DEBUG` |
| `Unity.Pixyz.UnitySDK.Runtime` | パッケージ | なし |
| `Kss.Parts`・`Kss.EmuClock` | Assets/Scripts | なし |

### 調べて分かったこと

- **前の memory の見立てと違った所が 2 つあります。**
  1. `PIXYZ_PLUGIN_FOR_UNITY` は asmdef の versionDefines で立つので、その asmdef（Asset Transformer の Actions）の中でしか効きません。PrefabImporter（asmdef の無い Assembly-CSharp-Editor）では、Toolkit があっても立ちません。
  2. PrefabImporter は `#if DEV_PC` の中です。プロジェクトの define は `_DEV_PC_`（Standalone）で、`DEV_PC` はどこにもありません。なので、**今も PrefabImporter はコンパイルされていません**。今通っているのは、Library に Pixyz が残っているからではなく、そもそも中身が無いからです。
- 危ないのは次の 2 つでした。
  - 誰かが `DEV_PC` を足すと、Toolkit の無い PC ではエラーになる。
  - Library を作り直した時、Toolkit が 401 で取れないと、その依存の unity-sdk（Metadata）が入らないおそれがある。実行時のコード（StrokeEstimator など）がエラーになります。

## 2. 直したこと

1. **PrefabImporter を自分の asmdef に分けた**
   - `Assets/Scripts/Editor/PrefabImporter.cs` を `Assets/Scripts/Editor/PixyzImport/PrefabImporter.cs` に移しました（.meta も一緒なので GUID は同じ）。
   - 同じフォルダに `Kmx.PixyzImport.Editor.asmdef` を作りました。
     - Editor だけ。
     - Pixyz の asmdef を名前で参照：Plugin4Unity・Plugin4Unity.Editor・Plugin4Unity.Utilities.Editor・UnitySDK.Runtime・UnitySDK.Editor・SDKPlus.Editor。
     - versionDefines：Toolkit がある時だけ `KMX_PIXYZ_TOOLKIT` を立てる。
   - ファイルの守りを `#if DEV_PC && KMX_PIXYZ_TOOLKIT` にしました。
   - 使っていない using（NUnit・Oculus.Platform・TMPro・Unity.XR.CoreUtils.Editor・UnityEngine.WSA）を外しました。asmdef に分けると、その参照も要るためです。UnityEngine.WSA は Application の名前がぶつかるもとでもありました。
   - PrefabImporter は、KMX のほかのクラスを使っていません（PrefabMeshMerger の呼び出しはコメントアウト）。なので、分けても困りません。
2. **KmxNewProdPipeline は PrefabImporter を名前で探して呼ぶ**
   - 型を直接書かないので、Toolkit が無くてもコンパイルが通ります。
   - 使えない時は「DEV_PC と Industry Toolkit が要ります」と出して止めます。
   - `#if DEV_PC` は外しました。
3. **manifest.json に `com.unity.pixyz.unity-sdk: 5.0.1` を直接足した**
   - Toolkit が取れなくても、Metadata のパッケージが必ず入るようにするためです。
   - 版は今の依存と同じなので、入れ直しは起きません。
   - Unity が開くと `packages-lock.json` の depth が 1→0 に変わります（田中さんの管理のファイルなので、このコミットには入れていません）。

- 気を付ける所：
  - asmdef の参照のうち `Unity.Pixyz.Plugin4Unity`（Toolkit の実行時の部分）は、Toolkit がこの PC に無いので、名前を推して書きました。
  - Toolkit のある PC で、`DEV_PC` を足して PrefabImporter がコンパイルエラーになったら、Toolkit の中の asmdef の名前に合わせて直してください。
  - 無い名前の参照は、Unity が無視します。Asset Transformer の asmdef も、同じように無い Plugin4Unity を参照したままで通っています。

## 2.1 DEV_PC の運用（12/12 田中さん）

- **DEV_PC は、Pixyz のライセンス（Industry Toolkit）のある PC でだけ定義します。** それ以外の PC では外した形（`_DEV_PC_`）のままにします。
- ライセンスのある PC で変換（PrefabImporter）を使う時：
  1. Edit → Project Settings → Player → Other Settings → Scripting Define Symbols（Windows, Mac, Linux）を開く。
  2. `_DEV_PC_` を `DEV_PC` に書き換えて Apply を押す。
  3. Industry Toolkit も入っていれば `KMX_PIXYZ_TOOLKIT` が立つので、PrefabImporter がコンパイルされます。
- 共有のリポジトリには、外した形（`_DEV_PC_`）のままコミットします。
  - 書き換えると `ProjectSettings/ProjectSettings.asset` が変わります。**このファイルはうっかりコミットしないでください。**
  - コミットの前に `git status` で ProjectSettings.asset が入っていないかを見ます。入っていたら、`git restore --staged ProjectSettings/ProjectSettings.asset` で外します。
  - ほかの設定を変えるために ProjectSettings.asset をコミットしたい時は、`DEV_PC` を `_DEV_PC_` に戻してからにします。
- DEV_PC を定義しても、Industry Toolkit が無い PC なら PrefabImporter は中身ごと外れます。コンパイルエラーにはなりません（2 章の asmdef の守り）。

## 3. 実行時の Metadata（今はそのまま）

- unity-sdk はライセンスなしで取れるので、そのまま使います。
- 取れなくなった時の逃げ道の案（まだ作りません）：
  - プレハブの中の Metadata は、パッケージの Metadata.cs の GUID で書かれています。パッケージが無いと「Missing Script」になり、実行時には値を読めません。
  - なので、逃げ道は「パッケージがあるうちに値を移す」形になります。
    1. KMX の自前の部品 `KmxPartProperties`（名前と値の一覧）を作る。
    2. Editor のメニューで、プレハブの Metadata の値を写す。
    3. 読む側（StrokeEstimator・MotorLoadMonitor・XRCanvasScript・LineArtNavigationExporter）は、1 つの読み口（例：`PartProps.TryGet(Transform, "名前", out 値)`）から、自前の部品か Metadata のどちらかを読む。
  - Pixyz なしで SolidWorks からプレハブを作る時（docs/SolidWorksからプレハブ変換_Pixyzなし_引継ぎ.md）に、Metadata の代わりに自前の部品を書くかどうかも、同じ時に決めるのがよいです。

## 4. Library を作り直して確かめる手順（田中さん向け）

今開いている作業フォルダの Library は消さずに、別のフォルダで試す方法です。

1. Unity を閉じなくてよいです。コマンドプロンプトで、作業フォルダの隣に試し用の worktree を作ります。
   ```
   cd c:\Users\momos\source\repos\Kinetic-Machine-eXplorer
   git worktree add ..\KMX-libtest refine-URP
   ```
   refine-URP は今の作業フォルダで使っているので、エラーになる時は `git worktree add --detach ..\KMX-libtest HEAD` にしてください。
2. Unity Hub で `..\KMX-libtest` を追加して開きます（Unity 6000.3.12f1）。Library が無いので、全部作り直しになります（時間がかかります）。
3. 起動中に `com.unity.industry.toolkit` の 401 が出たら **Continue** を押します（ライセンスが無いので出るのが正しい）。
4. 確かめる所：
   - Console にコンパイルエラーが無いこと。特に StrokeEstimator・MotorLoadMonitor・XRCanvasScript で `Metadata` が見つからないエラーが出ないこと。
   - Window → Package Manager の In Project に、「Pixyz Unity SDK（Asset Transformer SDK integration）5.0.1」と「SDK Plus 7.0.0」が入っていること。Industry Toolkit は入っていなくてよいです。
   - `KMX-libtest\Library\PackageCache` に `com.unity.pixyz.unity-sdk@…` があること。
   - 7603 を Play して、マニュアル操作の画面でシリンダの可動範囲（「推定：型式」）が出ること。Metadata を読めていれば、型式が取れます。
5. 終わったら Unity で KMX-libtest を閉じ、worktree を消します。
   ```
   cd c:\Users\momos\source\repos\Kinetic-Machine-eXplorer
   git worktree remove --force ..\KMX-libtest
   ```

作業フォルダの Library を直接作り直したい時は、Unity を閉じてから `Library` を `Library_bak` に名前を変えて開きます。戻す時は、名前を戻すだけです。
