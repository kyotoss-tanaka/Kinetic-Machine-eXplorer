# SolidWorks の組立からプレハブへの変換（Pixyz なし）引継ぎ

2026-12-12 作成。まだ作り始めていない（調べと計画だけ）。別の PC で続ける。

## 1. やりたいこと

- **目標（12/12 田中さん）:** Pixyz のライセンスが無い PC でも、SolidWorks の組立（.sldasm）から、今と同じ形のプレハブを作れるようにする。
- **今:** 変換は KMX の `Assets/Scripts/Editor/PrefabImporter.cs`（Pixyz）でしかできない。
  - Player Settings の `_DEV_PC` を `DEV_PC` にした、Pixyz のライセンスのある PC だけで動く。
  - KMXTool の「初期プロジェクト作成」「アプリケーション書き出し」から呼ぶ流れは [新しい製番を作る流れ_引継ぎ.md](新しい製番を作る流れ_引継ぎ.md) を参照。
- **田中さんの言葉:** 「QDX で SolidWorks のデータを読んで 3D に変換して表示できています」。QDX の読み取りを元にする。

## 2. 元にする物：QDX の SolidWorks の読み取り

QDX（Quality-Design-eXaminer）のリポジトリにある。**QDX は読むだけ。変えない。** 使う時は写す。

- 資料：QDX の `docs/solidworks-3d.md`（形式の解読・使い方・調べ方。まずこれを読む）
- コード：
  - `qdx/sw/container.py`：入れ物（流れの並び）
  - `qdx/sw/tess.py`：形の対応表・面
  - `qdx/sw/color.py`：色・透明度
  - `qdx/sw/prefab.py`：途中のファイル（`<名前>.prefab`＝JSON、`.prefab.bin`＝頂点と面。形式 `qdx-sw-prefab-2`）
  - `node/tpgen/model3d-sw-build.cjs`：形を作る（帯→三角形・稜線・色と形ごとに分ける・X 反転）＋HMX の変換で GLB にする
  - `tools/cad3d/build.py`：コマンドの入口
  - `tools/make_cad3d_handover.py`：単独で動くフォルダ（`out/cad3d_reader/`）にまとめる
- 分かっていること（QDX の資料より）：
  - SolidWorks も Pixyz も使わない。組立ファイルの中の表示用の控え（Large Design Review のデータ。SolidWorks 2015 以降）を読む。
  - 部品の木の名前は KMX のプレハブと同じ：`<組立>/<組立>.sldasm/<組立>/<構成>/<部品-番号>/…/BRep_1`。KMX の UnitInfo・HiddenUnitInfo の path がそのまま当たる。
  - 非表示・抑制の部品（と下）は出さない（KMX と同じ）。
  - 7603 の A4 で、同じ名前の部品の位置が mm まで一致した。**確かめたのは 7603 の 7 本だけ。**
  - 座標：SolidWorks（右手系・Y 上・m）。Unity に直す時は X を反転（位置 x→−x、回転 (x,y,z,w)→(x,−y,−z,w)、頂点 x→−x）。
  - 頂点は部品の座標のまま。つまり部品の原点・向きは SolidWorks の部品のまま（Pixyz と同じはず。要確認）。

## 3. 今の Pixyz のプレハブで、KMX が使っている物（同じにしないといけない物）

1. **部品の名前と親子**：設定（ユニット・拡張機構・非表示・取付先）は名前のパスでモデルを探す。
2. **部品ごとの原点と向き**：回転中心・揺動機構・ピストンクランク機構・並行リンク機構は、部品の原点とローカルの X/Y/Z で軸を決める。
3. **Pixyz の Metadata**（`UnityEngine.Pixyz.UnitySDK.Components.Metadata`。実行時も使う）：
   - 質量・重心・慣性モーメント（`KSSSW質量`・`KSSSW重心X/Y/Z`・`KSSSW慣性モーメント…`・`SW-MassProp-Config-0`）：モータ負荷（`Kinematics/MotorLoad/MotorLoadMonitor.cs`）
   - 購入品の品名・型式：シリンダのストロークの推定（`Kinematics/AxisMotion/StrokeEstimator.cs`）、モータ・減速機を探す所、XR の画面（`Canvas/XRCanvasScript.cs`）
   - **QDX はこれを読んでいない。** 組立ファイル（か部品ファイル）から読めるかの調べが要る（一番の山）。
   - Metadata の部品の型は Pixyz のパッケージにある。パッケージは取れる（ライセンスが要るのは Industry Toolkit。`docs/Claude引継ぎ/memory/industry-toolkit-401-is-expected.md`）ので、自前の変換でも同じ部品を付けられる見込み。要確認。
4. **出力の場所**：`Assets/<PixyzProjectSettings.PrefabFolder>/<製番>/<組立名>.prefab`（KMX は `Resources.LoadAll<GameObject>("Pixyz")` で読む。`GlobalScript.cs`）。製番は .sldasm の 2 つ上のフォルダ名。
5. **見た目**：線（Pixyz は `TessellateLines` で稜線を作る。材質は URP/Lit）、色・透明度、メッシュの細かさ（`Quality.Maximum`）。KMX の動きには効かないが、見た目が今と違わないこと。

## 4. 進め方（12/12 田中さんに出した案）

1. QDX の読み取りで、7603 の組立 1 本の途中のファイル（`qdx-sw-prefab-2`）を作る。
2. その途中のファイルから KMX のプレハブを作る処理を作る（Unity の Editor のスクリプト。Pixyz を使わない）。
   - 木の名前・位置・回転（X 反転）・メッシュ（BRep_n）・材質（色・透明度）・稜線。
3. 7603 で、今の Pixyz のプレハブと比べる道具を作り、次を比べる：
   - 部品の名前と親子（全部のパス）
   - 原点の位置と向き（部品ごと。差の最大）
   - 形の外形（部品ごとの箱の差）
   - 部品の数（非表示・抑制の扱い）
4. メタデータ（質量・重心・型式など）が組立ファイルから読めるか調べる。読めなければ、部品ファイル（.sldprt）も読むか、別の方法を田中さんに相談する。
5. 全部合ったら、KMXTool の「初期プロジェクト作成」「アプリケーション書き出し」で、ライセンスの無い PC でも変換を選べるようにする。

## 5. 決まり・注意

- 客先のファイル（.sldasm・プレハブ・GLB・プロジェクトの JSON）は外に出さない。写しの上でだけ扱う。コミットの差分に客先の名前・パスを入れない。
- 元の組立ファイル（H: の 3D CAD・製番フォルダ）は読むだけ。途中のファイルは Git の外に置く。
- Pixyz のプレハブ（例：`Assets/Scenes/R0230-A0-00-00.prefab`、約 500MB）は GitHub の 100MB の上限を超えるので、コミットしない。
- 12/12 時点、開発 PC（この資料を書いた PC）からはファイルサーバ（`\\kyoto-fs1\3DCadData`、H:）につながらず、手元に .sldasm も無かった。作業する PC で .sldasm が読めることを先に確かめる。
