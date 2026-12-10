---
name: kmx-part-mass-metadata
description: CAD 部品の Pixyz Metadata に質量・重心・慣性モーメント（KSSSW〜）が入っている。7603 で動くユニットの質量を合計できた。モータの回転数・負荷率の相談（12/4・形は未決定）
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-04T07:57:58.567Z
---

2026-12-04 田中さん「内部処理で KMX 上にモータの回転速度と推定負荷率を出したい。部品のメタデータに重心と重さがあるらしい」。

- prefab の Pixyz Metadata（UnityEngine.Pixyz.UnitySDK.Components.Metadata、実行時にも付いている）の _properties に、KSS のマクロの値がある：
  - KSSSW質量（g）、KSSSW重心X/Y/Z（mm・部品の座標）、KSSSW慣性モーメントXX/XY/YY/YZ/ZX/ZZ（g·mm²・重心まわりと思われる：原点まわりだと Iyy が負になる）、KSSSW体積（mm³）。
  - SW-MassProp-Config-0 は SI（m・kg）で同じ値（重心 xyz・体積・面積・質量…）。
  - 名前は YAML に \u エスケープで入る（grep は -F 'KSSSW質量'）。
- 7603（R8120）で 7 本の prefab のメタデータ約 2.2 万のうち質量ありは約 5,400（形状の節にもメタデータが付くため）。組立の節に質量があればそれを使い、無ければ子を合計する決まりで、UnitInfo の path から 43 ユニット中ほぼ全部の動く部分の質量が出た（例：充填ロボットX軸 32.7kg、箱立横送り 33.9kg、横送りLアーム 0.44kg）。購入品の一部（SMC のシリンダ等）は質量が無く少なめに出る。試算スクリプトは scratchpad の massprobe/probe.py（一時置き場）。
- KMX/KMXTool には減速比・リード・モータの型（定格トルク・ロータ慣性・定格回転数）の設定が無い。回転数と負荷率にはこれが要る。
- 重心の座標を Unity の向きへ直す変換（SolidWorks→Pixyz の軸の対応）は未確認。

- 12/4 田中さんの答え：対象はサーボだけ／伝え方は機構解から分かるはず／モータと減速機は CAD に入っている。
  - 7603 の購入品（KSS購入品品名・型式）にサーボ（三菱 HG-KR053B/13/23/43/73・HG-SR152B）、減速機（シンポ VRXF-9/15/35・VRGF-5/45/81。型式の頭の数字が減速比）、プーリ（P40-8YU＝40 歯×8mm、P44-8YU、P30-T10）、台形ねじ MTSTR、THK SKR4610B（リード 10）がある。
  - ユニットの節から上へたどって最初にサーボがある組立を見ると、単独の軸はモータ＋減速機＋プーリ/ねじが 1 組で決まる（箱立上下 HG-KR23+35:1、フィーダー HG-KR43+15:1+30T×10mm、ジョーゴ HG-KR13B+9:1+MTSTR25 など）。充填ロボット X/Z（HG-SR152B×2・VRGF-5・P44）、上内フラップ系、集積ロボット（HG-KR13B×2+VRGF-81、HG-KR053B+VRGF-45）はどのモータがどの軸か決められず、手で選ぶ必要がある。結果は scratchpad の massprobe/drive.txt。
  - 提案した計算：出力側の動きは KMX の機構解（ユニットの transform）から取り、モータ側との比（減速比・プーリ・リード）は CAD の型式から。トルクは下流の部品の質量・重心・慣性から τ=軸·Σ[(p−o)×m(a+g)+Iα+ω×Iω]（直列）、リンク機構は仕事率 P=Σ(m(a+g)·v+…)／ω。モータの定格は型式の表（JSON）を作る。

