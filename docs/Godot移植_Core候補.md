# Godot 移植：Core に移せるコードの下調べ

2026-12-12 unity-コーダ君。計画は `godot-port` の `docs/Godot移植_計画.md`。今回はコードを変えず、調べただけです。

## 0. 数え方

- 対象：`Assets/Scripts` の C#。`Editor/`（14 ファイル・6,815 行）を除いた 240 ファイル・110,779 行です。Editor を入れると 254 ファイル・約 11.7 万行になります。
- サードパーティ（MetaXR・InteractionSDK・Plugins）は `Assets/Scripts` の外なので、もともと入っていません。
- 分け方（コメントと文字列を除いてから、型の名前で見ました）：
  - **A**：UnityEngine を使っていない。そのまま Core に移せる。
  - **B**：Unity のうち、数学（Vector3・Quaternion・Mathf・Matrix4x4・Bounds など）とログ（Debug）だけを使っている。
  - **C**：MonoBehaviour・Transform・GameObject・UGUI・TextMeshPro・Physics・Mesh・Material・PlayerPrefs・Application・Time・コルーチン・XR／OVR などを使っている。
- 気を付ける所：
  - 型の名前で数えたので、親のクラスから受け継いだ `transform.position` や `model.transform` のような使い方は数に入っていません。
    - 例：`ExMechLeverInfo` は B に出ますが、ExMechInfo から受け継いだ Transform を 16 か所で触っています。実際は「C だが計算を抜き出せる」側です。
  - A／B でも、C のファイルにある型（`UnitSetting`・`GlobalScript`・`ComProtocolBase` など）を使っている物は、その型を先に Core に移さないと移せません。付録の表に「C の型に依る」として書きました。

## 1. フォルダごとの A／B／C の行数

「C のうち抜き出せば B」は、計算の部分を分ければ B になる C のファイルの行数の合計です。ファイル全体の行数で数えているので、Core に行くのはその一部だけです。

| フォルダ | ファイル | A | B | C | C のうち抜き出せば B |
|---|---:|---:|---:|---:|---:|
| Kinematics | 52 | 0 | 325 | 29,153 | 14,046 |
| Com | 40 | 609 | 5,941 | 15,220 | 4,900 |
| Common | 27 | 102 | 0 | 12,780 | 3,535 |
| Canvas | 24 | 0 | 22 | 10,761 | 0 |
| Devices | 14 | 0 | 32 | 7,279 | 0 |
| Interference | 7 | 0 | 1,491 | 5,343 | 4,623 |
| TimeChart | 11 | 0 | 1,071 | 4,930 | 1,582 |
| KssColliderBuilder | 5 | 0 | 1,608 | 3,886 | 1,176 |
| SystemRecorder | 42 | 4,199 | 0 | 0 | 0 |
| Obect | 3 | 0 | 0 | 2,113 | 0 |
| （直下） | 4 | 0 | 0 | 1,820 | 0 |
| Collision | 4 | 0 | 0 | 794 | 0 |
| EmuClock | 1 | 602 | 0 | 0 | 0 |
| Camera | 2 | 0 | 0 | 579 | 0 |
| Parts | 4 | 6 | 99 | 14 | 0 |
| **合計** | **240** | **5,518** | **10,589** | **94,672** | **29,862** |

読み取れること：

- そのまま移せる **A は 5.5 千行（5%）**、数学とログを直せば移せる **B は 1.1 万行（10%）** です。残りの **85% は C** です。
- A の大部分は SystemRecorder（記録ファイルの読み）と EmuClockConn です。
- B は通信の各プロトコル（ComAds・ComEthernetIP・ComMcProtocol・ComMicks・ComOpcUA）、干渉の計算（InterferenceMath・InterferenceCache）、KssColliderHullReducer、タイムチャートの履歴の組み立てです。
- C のうち、計算を分ければ Core に行く所があるのは約 3 万行です。主に Kinematics（機構・動作・ロボット）、干渉、通信、AppParameter です。
- Canvas・Devices・Obect・Camera・Collision・UI の部分は、Godot で作り直しになります。

## 2. Core に移す時の境目（どのクラスを分けると、計算が Unity から離れるか）

全体の考え方：Unity の側に残すのは、次の 3 つだけにします。

- シーン（Transform・GameObject）から値を読んで、Core の入力（点・軸・角度の数値）にする所
- Core の出力（角度・位置）をシーンに書く所
- 画面

Core は数値を受け取って数値を返すだけにします。ログ・時刻・設定・ファイルの場所は、差し替えのしくみ（インターフェース）で外から渡します。

### 2.1 機構（ExMech）

今の形：`ExMechInfo`（基底）が GameObject（workSpace・calcSpace・axisInfos[].model）を持ち、各機構の `Initialize`（軸を決める・試す）と `RenewPos`（毎フレーム解いて Transform に書く）が 1 つのクラスに入っています。

分け方の案：

| Core に移す（数値だけ） | Unity／Godot に残す |
|---|---|
| `ExMechSwingInfo.Geom`・`TryAxis`・`Trial`・軸の候補の並べ方（AxisCand・RadialDev・SameRank） | スロットのモデル・回転中心から A・C・J の点と回る軸の候補を読む（TryGetSlotPoint・ApplyPivot） |
| `ExMechPistonCrankInfo.Geom`・`TryAxis`・死点の判定 | 同上 |
| `ExMechBranch`（解の枝の選び方）、`ExMechReport`（ログを 1 行にまとめる） | `ExMechReport` の出し先（Debug.Log／GD.Print） |
| `ExMechDiag.Candidates`・`Label`（姿勢＝Quaternion の一覧から軸の候補を作る） | `ExMechDiag.AddFrames`（Transform から姿勢を集める）・`Save`／`Restore` |
| `ExMechParallelLinkInfo.LinkSim`・`SolvePlate`・表（BuildTable の計算） | `SolveCurrent` で各部の Transform に書く所 |
| スライダークランク機構・ゼネバ機構・レバー機構の解き方 | `ExMechScript`（MonoBehaviour。主軸の値を読む・書く） |

- 境目のクラス：機構ごとに `XxxSolver`（Core）と `XxxInfo`（エンジン側）に分けます。
  - Solver は「初めの点・軸・可動範囲」を受け取り、`Solve(主軸の値) → 各部の角度` を返します。
  - Info は、Transform から Solver の入力を作り、出力を Transform に書くだけにします。
- 今の `Geom`・`TryAxis` は、もう static で、Transform を触りません。揺動機構とピストンクランク機構は、ほとんどそのまま切り出せます。

### 2.2 通信（Com）

- 各プロトコル（ComAds・ComEthernetIP・ComMcProtocol・ComMicks・ComOpcUA）は B です。Unity から使っているのは Debug だけです。ただし、次の 3 つに依っています。
  - 基底の `ComProtocolBase`（C。2,201 行）
  - タグの置き場の `GlobalScript`（C）
  - 設定の型の `AppParameter`（C）
- `ComProtocolBase` を 2 つに分けます。
  - Core：ソケット・送受信の周期・フレームの組み立てと読み・応答の統計（`ResponseStats` は既に A）
  - 画面：接続状態の文字（TextMeshProUGUI の txtPing・txtConnected・txtCycle）・キー入力・直接通信の Canvas
