# Claude 引継ぎ（KMX / KMXTool）

2026-11-13 作成、2026-12-10 更新。前の担当が Claude Code と進めてきた作業のまとめと、Claude のメモリ（覚え書き）一式です。

12 月分の機能ごとの細かい作りは [docs/作業状況_引継ぎ.md](../作業状況_引継ぎ.md)（1〜10 章）が正本です。この README は Claude 向けの入口です。

- このフォルダの [memory/](memory/) は、Claude が作業中に残したメモリをそのまま写した物です。入口は [memory/MEMORY.md](memory/MEMORY.md)（1 行 1 件の目次）です。
- この README は、主な 2 つのセッションの中身と、まだ確かめていない事・決まっていない事をまとめた物です。

## メモリの取り込み方

1. KMX のフォルダ（このリポジトリ）で Claude Code を一度開きます。
2. Claude に「docs/Claude引継ぎ/memory のファイルを、自分のメモリのフォルダへ写して」と頼みます。
   Claude は自分のメモリの場所を知っているので、写す先を探す必要はありません。
   - 手で写す場合の場所：`%USERPROFILE%\.claude\projects\<作業フォルダの名前>\memory\`
   - 作業フォルダの名前は、パスの `:` `\` `.` を `-` に変えた物です。
     例：`C:\Users\abc\Unity\Kinetic-Machine-eXplorer` → `C--Users-abc-Unity-Kinetic-Machine-eXplorer`
3. メモリの中のパス（`C:\Users\ky11249\...`、`K:` ドライブなど）は前の担当の PC の物です。自分の PC の場所に読み替えてください。
4. PC の負荷・Zscaler・WSL などのメモリは、前の担当の PC で起きた事です。同じ症状が出た時の手がかりとして使ってください。

## リポジトリとブランチ

| | 場所（前の担当の PC） | ブランチ | 最新 |
|---|---|---|---|
| KMX（Unity） | `C:\Users\ky11249\Unity\Kinetic-Machine-eXplorer` | refine-URP | 1441290（12/10） |
| KMXTool（設定ツール） | `C:\Users\ky11249\source\repos\KMXTool` | refine-AllSetting | b48437b（12/10） |

コミットしない物（各 PC の環境で変わる物）：`Assets/Scenes/Simuration.unity`、`ProjectSettings/ProjectSettings.asset`、`ProjectSettings/ScriptableBuildPipeline.json`、Addressables の設定、`.vscode`、URP のアセット、`kmx_ros2` のスクリプト、OpenXR の設定、TMP のフォールバックのアセット。

## セッション 1：プレハブからの描画（線画ナビ）と新しい製番の流れ（10/28〜11/09）

プレハブを線画にして、製造部がスマホのブラウザで見られる「線画ナビ」を作るところから始まりました。そこから、新しい製番を作る流れ全体をボタン一つにする作業に広がりました。すべてプッシュ済みです。

**線画ナビ**（詳しくは [kmx-line-art-navigation.md](memory/kmx-line-art-navigation.md)）
- エディタのメニュー「Kyotoss/Export Line Art Navigation」で、全体→グループ→ユニット→部品の 3 段の図を書き出します。`index.html` をダブルクリックすれば見られます。
- ソースは `Assets/Scripts/Editor/LineArt/` にあります。見る向きは斜めの 4 方向（45/135/225/315°）です。
- アクリルカバーは図から外します。外す条件は、KMXTool でカバーとして登録した物か、CAD の標準品名が「カバー」で材質がアクリル系の物です。
- HMX との連携では、部品を CAD のパスで開けます（`index.html?part=<パス>`）。HMX の電気部品リストにアセンブリのパスを書いてもらう前提です。
- 書き出しは KMXTool からもできます。

**新しい製番を作る流れ**（正本は [docs/新しい製番を作る流れ_引継ぎ.md](../新しい製番を作る流れ_引継ぎ.md)、[kmx-new-prod-pipeline.md](memory/kmx-new-prod-pipeline.md)）
- KMXTool の「初期プロジェクト作成」で、次をまとめて行います。
  - SolidWorks からプレハブへの変換
  - Addressables の作成
  - KMXTool のプロジェクトの作成
  - 実行ファイルの作成
- 年度と製番から、製番名と機番を社内サーバーから引きます。
- プレハブの変換には、ライセンスのある PC が要ります。
- Unity が開いていれば、開いている Unity で受けます（KmxToolBridge）。開いていなければ、画面なしで Unity を起動します。
- 図面が変わった時は「アプリケーション書き出し...」で作り直します。

**起動の速さ**（[kmx-startup-assembly-load.md](memory/kmx-startup-assembly-load.md)、[kmxtool-project-load-speed.md](memory/kmxtool-project-load-speed.md)）
- KMX.exe の起動が遅いのは、DLL の読み込みが主な原因です。ネットワークドライブから起動すると数倍遅くなります。
- 対策として、起動中の画面を出す `KMXLauncher.exe` を作りました。ソースは `Tools/KMXLauncher` です。
- KMXTool でプロジェクトを開くのを 15 秒から 2.4 秒に速くしました。

**リニア**（[kmx-linear-point-check.md](memory/kmx-linear-point-check.md)）
- Ctrl+Shift を押している間、ポイントの位置と処理中の時間を出します。
- TP に入らない件を直しました。
- KMXTool のリニアの画面で、ポイントの位置を図の上で動かして設定できるようにしました。

**ロボット**（[kmx-robot-plate-head-rule.md](memory/kmx-robot-plate-head-rule.md)）
- アーム先端のプレートは、ロボットの定義の図番で探します。無ければヘッドのユニットを使います。
- MPX-R2 を追加しました。

## セッション 2：このセッション（9 月〜11/13）

長く続いたセッションです。主な話題は次のとおりです。

**外部通信の応答の遅れ**（[kmx-external-response-thread.md](memory/kmx-external-response-thread.md)）
- PLC 側で、シリンダの完了 IO が遅れて詰まりと判定されていました。対策として、通信と開始・完了の判定を描画から切り離し、専用のスレッドで回すようにしました。
- Direct Com Info の画面に、応答時間の表を出しました。
- 11/13 に、MC プロトコルの書込を、値が変わったブロックだけにしました（876210e）。それまでは 1 周ごとに書込ブロックの数だけ往復していて、+40〜60ms 遅れていました。**実機ではまだ確かめていません。**

**リニアの計算シミュレーションと最適化**（KMXTool。[kmx-linear-calc-sim.md](memory/kmx-linear-calc-sim.md)）
- 3D を回さずに、リニアの能力とネックを計算します。最適化では、ムーバーの台数、バッファ、位置、速度の案を出します。
- 計算は、KMX の MotionLinear を写して作っています。**MotionLinear を変えたら LinearSimulator も合わせてください。**
- 11/13 のプッシュで次を入れました。
  - PP の補給（補給までの回数・補給時間）
  - 等速で進み続けるムーバーが前のムーバーを追い越して 1 周する不具合の修正
  - 「ネック」のタブ

**ほかの話題**（それぞれメモリに詳しく書いてあります）
- 描画とスクリプトの負荷：PlayerLoop を 101.69ms から 16.63ms に下げました（[kmx-performance-profiling.md](memory/kmx-performance-profiling.md)）。
- 描画解像度（Render Scale）の設定を足しました。
- ロボットの定義ファイル（RobotModels.json）と、それを編集するアーティファクトがあります。
- 2 軸アームと MPX-R6 を、共通の軸で回すようにしました。
- 回り続ける軸を直しました。
- 2 つの製番のプロジェクトを統合する時は、プレハブの初期オフセットの扱いに注意が要ります（[kmx-project-merge-prefab-offset.md](memory/kmx-project-merge-prefab-offset.md)）。
- KMXTool で、MMS を使わずに直接通信の設定を編集できるようにしました。
- ROS2 の経路計画（WSL）では、次の問題を扱いました。
  - ポート 10000 の取り合い
  - 再接続で受け口が落ちる件
  - CPU の負荷
- PC が重い件：Defender、SKYSEA、CPU のクロックが下がったままになる件、SenseNdr が異常終了を繰り返す件を調べました（[pc-heavy-defender-monitor.md](memory/pc-heavy-defender-monitor.md)）。

## セッション 3：11/14〜12/10

この間の作業は、機能ごとに [docs/作業状況_引継ぎ.md](../作業状況_引継ぎ.md) にまとめてあります。大きな物だけ並べます。すべてプッシュ済みです。

- **モータ負荷・干渉チェック・可動範囲・ロボットのマニュアル**（作業状況 1〜7 章、[kmx-part-mass-metadata.md](memory/kmx-part-mass-metadata.md)、[kmx-interference-exmech.md](memory/kmx-interference-exmech.md)）
- **DXF のタイムチャート**（作業状況 8・10 章、[kmx-feeder-loop-dxf.md](memory/kmx-feeder-loop-dxf.md)）
  - フィーダーの速度波形、重なる波形をベルトとして読む、進度（末尾 2 桁）が変わっても割付を残す
  - 「Tb=」の減速度、回転の「deg/s^2」を読む
  - 「更新」は割付先と違う時だけ押せる。詳細に「割付先との違い」。更新でタグを残す
- **加減速の指定をユニットごとに**（G／時間／deg/s²。KMX の acl 2 ＝角加速度）
- **寸法から作る段ボール・吸盤で開く・フラップを当たって折る**（作業状況 9 章）。段ボールのログは `CardboardBoxScript.isLog`（既定は出さない）
- **内部処理の時計を仮想時間に**（`ComInner.useVirtualTime`。物理の 1 ステップ＝20 ms × 倍率。負荷で受け渡しの位置がばらつかない）
- **ADS（Beckhoff TwinCAT 3）の直接通信**（[kmx-ads-twincat.md](memory/kmx-ads-twincat.md)。TwinCAT 実機では未確認）
- **EtherNet/IP のタグ名・Excel の一括入出力・1 台の PLC を 2 つの機番で使う**（[kmx-eip-logix-tagnames-and-excel-io.md](memory/kmx-eip-logix-tagnames-and-excel-io.md)、[kmx-one-plc-two-mechs.md](memory/kmx-one-plc-two-mechs.md)）
- **リニア**：園田さんのシャトル制御（位置タグで置く、PR #3）。第 2 段階の第 1 段＝ムーバー（ヘッド）がワークを拾って運ぶ（[kmx-linear-unit-structure.md](memory/kmx-linear-unit-structure.md)）
- **他の人の PR**：新名さん（動作ユニット情報の列、KMXTool の起動後の前面）、園田さん（シャトル制御）。中身を読み、ビルドを確かめてからマージしている

## まだ確かめていない事・決まっていない事

最新の一覧は [memory/kmx-pending-items.md](memory/kmx-pending-items.md) の先頭（12/10 の残り）です。主な物：

| 項目 | 状態 |
|---|---|
| ADS（TwinCAT 3） | TwinCAT の実機で、ルートを登録してつながるか |
| リニアの第 2 段階 第 1 段（運ぶ） | Unity で、ムーバー（ヘッド）にワークが載って一緒に回るか。複製したムーバーの中のヘッドは今は動かない |
| リニアの第 2 段階 第 2 段・第 3 段 | 未着手（ポイントでの生成・削除・受け渡し／形での衝突・干渉チェック） |
| シャトル制御（PR #3） | Unity・画面でまだ確かめていない。通信断の判定（1 秒固定）を周期に合わせる案は保留 |
| 干渉チェックの Calculate を揃うまで押せない | Unity でまだ確かめていない |
| DXF の読み直し | フィーダー1 の減速度・回転の deg/s²・充填ロボット X/Z の 0.32G は、読み直して適用・書き出すまで反映されない |
| スイムレーン図 | 「分かりにくい」（12/10 田中さん）。どこが分かりにくいかを聞いて直す |
| システムレコーダーの映像を内部処理でも | 残項目のまま |

## 1 台の PLC を 2 つの機番で使う時の直し方（12/3 に作った。下は当時の調べ。今の作りは [kmx-one-plc-two-mechs.md](memory/kmx-one-plc-two-mechs.md)）

**どういう時の話か**：2 つの機番（例：G822 と G823 を統合したプロジェクト）が、同じ PLC（IP とポートが同じ）に直接通信でつながる時です。

### 今どうなっているか

- **KMXTool の書き出し**（KMXTool リポジトリの `KMXTool/Setting/KMX/KmxPostgres.cs` 62〜84 行）
  - 直接通信のつなぎ先を IP とポートでまとめます。
  - 2 つの機番のタグが同じ IP とポートなら、つなぎ先は 1 つになり、両方の機番のタグが入ります。
  - つなぎ先の機番（mechId）は、最初に見つけた機番だけになります。
- **KMX の読み込み**（[ParameterLoader.cs:2450-2480](../../Assets/Scripts/Common/ParameterLoader.cs)）
  - つなぎ先 1 つにつき、通信を 1 つ作ります。
  - データ交換の設定は、つなぎ先の機番の分だけを読みます。
- **結果**
  1. 通信は 1 本で、両方の機番のタグを読み書きします。PLC への接続は 1 本でよいので、ここは問題ありません。
  2. **2 つ目の機番のタグも、1 つ目の機番として登録されます。** [ComProtocolBase.cs](../../Assets/Scripts/Com/ComProtocolBase.cs) の `SetDbData`（1415 行）と `SetDbPointer`（1458 行）が、`dataExchange.mechId` を使うためです。2 つ目の機番のユニットは、自分の機番でタグを探すので見つかりません。そのため IO が届かず、動きません。
  3. **2 つ目の機番のデータ交換設定が読まれません。**
  4. 通信の名前（`Name`、69 行）は DB の IP とポートです。同じ DB の直接通信は全部同じ名前になるので、`FindByName`（94 行。応答時間の表で使う）は最初の通信を返します。これは、つなぎ先の PLC が別々の時も同じです。

### 直し方

KMXTool と KMX の両方を変えます。

1. **KMXTool**：書き出すタグごとに機番を持たせます。つなぎ先を IP とポートでまとめるやり方は変えません。
2. **KMX**：`SetDbData` と `SetDbPointer` で、タグの機番を使って登録・参照します。タグに機番が無い（古い書き出しの）時は、今までどおり `dataExchange.mechId` を使います。
3. **KMX**：`ParameterLoader` で、つなぎ先にある全部の機番のデータ交換設定を読み、通信に渡します。データ交換は機番ごとに回します。
4. **KMX**：`FindByName` で、IP とポートも比べるようにします。
5. 確かめ方：統合したプロジェクトで、2 つ目の機番のユニットが PLC の IO で動くかを見ます。古い書き出しのプロジェクトが、今までどおり動くかも見ます。

## 進め方の約束（前の担当と Claude の間で決めていた事）

- 返事は日本語。推測でなく、コードを読んで確かめる。
- コミットとプッシュは、頼まれた時だけ。コミットは 1 つずつ戻せる単位にする。
- `K:` ドライブ（社内の共有）は読むだけ。書き込まない。
- Unity を起動している間は、ProjectSettings を外から書き換えない（[unity-projectsettings-reload-trap.md](memory/unity-projectsettings-reload-trap.md)）。
- KMXTool のソースは UTF-8（BOM 付き）です。過去に Shift-JIS で壊した事があります（[kmxtool-encoding-caution.md](memory/kmxtool-encoding-caution.md)）。ただし BOM の無いファイル（DlgDxfUnitDetail.cs・DxfLink.cs・CmpPrmConveyor.cs など）もあるので、元のままにする。
- 他の人の PR は、中身を読み、今のブランチと合わせてビルドしてから、田中さんに聞いてマージする（マージコミットの形）。
- 12/10 から、前の担当の PC では「計画・確認は Claude のメインのセッション、コードの変更は別の Claude セッション（kinetic-machine-explorer-cb）」に分けていた（[delegate-coding-to-cb-session.md](memory/delegate-coding-to-cb-session.md)）。別の PC で同じにするかは、その PC の人が決める。
- 大きなテストデータは、KMXTool のリポジトリ（非公開）に一時的なリリースとして上げ、受け取ったら消す。