- 12/4 田中さん「それで進めて」（KMXTool に手で選ぶ欄も OK）。KMX に Kinematics/MotorLoad/DriveCatalog.cs と MotorLoadMonitor.cs を作った（未コミット・ビルド 0 エラー・実機未確認）。
  - 自分で起動（RuntimeInitializeOnLoadMethod）、ロードの終わりで作り直し。designPaths で元の CAD を引く。購入品を 3 段上まで探し、自分とほかのユニットの動く部分の中は除く（親ユニットの中は使う）。モータ・減速機が複数・プーリが何種類も・直動にプーリもねじも無い時は表に出さず理由をログ。
  - 重心の向きは 8 通り（YZ 入替×軸反転）を描画範囲の中心と比べて決め、[MotorLoad] に出す。
  - Ctrl+Shift+T で表（IMGUI）、CSV は Datas/MotorLoad_日時.csv。効率は減速機 0.9・プーリ 0.95・ボールねじ 0.9・台形ねじ 0.4（仮）。摩擦・減速機の慣性は入れていない。
  - 箱立上下は CAD 上モータ 2 台（HG-KR23・HG-KR23B）で決められない。最初の確認はフィーダー1（HG-KR43・15:1・P30-T10 → 20mm/回転）。
  - 12/4 田中さんの指示で Application Setting に行を足した（CanvasMenuSettingScript.AddButtonRow）：「HMX Export」Export（RobotAssembly＋ExMechTable、押すと Exported 時刻）、「Motor Load」Show/Hide（MotorLoadMonitor.TableVisible）。Ctrl+Shift+E/T のショートカットは残した（消すかは田中さん次第）。未コミット・ビルド 0 エラー。
  - 12/4 表を IMGUI から UGUI（ComRos2PlanPanel と同じ作り・KmxUiStyle のフォント/色・Ros2PanelDrag・KmxPanelLayout）に作り直し。見出しは田中さんの指示で現場の言葉（減速比・送り機構・現在/最大/定格回転数・現在/ピーク/実効トルク・実効/ピーク負荷率・負荷慣性比。「今」「伝え方」は NG）。F5 で閉じる。行クリックで直近 10 秒のモータ回転数・トルク波形（MotorLoadGraph.cs・定格=橙/最大=赤）。ビルド 0 エラー・未コミット。
  - 12/4 田中さん「他のメニューも一般的なアプリの挙動に合わせたい・調査も」→ 調査中。
  - 12/4 波形が出なかった（自前の MaskableGraphic が描かれない・原因不明）→ RawImage＋Texture2D に描く方式へ。田中さん「サイクル時間ごとの動作の波形でよい・リアルタイム不要」→ 直近 1 サイクル（ComInner.time ÷ actionSetting.cycle の切れ目。無い軸は 10 秒）を写し取り、表の最大・ピーク・実効・負荷率・慣性比も 1 サイクルの値に。集計リセットのボタンは外した。ビルド 0 エラー。
  - 田中さん確認：箱立横送り 4925 r/min は最高 6000 内で OK、下内フラップ折りの慣性比 0.0 も OK。
  - 12/4 田中さん OK でロボットに対応（ビルド 0 エラー・Unity 未確認）：MotorLoad/IJointProbe.cs（JointCount・GetJoint・PoseJoints・JointPart・MovingParts）を MPX_R6 に実装（a0 アーム1・a1 アーム2・a2 プレート、ApplyAngles で仮に動かす）。RobotGroup で関節を 0.5° ずつ動かしてヤコビアン（重心の並進・回転）を測り、仮想仕事 Q=Σm(a−g)·∂p/∂q＋Σ(Iα)·∂θ/∂q。モータ：関節の部品が減速機の回転部ならその減速機、残りは同じ型の組を順に当てる・モータは CAD のパスが一番近い物。関節で動く部品を含む組立は質量を 1 つにまとめず下を数える（CollectBlobs の articulated）。
  - 12/4 田中さん：トルクは定格=100% で表示・赤線はモータの最大・縦の範囲は一定・毎サイクル波形が変わり最大を超えるのはおかしい（動作設定から動かしているので毎回同じはず）。原因＝FixedUpdate の間隔を一定とみなした差分（まとめて呼ばれると実際の時刻間隔がずれ、加速度にとげ）。→ SimClock の時刻つきで 7 点に 2 次式を当てはめ（FitWeights）、実効トルクは時間の重み付き、横軸はサイクルの中の時刻、[DefaultExecutionOrder(10000)]。グラフ：回転数 ±最高×1.1・橙=定格・赤=最高、トルク % ±最大%×1.1・橙=100・赤=最大%。ビルド 0 エラー・Unity 未確認。
  - 12/4 田中さん：「1 ms ごとに動作したと仮定して波形を作る」→ MotionInternal.TryBuildCycle でオフライン計算（ロボットも）。波形の一番上に位置。加速曲線（台形/MS）は KMXTool の機番の「タイムチャート設定」画面に 1 つ（MechSystemSetting.curve → 全動作の Action.curve に書き出す。行ごとの列はやめた）。タイムチャートにトリガ時間のソートボタン。
  - 12/4 計算の正本＝社内の「直動ユニット原動計算シート Ver.1.04」（7603 C2_シート横送り…原動計算.xls。シート：計算シート/速度パターン/機構計算/原動計算/原動パラメータ）。式：負荷 K=J負荷α出力/減速比（効率で割らない）、L=(J_m+J_減速機)α_m、摩擦 N=sign(n)(1−η減速機)(1/3+2/3·|n|/n定格)T定格（停止中 0）、合計 O=K+L+M(保持)+N、実効=全サイクルの RMS。判定：最大回転 ≦ min(モータ最高, 減速機最大入力)、ピーク ≦ min(3, 減速機瞬間最大/比/T定格)×0.7、実効 ≦ 70%、回生負荷率 ≦ 80%、減速機寿命 ≧ 3 万 H。慣性比は (J負荷+J減速機)/J_m。プーリ等の回転部慣性（5.6kgcm²）も負荷に入る。→ KMX をこれに合わせた（DriveCatalog に減速機リスト 127 件を組み込み・FindReducer(型式, モータ)・HG-KR の定格値をシートと同じに。ベルトの効率 1。ピーク負荷率は定格比 % に変更）。回生・寿命は未対応。12/4 田中さん「回転部の慣性も入れて」→ Track.jRotOut：プーリ（全部・同じ型式）と台形ねじ MTS の軸の CAD 慣性（主軸の値：プーリ＝最大・ねじ＝最小、無ければ m r²/2・r＝送り÷2π）。ボールねじアクチュエータ（SKR）は本体ごとの値なので入れない。モータ軸へは ÷減速比²、慣性比の負荷側にも入れる。ログに「回転部 J」。xls は Excel COM だと開く所で固まる→ xlrd（scratchpad/pylib）で読んだ。
  - 12/5 田中さん「引継ぎ資料を作ってプッシュ」→ docs/モータ負荷と動作曲線_引継ぎ.md を作り、KMX は 7a141ed（ComInner）・4d058c1（UI）・c2a4f96（モータ負荷と動作曲線）・8b48a3d（資料）、KMXTool は 9cf8d1a（加速曲線・ソート）をプッシュ。
  - 12/7 「Unity が固まってる」→ 12/4 14:44 起動の Unity が 12/4 に波形の行を押して以来ずっと応答なし（CPU 64 時間）。Editor.log の最後の本体の記録は 12/4 の [MotorLoad] で、直前に回転の軸の PoseAt に NaN（外フラップ開きアーム等）。NaN→RoundToInt＝int.MinValue→Bresenham の Mathf.Abs(int.MinValue) が負のままで無限ループ、と判断。直し（MotorLoadGraph の NaN/範囲の防ぎ・∞×0 の NaN）はプル後も残っている。ログの残りは ROS 受け口（10000）への再接続失敗が裏スレッドから出続けて 128MB。強制終了は田中さんが行う。
  - 12/7 表の超過の色を明るい橙 OverColor に。1 ms 計算が 79 秒→ 1 本の軸は式＋別スレッド（回転は 1 点実測で式を検証、合わなければ SimulateTrackPosed）・SimBudgetMs 6→20・軸ごとの秒数をログ。12/7 b2620c8 でプッシュ・未確認。横送りLアームの加速度は田中さんが変更済み（0.36・2.52 は G。設定を ms→G に）→ 回転の軸の G は MotionInternal が無視して等速になる件を確認中。
  - 次：KMXTool に手で選ぶ欄（自動で決められない時用）、拡張機構（IJointProbe を ExMechScript に付ければ同じ計算で出せる）、拡張機構・ロボット。

**Why:** モータの選定確認（回転数・トルク・慣性比）を KMX の動きから出すため。
**How to apply:** 作る時は KMX 実行時にユニットの下の Metadata から質量・重心・慣性を集め、子ユニットも含めて合計する。伝達（リード・減速比・効率）とモータの値は新しい設定が要る。関連 [[kmx-architecture-conventions]] [[kmx-exmech-feature]]