- タグの置き場を Core の `TagStore`（今の `ITagCom` は A）にし、GlobalScript はそれを持つだけにします。
- コルーチン＋UnityWebRequest の物（ComMongo・ComMqtt・ComRedis・ComPostgres・ComOpcUaApi・ComMicksApi）は、async／HttpClient に直せば Core に移せます。Application は保存先のパスを外から渡すだけです。
- `EmuClockConn`・`SimClock`・`CipTagPath`・`ResponseStats`・FANUC の書き出し（FanucCsvExporter・FanucLsExporter）は A です。

### 2.3 モータ負荷（MotorLoad）

- `MotorLoadMonitor`（4,340 行）に、次の 3 つが 1 つのクラスで入っています。
  - Transform からの位置の記録
  - トルク・慣性の計算（Track・Blob・RobotGroup）
  - 画面（BuildPanel・BuildRows・グラフ）
- 分け方：
  - Core：`MotorLoadCalc`。時刻ごとの位置・角度の配列と、駆動の設定（DriveCatalog・DriveOverride）を受け取り、トルク・回転数・一番大きい点を返す。
  - エンジン側：`IJointProbe`（Transform で関節を読む）で記録する所と、画面。
- `DriveCatalog`（592 行）は `Application` のパスだけが Unity です。パスを外から渡せば A になります。

### 2.4 タイムチャート（TimeChart）

- 履歴の組み立て（`HistoryDataBuilder`・`SysRecHistoryBuilder`・`MachineTimeChart`）は B です。ただし、使う型が C のファイルの中にあります。
  - `TimeChartController`（MonoBehaviour）の中：`HistorySample`・`HistoryChannel`・`CylinderDef`・`MechanismDef`
  - `AppParameter` の中：`TimeChartDevice`・`TimeChartData`
- これらの型を別のファイル（Core）に出せば、組み立ては Core に移せます。
- `TimingChartData` は ScriptableObject をやめれば A になります。
- SystemRecorder（記録ファイルの読み・4,199 行）は全部 A です。
- 表示（`TimingChartView` 2,700 行・`WaveformRenderer` の GL 描画）は Godot で作り直しです。

### 2.5 干渉チェック（Interference）

- `InterferenceMath`（558 行）と `InterferenceCache`（933 行）は B です。ただし、次の型を使っています。
  - `InterferenceMonitor`（MonoBehaviour）の中の `Link`・`Part`・`Driver`
  - `PartShapeBuilder` の中の `PartShape`・`CachedShapes`
- これらの型を外に出せば、Core に移せます。
- `InterferencePotential`（961 行）は Transform 1 か所・Application 1 か所だけなので、ほぼ B です。
- メッシュから形を作る所（`PartShapeBuilder`）は、頂点と三角形の配列を作るまでがエンジン側、その先が Core です。
- `KssColliderHullReducer`（1,608 行）は B で、C の型に依りません。

### 2.6 共通の土台：AppParameter

- `AppParameter.cs`（2,166 行）はデータの型の集まりです。Unity は GameObject の参照（`unitObject`・`moveObject` など 12 か所）だけです。
- 通信・タイムチャート・設定の読み込みの多くがこの型を使うので、ここを分けるのが一番効きます。
- 案：データの部分は Core に移します。GameObject の参照は、エンジン側の対応表（ユニット → ノード）か partial class の Unity 側の半分に移します。
- 影響が大きいので、移す時期は unity-プランちゃんと決めます。

## 3. 最初に Core に移す順番の案

0. **下準備（小さく、全部の前提）**
   - Core の数学の型（4 章）・ログ・時計・設定の差し替えのしくみを作る。
   - `dotnet test` の枠を作る。
   - Unity の `file:../Core` の読み込みを、A のファイル 1 つ（`ResponseStats` か `CipTagPath`）で確かめる。
1. **揺動機構の解き方（ExMechSwingInfo の Geom・TryAxis・軸の並べ方）。計画のとおりで妥当です。** 理由：
   - Geom・TryAxis が既に static で Transform を触らず、Vector3・Quaternion・Mathf だけで書けています。
   - 787 行と小さく、一緒に移す物は `ExMechBranch`・`ExMechDiag.Candidates`・`ExMechReport` だけです。
   - 答えの分かっている試験が作れます。7603 シート上側ストッパーの「回る軸 ワールド Z・0→74.6°・半径方向 54.5°（違う軸は 30.2°）」と、これまで JS で確かめた形（7603 に近い形・死点の近くの形）です。
   - 4 章の数学の型を、本物の計算で確かめられます（Quaternion.AngleAxis・SignedAngle・ProjectOnPlane など）。
   - 気を付ける所：`Initialize` の中で、Transform から点を読む所と解く所が混ざっています。最初は「Geom・TryAxis・並べ方」だけを移し、Initialize はエンジン側に残します。
2. ピストンクランク機構。揺動機構と同じ作りなので、分け方の型が正しいかを確かめられます。その後、スライダークランク機構・レバー機構・ゼネバ機構・並行リンク機構（LinkSim・SolvePlate）の解き方。
3. 干渉の計算（InterferenceMath・InterferenceCache・KssColliderHullReducer）。B で、依る型を出すだけです。
4. AppParameter のデータの型の分離。通信・タイムチャートの前提です。
5. タイムチャートの履歴の組み立てと SystemRecorder（A）。
6. 通信（ComProtocolBase を分ける・TagStore）。
7. モータ負荷の計算（MotorLoadCalc）。

### 3.1 後日：リニア（MotionLinear）とバケット（AxisMotionBase）の案

2026-12-14 に田中さんが「今リニアもバケットもないので後日にしましょう」と決めたので、案だけ残します。調べた時点は 53378aa です。

**分け方**
- **MotionLinear（3,402 行）**：ムーバーの動きとポイントの処理は、エンジンに依りません。ここを Core に移せます。
- **AxisMotionBase（3,655 行）**：ほとんどがシーンの物を扱うので、Unity に残します。シーンの物とは、部品の付け替え・バケットの物・ワークの付け外し・プッシャ・干渉です。移すのは、経路の形と、経路の上の位置を出す計算だけです。

**移す順**（コミットは分けます）

① **設定の型を `Kmx.Core.Settings` に移す。**
   - 対象：`LinearSetting`（ポイントなど）と、`BacketSetting`（PathElement・ループ長・開始位置のオフセット・倍率）。
   - 6332cdf と同じやり方で、JSON の名前と並びは変えません。移す前と後の JSON を比べます。

② **リニアの計算を `Kmx.Core.Motion.LinearPlan`（仮の名前）に移す。**
   - 移す物：
     - 速度カーブ：`GenerateProfile`・`MotionPoint`
     - ムーバーの動き：`SetMotion`・`RenewPosition`（前のムーバーに当たる所も）・`GetPosition`
     - 停止ポイント：`StopPoint`
     - ポイントの処理：`PointInfo.RenewProcess`（処理・補給・TP/TPE/MTP/MTPE）
     - ポイントの判定とムーバーの割り当て：`FixedUpdate` の中で、時間を分けて回す所
     - ポイントの作り方：`CreatePointInfo`・`InitPosition`
   - 受け渡し：
     - Core に渡す物：サイクル [ms] と、タグの値を引く関数。
     - Core が返す物：ムーバーの位置（ループの上の距離 m）と、完了タグに出す値。
   - Unity に残す物：
     - タグの読み書き
     - ムーバーの物と姿勢
     - 状態の玉・マーカー・経路の線
     - ワークを運ぶ所
     - シャトル制御（位置タグの所に置くだけ）
   - 名前：`CanvasMenuActUnitScript` は `MotionLinear.MoverInfo`・`PointInfo` を読みます。Unity 側には同じ名前の型を、Core の型から派生させて残します。

③ **経路の計算を `Kmx.Core.Motion.PathGeometry`（仮の名前）に移す。**
   - 移す物：
     - 2D の外形：`ConvexHull2D`・`OffsetOutline`・`FindTangent`・`Centroid`・`NearestIndex`・`To2D`・`To3D`
     - 中心線：`ClusterToCenterLine`
     - 長さの換算：`LoopScaler`
     - 経路の上の位置と向き：`GetPositionOnLoop`・`GetPositionOnPath`・`GetLinearPositionOnPath`
   - `CreatePathPointsFromElements` は分けます。Transform から点を集める所は Unity に残し、点の並びから経路を作る所を Core に移します。

④ **AxisMotionBase の残りは Unity に残す。**
   - `RenewMoveDir`（軸の番号から向きを決めるだけ）だけは、Core に小さな関数を足します。

**確かめ方**
- 7603 には、バケットとリニアのユニットがありません。
- 先に、試験の数字を書き出す仕組みを足します。
  - `linear_<ユニット>.json`：フレームごとのサイクル・タグの値・ムーバーの位置・完了タグ
  - `path_<ユニット>.json`：経路の点・全長・決まった距離ごとの位置と向き
- リニアかバケットのある案件（田中さんが選ぶ）を 1 度再生してもらい、その記録を移す前の答えにします。
- 確かめるのは 2 通りです。記録と比べることと、移す前のコードと Core をビットまで比べることです。MotionInternal（53378aa）と同じやり方です。

### 3.2 内部の時計の動き（UnitTimeline）と、時刻の決まり（2026-12-14）

Godot で KMX と同じ時刻の動きを出すため、`Kmx.Core.Motion.UnitTimeline` を作りました。ComInner.RenewData と MotionInternal.Tick をそのまま写した物です。

- 引数：
  - 刻み（fixedDeltaTime・timeRate。ComInner と同じく端数を持ち越して整数 ms で進める）
  - ComInner とユニットの順（ComFirst・UnitFirst）
  - 曲線の経過時間の数え方（StepTime・Due）
- 確かめ：7603 の記録（7603_after_core の timeline_R8120.json）と、StepTime・ComFirst・20 ms 刻みで、601 ステップ・19,232 個がビットまで同じです。
  - 0 の符号は記録に残らない（Unity の Mono の "R" は −0 を "0" と書く）ので見ていません。

時刻の決まり（田中さんが決めた形 C）：

- 刻みは 20 ms のまま（ProjectSettings の Fixed Timestep 2822399/141120000 秒）。
- 内部の時計の時、曲線の経過時間は、見つけたステップの時刻ではなく、その動作の予定の時刻（ComInner の due）から数えます。
  - ComInner は開始タグを ON にする時に due を覚え、OFF にする時に消します。
  - ユニットは、見つけたステップから動きます。
  - こうすると、どのステップの位置も、1 ms 刻みの理想の動き（MotionPlan.BuildCycle。干渉の見張り・モータ負荷と同じ）をその時刻で読んだ値になります。
- 初めの予定は時刻 0 から決めます。読み込みの後の最初の更新（19 ms）より前の予定（trg 0 など）も、1 サイクル目に入ります。
- 外部の時計（PLC など）・記録の再生の時は、今までどおり見つけた時刻から数えます。
- 完了タグ → 次の動作の開始タグは、20 ms の粒のままです。
  - 前の動作の終わり（完了タグが ON になったステップ）より次の予定が前か同じステップにある時は、次の動作は開始タグが ON になったステップで見つかります。予定の時刻から数えるので、曲線の途中から始まります（理想の動きは、前の動作の終わりの次の 1 ms から始めます）。
  - 動作どうしが重ならない設定なら起きません。
- 1 サイクル目：ComInner は、動作設定の並びの 0 番から順に始めます。並びの初めの物より前の時刻の動作が後ろにあると（例：a0 が 2950、a1 が 4050＝次のサイクルの 50）、1 サイクル目ではその動作は前の動作の後になります。
  - BuildCycle（1 サイクル目から全部の動作を trg で始める）とは、ここだけ違います。2 サイクル目からは同じです。
  - KMX の決まりの方を正とします。干渉の見張り・モータ負荷は 2 サイクル目を使うので、影響しません。
  - 7603 では、シート2枚目ストッパー・上内フラップ折り上下・上流上内フラップ折り・下流上内フラップ保持の 4 つです。

FixedUpdate の順：

- Unity では、同じ順位の物どうしの順は決まっていません。読み込みの順・シーンで変わり得ます。
- そこで、ComInner を `[DefaultExecutionOrder(-100)]`（どのユニットよりも先）、ExMechScript を `[DefaultExecutionOrder(100)]`（ユニットの後）にしました。
  - ユニットは毎ステップ、経過時間を ComInner の時刻（サイクルタグ）から読みます。ユニットが先に回ると、前のステップの時刻を読んで 20 ms 遅れます。
  - 拡張機構がユニットより先に回ると、主軸を 1 ステップ遅れて読みます。
- 7603 の記録では、もともとこの順でした。ユニットの動き始め 193 回がすべて開始タグの ON の 20 ms 後で、拡張機構の部品は主軸と同じステップで動いていました。なので、動きは変わりません。
- 順は EmuTimeLink（−32000）→ ComInner（−100）→ ユニットなど（0）→ ExMechScript（100）→ モータ負荷・DANMEN（10000）→ 干渉の見張り（10001）→ 履歴・KmxEval（32000）です。

## 4. Unity の型の置き換え方と座標の向き

### 4.1 型

案：**Core に、Unity と同じ名前・同じ意味の小さな型を持つ。** 中身は System.Numerics か float で書きます。

```csharp
namespace Kmx.Core.Math
{
    public struct Vec3 { public float x, y, z; /* Dot・Cross・Normalize・ProjectOnPlane・Angle・SignedAngle・Distance・magnitude・sqrMagnitude・zero/right/up/forward … */ }
    public struct Quat { public float x, y, z, w; /* AngleAxis（度）・Inverse・* Vec3・* Quat・ToAngleAxis・Angle … */ }
    public static class KMath { /* Mathf と同じ：Deg2Rad・Rad2Deg・DeltaAngle・Clamp・Clamp01・Approximately・… */ }
}
```

- 移すファイルの頭に `using Vector3 = Kmx.Core.Math.Vec3;` のような別名を書けば、本文はほとんど書き換えずに済みます。Unity 版の結果との突き合わせもしやすくなります。
- System.Numerics をそのまま使わない理由：
  - 角度の単位（ラジアン）が違います。
  - Unity にある関数（AngleAxis・SignedAngle・ProjectOnPlane・DeltaAngle・ToAngleAxis）がありません。
  - Quaternion を掛ける向き（Transform と Concatenate）が違って間違えやすいです。
  - 中身の計算に System.Numerics を使うのは構いません。
- 精度は float のままにします（Unity も Godot も既定は float。同じ結果を比べるため）。
- 変換はエンジン側だけに置きます。
  - Unity 側：`ToCore()`・`ToUnity()` の拡張メソッド（Core の外、Unity のアセンブリに置く）。
  - Godot 側：`ToCore()`・`ToGodot()`（4.2 の向きの変換を入れる）。
- ログ：`IKmxLog`（Info・Warn）を Core に置き、Unity は Debug.Log、Godot は GD.Print・GD.PushWarning に繋ぎます。`ExMechReport` はそのまま Core へ移せます。
- そのほか：
  - `Time.unscaledTime` は `IClock` にします。
  - `PlayerPrefs` は `ISettingsStore` にします。
  - `Application.persistentDataPath` などはパスを引数で渡します。
  - コルーチンは async にします。
  - `[SerializeField]` は Core では使いません。設定は普通のフィールドか JSON にします。

### 4.2 座標の向き（左手系と右手系）

- Unity：左手系・+Y が上・+Z が前。Godot：右手系・+Y が上・−Z が前。
- 案：**Core は Unity と同じ座標（左手系）のまま計算し、変換は Godot 側の境目（ノードに読み書きする所）の 1 か所だけで行う。**
  - Core の中に座標の向きの判断を入れません。機構の「回る向き」「ずれの符号」などの式は、Unity 版と同じ数字になります。Unity 版の試験の答えをそのまま Godot 版に使えます。
  - KMXTool のプロジェクトの JSON・動作設定（回る軸・dir・オフセット）・機構の向きは、Unity の座標で書かれています。データを書き換えずに済みます。
- 変換の式（Z を反転する場合）：
  - 位置・向き：`(x, y, z) ↔ (x, y, −z)`
  - Quaternion：`(x, y, z, w) ↔ (−x, −y, z, w)`（鏡に写した回転）
  - 回る軸と角度：軸を `(x, y, −z)` にして、角度の符号を逆にします。
  - オイラー角（localEulerAngles）は、Quaternion に直してから変換します。成分ごとに符号を変えると、回す順（Unity は Z→X→Y）で間違えます。
- 気を付ける所：
  - Godot は GLB を glTF の座標（右手系）で読みます。Unity のプレハブと同じ機械を GLB で出す時、どの軸で反転したかは書き出し方（Unity から出すか、KMXTool の GLB か）で決まります。
  - 評価の時に、7603 で「ある部品のワールドの位置が、Unity と Godot で上の変換どおりに合うか」を最初に確かめます。反転の軸が X なら、上の式の z を x に替えます。
  - 変換を 1 か所にまとめておけば、ここを直すだけで済みます。

## 5. 付録：ファイルごとの分け

- 「C の型に依る」は、A／B のファイルが使っている、C のファイルにある型の名前です。
- C の行の右の欄は、Unity の型の主な物と回数です。計算を抜き出せる物は、その中身を書きました。
- 注意：B の `ExMechLeverInfo`・`CeilingArmRobot`・`MPS2-4AS`・`CanvasBaseScript`・`SwitchClickRelay`・`TagInfo` は、MonoBehaviour や ScriptableObject のクラスを受け継いでいます。移すには、受け継ぎ元を分けてからになります。

| ファイル | 行 | 分け | 何に依るか・直すこと |
|---|---:|:-:|---|
| Camera/CameraController.cs | 504 | C | Time×6・SerializeField×4・EventSystem×4・MonoBehaviour×1・Transform×1 |
| Camera/StickLocomotion.cs | 75 | C | OVRInput×8・Time×5・Transform×2・RequireComponent×1・MonoBehaviour×1 |
| Canvas/CanvasBaseScript.cs | 22 | B | 数学・ログ：／C の型に依る：UnitSetting・BaseBehaviour・CommonFunction |
| Canvas/CanvasMenuActUnitScript.cs | 1357 | C | TextMeshProUGUI×47・GetComponentsInChildren×39・RectTransform×22・GameObject×18・Transform×10 |
| Canvas/CanvasMenuAnalysisScript.cs | 545 | C | Button×15・RectTransform×10・TMP_InputField×8・GetComponentInChildren×6・TMP_Text×6 |
| Canvas/CanvasMenuAssemblyScript.cs | 653 | C | GameObject×16・TextMeshProUGUI×9・RectTransform×6・StartCoroutine×6・GetComponentsInChildren×5 |
| Canvas/CanvasMenuBaseScript.cs | 685 | C | RectTransform×33・GetComponent×16・Image×8・PointerEventData×7・Transform×7 |
| Canvas/CanvasMenuDirectComScript.cs | 497 | C | RectTransform×21・GameObject×12・GetComponent×9・TextMeshProUGUI×8・GetComponentsInChildren×7 |
| Canvas/CanvasMenuInfoScript.cs | 766 | C | Button×24・GameObject×23・GetComponentsInChildren×10・Instantiate×10・AddComponent×10 |
| Canvas/CanvasMenuSettingScript.cs | 498 | C | RectTransform×20・Toggle×18・GetComponentsInChildren×12・GetComponentInChildren×8・TMP_Text×7 |
| Canvas/CanvasMenuSliceScript.cs | 135 | C | Toggle×8・GetComponentsInChildren×5・Slider×2・TextMeshProUGUI×2・GetComponentInChildren×1 |
| Canvas/CanvasMenuSysRecScript.cs | 390 | C | TextMeshProUGUI×13・GetComponentsInChildren×13・Button×10・Slider×4・GameObject×3 |
| Canvas/CanvasMenuTimeChartScript.cs | 64 | C | GetComponentsInChildren×1・Transform×1・AddComponent×1・GetComponentInChildren×1・TextMeshProUGUI×1 |
| Canvas/CanvasMenuTimeScript.cs | 274 | C | GetComponentsInChildren×7・Button×6・TextMeshProUGUI×4・TMP_InputField×4・Toggle×2 |
| Canvas/CanvasPrefabInfoScript.cs | 848 | C | GameObject×12・Transform×10・Button×8・RectTransform×8・TextMeshProUGUI×5 |
| Canvas/Charts/LineChartScript.cs | 52 | C | MonoBehaviour×1・GetComponent×1・AddComponent×1・Time×1 |
| Canvas/InfoCanvasButtonScript.cs | 122 | C | TextMeshProUGUI×4・SerializeField×2・Sprite×2・Image×2・RectTransform×2 |
| Canvas/InfoCanvasScript.cs | 62 | C | Canvas×2・GetComponent×2・Transform×1・GetComponentInChildren×1・GameObject×1 |
| Canvas/KmxTooltip.cs | 157 | C | GetComponent×5・Canvas×3・RectTransform×3・GameObject×3・PointerEventData×3 |
| Canvas/KmxUiStyle.cs | 680 | C | Image×25・RectTransform×25・GetComponent×21・GetComponentsInChildren×13・Button×8 |
| Canvas/KmxWindows.cs | 265 | C | RectTransform×8・GetComponent×4・Canvas×3・PlayerPrefs×3・AddComponent×2 |
| Canvas/KmxWindowsDriver.cs | 140 | C | EventSystem×2・TMP_InputField×2・InputField×2・MonoBehaviour×1・GameObject×1 |
| Canvas/UnitIsolateView.cs | 108 | C | Renderer×2・Transform×2・FindObjectsByType×1・MeshRenderer×1・SkinnedMeshRenderer×1 |
| Canvas/UnitManualPanel.cs | 727 | C | RectTransform×18・AddComponent×15・TMP_Text×7・Toggle×6・Image×6 |
| Canvas/UnitRangeSweep.cs | 634 | C | Time×7・Material×5・Transform×5・Shader×4・MeshFilter×3 |
| Canvas/XRCanvasScript.cs | 1102 | C | Button×57・GameObject×35・GetComponentsInChildren×29・GetComponent×12・Transform×11 |
| Collision/IgnoreCollisionScript.cs | 6 | C | MonoBehaviour×1 |
| Collision/MachineInterferenceChecker.cs | 549 | C | MeshFilter×6・MeshRenderer×5・SerializeField×4・Material×3・GameObject×3 |
| Collision/ToolCollisionScript.cs | 73 | C | OVRInput×3・Collider×3・Rigidbody×2・MonoBehaviour×1・GetComponent×1 |
| Collision/WorkCollisionScript.cs | 166 | C | Material×5・MeshRenderer×5・Collider×3・GetComponent×2・Resources×2 |
| Com/CipTagPath.cs | 173 | A |  |
| Com/ComAds.cs | 1447 | B | 数学・ログ：Debug／C の型に依る：ComProtocolBase・PostgresSetting・KmxDirectData・DataExchangeSetting・GlobalScript |
| Com/ComBaseScript.cs | 280 | C | 抜き出せば B：SerializeField だけ |
| Com/ComEthernetIP.cs | 1542 | B | 数学・ログ：Debug／C の型に依る：ComProtocolBase・PostgresSetting・KmxDirectData・DataExchangeSetting・GlobalScript |
| Com/ComHmi.cs | 898 | C | Time×11・SerializeField×9・MonoBehaviour×1・Application×1・ScriptableObject×1 |
| Com/ComInner.cs | 737 | C | 抜き出せば B：内部通信の計算 |
| Com/ComMcProtocol.cs | 663 | B | 数学・ログ：Debug／C の型に依る：ComProtocolBase・GlobalScript・W |
| Com/ComMicks.cs | 1147 | B | 数学・ログ：／C の型に依る：ComProtocolBase・uniLongAllData・GlobalScript |
| Com/ComMicksApi.cs | 102 | C | UnityWebRequest×2・SerializeField×1・StartCoroutine×1・WaitForSeconds×1・Component×1 |
| Com/ComMongo.cs | 443 | C | Application×4・StartCoroutine×3・WaitForSeconds×2・ScriptableObject×2・SerializeField×1 |
| Com/ComMqtt.cs | 500 | C | SerializeField×5・Application×4・StartCoroutine×3・ScriptableObject×3・WaitForSeconds×1 |
| Com/ComOpcUA.cs | 211 | B | 数学・ログ：／C の型に依る：ComProtocolBase・PostgresSetting・KmxDirectData・DataExchangeSetting・GlobalScript |
| Com/ComOpcUaApi.cs | 501 | C | ScriptableObject×7・UnityWebRequest×4・Application×4・SerializeField×2・StartCoroutine×2 |
| Com/ComPostgres.cs | 533 | C | Application×4・ScriptableObject×4・StartCoroutine×3・UnityWebRequest×2・SerializeField×1 |
| Com/ComProtocolBase.cs | 2201 | C | 抜き出せば B：送受信・フレームの組み立て。画面（TextMeshPro）と Input を外す |
| Com/ComRedis.cs | 500 | C | SerializeField×5・Application×4・StartCoroutine×3・ScriptableObject×3・WaitForSeconds×1 |
| Com/Datas/DBSetting.cs | 258 | B | 数学・ログ：／C の型に依る：W |
| Com/Datas/KMXDBSetting.cs | 121 | B | 数学・ログ： |
| Com/Datas/UnitTagSetting.cs | 59 | B | 数学・ログ： |
| Com/DirectEmuSwitch.cs | 166 | C | 抜き出せば B：PlayerPrefs だけ（設定の読み書きを差し替え） |
| Com/EmuClockNotice.cs | 60 | C | Screen×2・MonoBehaviour×1・GameObject×1・DontDestroyOnLoad×1・AddComponent×1 |
| Com/EmuTimeLink.cs | 1393 | C | 抜き出せば B：時刻合わせの計算（MonoBehaviour の更新から外す） |
| Com/OpcUaTags.cs | 30 | B | 数学・ログ： |
| Com/ResponseStats.cs | 119 | A |  |
| Com/Ros2/ComRos2.cs | 709 | C | SerializeField×3・Application×3・GetComponent×2・Time×2・MonoBehaviour×1 |
| Com/Ros2/ComRos2Launcher.cs | 346 | C | SerializeField×8・Application×4・Time×2・MonoBehaviour×1 |
| Com/Ros2/ComRos2Obstacles.cs | 964 | C | SerializeField×25・Transform×15・Collider×8・GetComponentsInChildren×3・GetComponentInParent×3 |
| Com/Ros2/ComRos2PathPlanner.cs | 1899 | C | SerializeField×20・GetComponent×12・Time×10・FindObjectsByType×5・LineRenderer×4 |
| Com/Ros2/ComRos2PlanPanel.cs | 2427 | C | AddComponent×32・Button×21・RectTransform×20・TMP_Text×20・Image×15 |
| Com/Ros2/FanucCsvExporter.cs | 103 | A |  |
| Com/Ros2/FanucLsExporter.cs | 140 | A |  |
| Com/Ros2/IRos2PlanTarget.cs | 70 | C | GameObject×2・Transform×1・Collider×1 |
| Com/Ros2/ISafetyZoneSource.cs | 17 | A | C の型に依る：SafetyZoneSetting |
| Com/Ros2/JsonSafetyZoneSource.cs | 18 | A | C の型に依る：SafetyZoneSetting・GlobalScript |
| Com/Ros2/Ros2MotorLimits.cs | 39 | A |  |
| Com/Ros2/Ros2PlanTargetRegistry.cs | 152 | C | GetComponent×2・MonoBehaviour×1 |
| Com/Ros2/Ros2TrajCacheStore.cs | 123 | C | 抜き出せば B：Application のパスだけ |
| Com/Ros2/RosSafetyZoneSource.cs | 216 | C | Time×2・FindObjectsByType×2 |
| Com/Ros2/RosTcpConnectorTransport.cs | 246 | B | 数学・ログ：／C の型に依る：Ros2Trajectory・Ros2Obstacle・IRos2Transport |
| Com/WebSocket/KmxWebSocket.cs | 217 | B | 数学・ログ： |
| Common/AppParameter.cs | 2166 | C | 抜き出せば B：データの型。GameObject の参照（unitObject・moveObject など）を外せば A。多くの B が使う |
| Common/AppSettings.cs | 245 | C | 抜き出せば B：PlayerPrefs を設定の差し替えに |
| Common/BacketPathOverlay.cs | 187 | C | GameObject×3・Transform×3・MonoBehaviour×1・DontDestroyOnLoad×1・AddComponent×1 |
| Common/BaseBehaviour.cs | 171 | C | Collider×3・Time×3・MonoBehaviour×1・Coroutine×1・StartCoroutine×1 |
| Common/CommonDefine.cs | 186 | C | 抜き出せば B：SerializeField だけ |
| Common/CommonFunction.cs | 198 | C | Camera×3・GameObject×2・Destroy×2・Transform×1・GetComponentsInChildren×1 |
| Common/EdgeDetectionEffect.cs | 33 | C | Material×2・RenderTexture×2・Graphics×2・MonoBehaviour×1・Shader×1 |
| Common/EventManager.cs | 56 | C | GameObject×5・FindObjectsByType×1 |
| Common/EventPropagation.cs | 73 | C | GetComponentsInChildren×1 |
| Common/FloorAutoHide.cs | 66 | C | GameObject×2・Renderer×2・MonoBehaviour×1・DontDestroyOnLoad×1・AddComponent×1 |
| Common/HistoryRecorder.cs | 938 | C | 抜き出せば B：記録の形式（NativeArray は配列に） |
| Common/InputManager.cs | 996 | C | OVRInput×80・Button×38・GameObject×7・Time×7・GetComponentsInParent×4 |
| Common/ITagCom.cs | 20 | A |  |
| Common/KmxLoadingScreen.cs | 505 | C | RectTransform×10・GetComponent×6・GameObject×5・Texture2D×5・AddComponent×4 |
| Common/KssBaseScript.cs | 679 | C | Component×6・GameObject×3・Input×2・SerializeField×2・GetComponent×1 |
| Common/Lang.cs | 167 | C | TMP_Text×4・GameObject×2・FindObjectsByType×2・Application×1・FindFirstObjectByType×1 |
| Common/LangSweeper.cs | 100 | C | FindObjectsByType×2・MonoBehaviour×1・DontDestroyOnLoad×1・StartCoroutine×1・TMP_Text×1 |
| Common/MeshColliderUtil.cs | 29 | C | Mesh×1 |
| Common/ParameterLoader.cs | 3235 | C | GameObject×60・AddComponent×54・GetComponentsInChildren×23・Destroy×20・GetComponent×16 |
| Common/SimClock.cs | 68 | A | C の型に依る：EmuTimeLink |
| Common/UnitOperationView.cs | 1881 | C | Image×19・GameObject×13・RectTransform×13・Screen×12・GetComponent×11 |
| Common/UseTagBaseScript.cs | 14 | A | C の型に依る：KssBaseScript |
| Common/WebGlFpsDebug.cs | 70 | C | MonoBehaviour×1・GameObject×1・DontDestroyOnLoad×1・AddComponent×1・Time×1 |
| Common/WebGlHide.cs | 21 | C | MonoBehaviour×1・SerializeField×1・Application×1 |
| Common/WebGlLoadingBridge.cs | 60 | C | MonoBehaviour×1・GameObject×1・DontDestroyOnLoad×1・AddComponent×1 |
| Common/WorkAdjustPanel.cs | 641 | C | RectTransform×15・GameObject×10・TMP_Text×9・AddComponent×6・GetComponent×5 |
| Common/WorkOwnership.cs | 77 | C | GameObject×9 |
| DANMEN.cs | 72 | C | Gizmos×5・Shader×3・ExecuteAlways×1・MonoBehaviour×1・SerializeField×1 |
| Devices/CardboardBoxFlaps.cs | 1765 | C | Transform×12・MeshFilter×7・SerializeField×4・MeshRenderer×4・Gizmos×2 |
| Devices/CardboardBoxScript.cs | 974 | C | SerializeField×13・GameObject×8・Transform×7・Rigidbody×4・Material×4 |
| Devices/CardboardPartsScript.cs | 132 | C | BoxCollider×3・MeshCollider×2・GetComponent×2・AddComponent×2・GameObject×1 |
| Devices/CardboardScript.cs | 1010 | C | SerializeField×34・Rigidbody×3・Time×3・GameObject×2・AddComponent×2 |
| Devices/ConveyorScript.cs | 1488 | C | GameObject×18・MeshFilter×9・Time×7・LineRenderer×5・GetComponentsInChildren×4 |
| Devices/FlapShapeProgress.cs | 126 | C | RectTransform×7・GameObject×6・Image×6・GetComponent×5・Time×2 |
| Devices/LedScript.cs | 303 | C | Material×4・SerializeField×3・MeshRenderer×2・Shader×2・Destroy×2 |
| Devices/SafetyZoneScript.cs | 229 | C | GameObject×5・Shader×5・Material×4・GetComponent×3・MonoBehaviour×1 |
| Devices/SensorScript.cs | 130 | C | Collider×5・SerializeField×4・Material×4・MeshRenderer×2・Resources×2 |
| Devices/ShapeScript.cs | 194 | C | Shader×5・Material×4・AddComponent×3・Renderer×2・GetComponent×2 |
| Devices/SignalTowerScript.cs | 118 | C | Material×6・SerializeField×5・GetComponentsInChildren×5・Transform×5・GetComponent×5 |
| Devices/SuctionScript.cs | 338 | C | SerializeField×10・Rigidbody×4・GetComponentsInChildren×4・GetComponentInChildren×3・GetComponentInParent×3 |
| Devices/SwitchClickRelay.cs | 32 | B | 数学・ログ：／C の型に依る：KssBaseScript・SwitchScript |
| Devices/SwitchScript.cs | 472 | C | GameObject×8・SerializeField×5・FindObjectsByType×4・Material×3・Renderer×3 |
| EmuClock/EmuClockConn.cs | 602 | A |  |
| FieldScript.cs | 24 | C | GetComponentInChildren×1・GetComponentInParent×1・Destroy×1 |
| GlobalScript.cs | 1279 | C | GameObject×36・Resources×6・Application×5・GetComponentInChildren×5・Transform×4 |
| Interference/InterferenceCache.cs | 933 | B | 数学・ログ：Vector3・Matrix4x4・Bounds・Debug・Mathf／C の型に依る：Part・Link・Driver・PartShape・PartShapeBuilder |
| Interference/InterferenceMath.cs | 558 | B | 数学・ログ：Mathf・Vector3／C の型に依る：Pair・Kind |
| Interference/InterferenceMonitor.cs | 3048 | C | 抜き出せば B：InterferenceSetting・Link/Part/Driver の型（InterferenceCache が使う） |
| Interference/InterferencePanel.cs | 484 | C | RectTransform×16・Image×8・GameObject×7・GetComponent×7・TMP_Text×6 |
| Interference/InterferencePotential.cs | 961 | C | 抜き出せば B：Transform 1 か所・Application 1 か所だけ |
| Interference/InterferencePreview.cs | 236 | C | Time×6・Physics×4 |
| Interference/PartShapeBuilder.cs | 614 | C | 抜き出せば B：PartShape の型（メッシュから作る所は C） |
| Kinematics/2Axis/ArmRobot.cs | 520 | C | GameObject×10・Transform×6・Time×2・SerializeField×1・GetComponentsInChildren×1 |
| Kinematics/2Axis/CeilingArmRobot.cs | 34 | B | 数学・ログ：Vector3／C の型に依る：RobotType・ArmRobot |
| Kinematics/3Axis/MPX-RX/MPX-R2.cs | 452 | C | Transform×16・Time×2・GetComponentsInChildren×1 |
| Kinematics/3Axis/MPX-RX/MPX-R3.cs | 238 | C | GameObject×8・GetComponentsInChildren×1・Transform×1 |
| Kinematics/3Axis/MPX-RX/MPX-R3S.cs | 256 | C | GameObject×11・GetComponentsInChildren×1・Transform×1 |
| Kinematics/3Axis/MPX-RX/MPX-R6.cs | 647 | C | Transform×9・GameObject×8・Time×2・GetComponentsInChildren×1 |
| Kinematics/3Axis/MPX-RX/MPX-RX.cs | 225 | C | 抜き出せば B：関節の計算 |
| Kinematics/3Axis/MPX-RX/RobotAssemblyExport.cs | 163 | C | FindObjectsByType×1・Application×1・GameObject×1 |
| Kinematics/3Axis/Parallel/MPS2-3AS.cs | 112 | C | GameObject×3・GetComponentsInChildren×1・Transform×1 |
| Kinematics/3Axis/Parallel/MPS2-4AS.cs | 130 | B | 数学・ログ：Vector3・Mathf／C の型に依る：ParallelLink |
| Kinematics/3Axis/Parallel/MPX_PI.cs | 246 | C | GameObject×3・Transform×3・GetComponentsInChildren×2 |
| Kinematics/3Axis/Parallel/ParallelLink.cs | 370 | C | 抜き出せば B：パラレルリンクの逆解 |
| Kinematics/3Axis/Parallel/YF03N4.cs | 121 | C | GameObject×5・GetComponentsInChildren×4・Transform×4・MeshRenderer×2 |
| Kinematics/6Aixs/Fanuc/CRX-30iA.cs | 494 | C | Transform×18・GameObject×7・GetComponentsInChildren×5・Destroy×5・Material×3 |
| Kinematics/6Aixs/Fanuc/M-20iD25.cs | 356 | C | Transform×17・GameObject×7・GetComponentsInChildren×5・Destroy×5・Material×3 |
| Kinematics/6Aixs/Kawasaki/RS007L.cs | 277 | C | Transform×16・GetComponentsInChildren×5・GameObject×5・Destroy×5・Material×3 |
| Kinematics/6Aixs/Robo6Axis.cs | 128 | C | SerializeField×6・GameObject×6・Component×1 |
| Kinematics/AxisMotion/AxisMotionBase.cs | 3656 | C | GameObject×48・GetComponent×20・Destroy×16・AddComponent×13・Transform×12 |
| Kinematics/AxisMotion/ExMech/ExMechAxisInfo.cs | 41 | C | GameObject×5・SerializeField×2・Transform×1 |
| Kinematics/AxisMotion/ExMech/ExMechGenevaInfo.cs | 162 | C | 抜き出せば B：送り角の計算 |
| Kinematics/AxisMotion/ExMech/ExMechInfo.cs | 792 | C | 抜き出せば B：ExMechBranch・ExMechReport・ExMechDiag の軸の候補（Candidates・Label） |
| Kinematics/AxisMotion/ExMech/ExMechLeverInfo.cs | 161 | B | 数学・ログ：Debug・Vector3・Mathf・Quaternion／C の型に依る：ExMechInfo・ExMechDiag |
| Kinematics/AxisMotion/ExMech/ExMechLooseParts.cs | 567 | C | Transform×32・GetComponentsInChildren×4・MeshFilter×4・GameObject×1 |
| Kinematics/AxisMotion/ExMech/ExMechParallelLinkInfo.cs | 1062 | C | 抜き出せば B：LinkSim・SolvePlate・表（BuildTable） |
| Kinematics/AxisMotion/ExMech/ExMechPistonCrankInfo.cs | 702 | C | 抜き出せば B：Geom・TryAxis・死点の判定は数学だけ |
| Kinematics/AxisMotion/ExMech/ExMechScript.cs | 820 | C | GameObject×5・SerializeField×3・Transform×1 |
| Kinematics/AxisMotion/ExMech/ExMechSliderCrankInfo.cs | 511 | C | 抜き出せば B：解き方（円と直線の交点） |
| Kinematics/AxisMotion/ExMech/ExMechSwingInfo.cs | 787 | C | 抜き出せば B：Geom・TryAxis・軸の候補の並べ方は Vector3/Quaternion/Mathf だけ |
| Kinematics/AxisMotion/ExMech/ExMechTableExport.cs | 469 | C | GameObject×8・Transform×4・FindObjectsByType×1・Application×1・GetComponentsInChildren×1 |
| Kinematics/AxisMotion/MotionActionTable.cs | 288 | C | 抜き出せば B：テーブルの補間 |
| Kinematics/AxisMotion/MotionChangeOver.cs | 150 | C | SerializeField×2 |
| Kinematics/AxisMotion/MotionExternal.cs | 177 | C | SerializeField×2 |
| Kinematics/AxisMotion/MotionInternal.cs | 2427 | C | 抜き出せば B：動作設定からの位置の計算（Tick・FindActionSpan・可動範囲の換算） |
| Kinematics/AxisMotion/StrokeEstimator.cs | 660 | C | 抜き出せば B：シリンダ型式の読み・端の計算（メッシュの読みは C のまま） |
| Kinematics/Common/ActLinear.cs | 60 | C | SerializeField×1・GameObject×1・Component×1 |
| Kinematics/Common/ActRotation.cs | 60 | C | SerializeField×1・GameObject×1・Component×1 |
| Kinematics/Common/ActRoundTrip.cs | 19 | C | MonoBehaviour×1 |
| Kinematics/Kinematics1D.cs | 64 | C | SerializeField×1・Component×1・Destroy×1 |
| Kinematics/Kinematics3D.cs | 720 | C | 抜き出せば B：逆解（setTarget の計算） |
| Kinematics/Kinematics6D.cs | 357 | C | SerializeField×5・Collider×4・GameObject×3・Transform×3・GetComponentsInChildren×1 |
| Kinematics/KinematicsBase.cs | 202 | C | GameObject×3・Transform×2 |
| Kinematics/Linear/Br6DScript.cs | 62 | C | GameObject×2・XR×1・Input×1・Destroy×1 |
| Kinematics/Linear/MotionLinear.cs | 3403 | C | Transform×14・GetComponent×13・GameObject×12・Destroy×8・Time×6 |
| Kinematics/Linear/PlanarMotor.cs | 264 | C | SerializeField×11・GameObject×6・Destroy×2・Instantiate×1・GetComponent×1 |
| Kinematics/MotorLoad/DriveCatalog.cs | 592 | C | 抜き出せば B：Application のパスだけ。パスを外から渡せば A |
| Kinematics/MotorLoad/IJointProbe.cs | 38 | C | Transform×2 |
| Kinematics/MotorLoad/MotorLoadDriveSettings.cs | 340 | C | TMP_InputField×9・RectTransform×6・Image×5・TMP_Text×4・GetComponent×4 |
| Kinematics/MotorLoad/MotorLoadGraph.cs | 192 | C | RawImage×2・Texture2D×2・Destroy×2・MonoBehaviour×1・AddComponent×1 |
| Kinematics/MotorLoad/MotorLoadMonitor.cs | 4340 | C | 抜き出せば B：トルク・慣性の計算（Track・Blob）。UI と分ける |
| Kinematics/RobotDefinition.cs | 408 | C | 抜き出せば B：RobotModels.json の読み（部品の名前で当てる所は C） |
| Kinematics/UseHeadBase3DScript.cs | 126 | C | SerializeField×5・GameObject×4・GetComponentInChildren×2・Rigidbody×2・GetComponentsInChildren×1 |
| Kinematics/UseHeadBaseScript.cs | 30 | C | GameObject×2・SerializeField×1・Component×1 |
| KssColliderBuilder/KssColliderBoxReducer.cs | 1176 | C | 抜き出せば B：Mesh を頂点の配列で渡せば B |
| KssColliderBuilder/KssColliderBuilderEditorCommon.cs | 713 | C | GetComponent×15・SkinnedMeshRenderer×10・MeshFilter×10・Transform×9・GameObject×6 |
| KssColliderBuilder/KssColliderHullReducer.cs | 1608 | B | 数学・ログ：Vector3・Vector4・Mathf・Debug |
| KssColliderBuilder/KssMeshColliderBuilderInspector.cs | 315 | C | MeshFilter×4・SkinnedMeshRenderer×4・Material×4・GameObject×4・Mesh×2 |
| KssColliderBuilder/KssMeshColliderEditorCommon.cs | 1682 | C | GameObject×10・Transform×9・GetComponent×9・Mesh×8・AddComponent×6 |
| MainProcess.cs | 445 | C | Application×4・OVRManager×3・Physics×2・SerializeField×1・FindObjectsByType×1 |
| Obect/MultiObjectFactoryScript.cs | 1830 | C | GameObject×33・Destroy×11・Transform×11・GetComponent×10・Renderer×8 |
| Obect/ObjectDeleteScript.cs | 161 | C | SerializeField×4・Destroy×3・GameObject×2・GetComponent×2・GetComponentsInChildren×1 |
| Obect/ObjectScript.cs | 122 | C | Rigidbody×4・GetComponentInChildren×3・Collider×2・AddComponent×2・BoxCollider×1 |
| Parts/InputTagInfo.cs | 3 | A |  |
| Parts/KssPartsBase.cs | 14 | C | ScriptableObject×1 |
| Parts/OutputTagInfo.cs | 3 | A |  |
| Parts/TagInfo.cs | 99 | B | 数学・ログ：／C の型に依る：KssPartsBase |
| SystemRecorder/BaseDeviceLogFile.cs | 58 | A |  |
| SystemRecorder/CollectionDevInfo.cs | 57 | A |  |
| SystemRecorder/CommonHeader.cs | 49 | A |  |
| SystemRecorder/DiffDeviceLogFile.cs | 99 | A |  |
| SystemRecorder/OverallControlFile.cs | 201 | A |  |
| SystemRecorder/Settings/ID10_RecordingFuncSettingBlock.cs | 54 | A |  |
| SystemRecorder/Settings/ID10_RecordingFuncSettingBlock/ID11_CollectionSettingBlock.cs | 73 | A |  |
| SystemRecorder/Settings/ID10_RecordingFuncSettingBlock/ID12_RecordingMethodSettingBlock.cs | 157 | A |  |
| SystemRecorder/Settings/ID10_RecordingFuncSettingBlock/ID13_FileSaveTriggerBlock.cs | 119 | A |  |
| SystemRecorder/Settings/ID10_RecordingFuncSettingBlock/ID14_SavePathSettingBlock.cs | 132 | A |  |
| SystemRecorder/Settings/ID10_RecordingFuncSettingBlock/RecordingFuncSettingHeader.cs | 44 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock.cs | 94 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID21_RestoreInfoBlock.cs | 122 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID22_ProgramSpecifyBlock.cs | 239 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID23_UnitSpecifyBlock.cs | 127 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID24_IndividualDeviceSpecBlock.cs | 74 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID25_BulkSpecifyOptionBlock.cs | 35 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID26_DeviceLabelListBlock.cs | 149 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID27_DeviceLabelExtBlock.cs | 101 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID28_LastDeviceInfoBlock.cs | 119 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID29_SfcDeviceBulkSpecBlock.cs | 29 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/ID2A_IndividualDeviceInfoBlock.cs | 36 | A |  |
| SystemRecorder/Settings/ID20_RestoreInfoCompressBlock/RestoreInfoCompressSettingHeader.cs | 86 | A |  |
| SystemRecorder/Settings/IDD0_DeviceCodeBlock.cs | 63 | A |  |
| SystemRecorder/Settings/IDD0_DeviceCodeBlock/DeviceCodeBlockHeader.cs | 58 | A |  |
| SystemRecorder/Settings/IDD0_DeviceCodeBlock/IDD1_DeviceCodeDecodeBlock.cs | 172 | A | C の型に依る：W |
| SystemRecorder/Settings/IDD0_DeviceCodeBlock/IDD2_WordCollectDeviceCodeBlock.cs | 61 | A |  |
| SystemRecorder/Settings/IDD0_DeviceCodeBlock/IDD3_TriggerDeviceBlock.cs | 91 | A |  |
| SystemRecorder/Settings/IDD0_DeviceCodeBlock/IDD4_DeviceCodeDecodeBlock .cs | 97 | A |  |
| SystemRecorder/Settings/IDF0_FileListBlock.cs | 63 | A |  |
| SystemRecorder/Settings/IDF0_FileListBlock/FileListBlockHeader.cs | 53 | A |  |
| SystemRecorder/Settings/IDF0_FileListBlock/IDF1_FileType1Block.cs | 204 | A |  |
| SystemRecorder/Settings/IDF0_FileListBlock/IDF2_FileType2Block.cs | 197 | A |  |
| SystemRecorder/Settings/MainUnitExpandInfo.cs | 87 | A |  |
| SystemRecorder/Settings/MainUnitInfo.cs | 33 | A |  |
| SystemRecorder/Settings/RecordingSettingFile.cs | 46 | A |  |
| SystemRecorder/Settings/SettingBlockInfo.cs | 36 | A |  |
| SystemRecorder/Settings/SettingFileInfo.cs | 50 | A |  |
| SystemRecorder/Settings/SettingHeader.cs | 57 | A |  |
| SystemRecorder/Settings/SettingInfo.cs | 65 | A |  |
| SystemRecorder/Settings/SettingInfoHeader.cs | 78 | A |  |
| SystemRecorder/SystemRecorderReader.cs | 434 | A | C の型に依る：GlobalScript |
| TimeChart/HistoryDataBuilder.cs | 448 | B | 数学・ログ：Mathf・Debug／C の型に依る：TimeChartDevice・DeviceType・Position・TimeChartData・TimeChartController |
| TimeChart/MachineControllerExample.cs | 77 | C | WaitForSeconds×6・SerializeField×2・MonoBehaviour×1・StartCoroutine×1 |
| TimeChart/MachineTimeChart.cs | 79 | B | 数学・ログ：Mathf／C の型に依る：TimeChartDevice・DeviceType・GlobalScript・TimeChartController・CylinderPositionDef |
| TimeChart/PanelResizeHandle.cs | 219 | C | RectTransform×7・PlayerPrefs×7・GetComponent×4・EventTrigger×4・Canvas×2 |
| TimeChart/PositionSignalGenerator.cs | 364 | C | 抜き出せば B：信号の生成 |
| TimeChart/SysRecHistoryBuilder.cs | 544 | B | 数学・ログ：Mathf・Debug／C の型に依る：TimeChartDevice・DeviceType・TimeChartData・TimeChartController・HistorySample |
| TimeChart/TimeChartController.cs | 1108 | C | 抜き出せば B：HistorySample・HistoryChannel・CylinderDef・MechanismDef の型 |
| TimeChart/TimingChartData.cs | 110 | C | 抜き出せば B：ScriptableObject をやめれば A |
| TimeChart/TimingChartRecorder.cs | 81 | C | SerializeField×2・Time×2・MonoBehaviour×1 |
| TimeChart/TimingChartView.cs | 2700 | C | AddComponent×114・RectTransform×66・Image×59・GameObject×33・LayoutElement×21 |
| TimeChart/WaveformRenderer.cs | 271 | C | GL×33・RenderTexture×5・RawImage×3・Destroy×3・Material×2 |
