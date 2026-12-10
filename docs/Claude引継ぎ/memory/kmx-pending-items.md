---
name: kmx-pending-items
description: KMX/KMXToolの残項目（2026-09-06更新）。性能はPlayerLoop 101.69→17.41msで一区切り。残る大物はLODのみ。次はスイムレーン図の動作確認
metadata: 
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-12-10T08:21:17.473Z
---

2026-09-06 時点の残項目。着手時はこの記録を更新すること。

**00000. 2026-12-10 の残り（全部プッシュ済み。KMX 65db1b1+PR#3 055c2ea / KMXTool 9e0bf95+PR#3 3a1fc2a）**
- Unity・画面で未確認：内部処理の仮想時間（受け渡し位置がそろうか・重くしても同じか）、フラップの F5 後の作り直し・形が揃うまで生成しない・進み具合の窓、ADS（TwinCAT 実機）、速度波形の窓の表、ユニットごとの加減速の指定、更新ボタンの灰色・割付先との違いのタブ、シャトル制御（PR#3）、KMXTool 起動後の前面（PR#2）
- DXF を読み直して適用・書き出しが要る：フィーダー1 減速 1.23G（最高 773mm/s で箱立移載 769 と合う）、回転 6 ユニットの deg/s²、充填ロボット X/Z の 0.32G（R8120-32-02-00）
- 31-02-01 のページが全部空になった件：保存データは正常。一覧の置き換えを直した（5135b6e）が、空になる前の操作は未確認
- 上内フラップ折り上下など 3 行は「更新」で手入れのタグが消える（違いのタブで見える）。押すかはユーザー判断
- 干渉チェック：ユニットが揃う前の Calculate で空の結果（リンク 1・凸包 0）。知らせる案は未決定
- シャトル制御の通信断は最後の受信から 1 秒固定（周期が長いと点滅）。小さい改善案のみ
- 引継ぎ資料は 12/10 に 10 章（10.1〜10.7）を足してプッシュ済み（1441290）
- リニア第 2 段階：第 1 段（運ぶ）プッシュ済み・Unity 未確認。第 2 段・第 3 段は未着手（[[kmx-linear-unit-structure]]）
- 干渉チェックの Calculate は揃うまで押せない（aa2403b）・Unity 未確認。テストデータのリリースとタグは削除済み

**0000. 2026-11-06 おすすめ機能の実施（2026-11-09 プッシュ済み 7a98a08・d6fef00。Render Scale・応答時間の表とも 11-09 ユーザー確認済み）**
- 応答時間の表（Direct Com Info）→ [[kmx-external-response-thread]]
- Render Scale：設定メニューに 100/75/50% のボタン。AppSettings.RenderScale（PlayerPrefs・機械ごと）。URPアセットに入れるのでエディタでは終了時（Application.quitting）に元へ戻す（2026-11-09 ユーザーが Unity で OK を確認）
- Addressables の Play Mode 戻し忘れ：AddressablesPlayModeGuard。登録・ビルドは try/finally で戻す＋EditorPrefs の控えで起動/再読込/再生時に戻す。
  Addressables の再生前チェック（AddressablesBuildScriptHooks）の方が先に動くので、再生時の戻しはその回には間に合わない（次から動く）
- システムレコーダー映像を内部処理でも：**残項目のまま**（ユーザー判断 11/06）

**000. 2026-09-30 メニューのデザイン統一（完了・ユーザー確認OK・未プッシュ）**
- 経路計画パネルを基準に3段階で統一。コミット `7071573`（枠）/`af91cfc`/`a306b9b`/`b534f7c`（部品・背景・余白・フォント）/
  `4dc3033`（経路計画をTMP化）。共通定義は `Assets/Scripts/Canvas/KmxUiStyle.cs`、適用は `CanvasMenuBaseScript`（Prefabは無変更、実行時に組み立て）
- NotoSansJP SDF は静的アトラス（▶◀⚠−なし、▼×▲●…°あり）→ ▼を90°回す／矢印はMaterialSymbolsのE5CB/E5CC／⚠→▲。
  フォントはResourcesのPrefab（ActUnitInfo/SysRecSetting）の参照から取る（フォント自体はResources外）
- 帯は幅いっぱい、端の文字はTMP margin・端の部品は縮めて寄せる（両端に接する部品＝ドロップダウンは寄せない）。
  判定はBuildChrome時点＝元の基準（右上基準のパネルあり）なので panelRect.xMin/xMax と比べる
- **第3段階の後に：システムレコーダーの映像を内部処理(ComInner)でも使えるようにする**（今は直接通信のみ。ユーザー要望）
- 未確認：CanvasMenuSysRecScript.machineTimeChart が未代入で :290 がNREの可能性

**00. 2026-09-27 追加分（プッシュ済み。ユーザー判断で「また今度」）**
- リニア第2段階：ムーバーへのワーク搬送・ムーバーごとの当たり判定（[[kmx-linear-unit-structure]]）
- SuperTrak/AcoposTrak のセグメント検索名は**実際に使う時にユーザーが登録**
- R9830 ヘッドは**ムーバーユニットの子モデルとして登録する**方針（ユーザー決定）
- 直接通信の周期はメインスレッド（FixedUpdate）起動に縛られる。専用スレッド化の弊害を説明済み
  （シミュ消費はフレーム単位で効果小／DataExchangeProcessもメインで動くため中継は速くならない／
  周期制御・Sleep精度・停止処理が要る）。専用スレッド化は未決定
- **MC読込は0406で往復最少化済み（2026-09-30 `7646251`、ユーザー確認OK）**。仕様根拠は
  SH-080008 §8.4（社内の日本語版 `N:\manual_download\三菱電機\ｼｰｹﾝｻｰ\MCプロトコル\sh080003ah.pdf` は
  pypdfで文字が取れない。英語版は取れる）。書込は未対応（ビット1406は16点単位で隣を上書きするため）
- ~~`PrefabRegistrar` は delayCall 内が try の外~~（11/06 対応）。固まる/例外で Play Mode が「Use Existing Build」のまま残り
  「Player content must be built…」になる。手動で Use Asset Database に戻せば復帰。再発防止（Play前の自動戻し）は未実装。
  大型Prefab（R0230 479MB）は Generate Bundle Maps が1コアで25分以上かかるが進んでいる（固まりではない）
- このPCは `BuildConfig.json` の language を KMXTool の設定（user.config）が "en" で上書きしていた→ユーザーが自動/日本語に変更
- ROS2: このPCは Ubuntu-22.04 / ユーザー kmxros（既定WSLは24.04でROSなし）。`Ros2Info.json` を R0230 から複製済み。
  エディタは Kyotoss→ROS2連携を有効化 が必要（EditorPrefsはPCごと）
- `ComProtocolBase` の潜在不具合：DataExchangeProcess で initDatas が増え続ける条件、送信タスクが
  IsWriteProcessing を見ない、Read 1回で応答長を見ない（分割受信は実測0）
- 直接通信で `Axis_pos[28]`/`フィーダオフセット` 未解決 → **ユーザーが直す**
- KMXToolの旧アイコン `kmu_icon.ico/png` は**残す**（ユーザー決定）

**0. 動作確認待ち（2026-09-06）**
- **スイムレーン図＋整合性検査（KMXTool `984e35b` / `2d1fa14`）が唯一の未確認。次はこれ。**
  受け渡しの隙間＝ワーク落ちを設定段階で検出できるので、実データで一度回す価値が大きい
- ~~起動スプラッシュ（KMXTool `2efae08`）~~ **確認OK（2026-09-06）**

**0b. スイムレーン図で意図的に未実装（2026-09-06）**
- 時間軸モード（横軸＝サイクル内時間）。現在は工程順のみ
- 工程割り当ての導線（未分類列からドラッグ）。**現案件は工程付きユニットが0件**なので
  時間軸を使うにはこれが前提
- カードのドラッグ移動（工程/対象ワークの変更）。設定の意味が変わるため別途判断とした

**A. 描画性能（2026-09-06 完了・コミット c9b2ce4）**
設定4箇所のみで解決。コード・Prefabは未変更。
- `Rendering Path` を Forward → **Forward+**。**これが最重要**。GRDはクラスタライトループ
  （Forward+/Deferred+）でないと起動せず、Forwardのままだと URP の
  `IsGPUResidentDrawerSupportedBySRP`（UniversalRenderPipelineAsset.cs:1788）で弾かれる。
  GPUResidentDrawerMode を1にしても**何も起きない**ので必ずセットで変える
- `GPU Resident Drawer` = Instanced Drawing ／ `Small-Mesh Screen-Percentage` = 1%
- `BatchRendererGroup Variants` = **Keep All**。既定の Keep If Entities Graphics のままだと
  Entities Graphics 未導入なので**ビルドだけGRDが効かない**
- 実測: `PlayerLoop` 33→18.02ms ／ `Semaphore.WaitForSignal` 18.08ms→一覧に出ない ／
  Draw Calls 19.9k→6.5k
- **GPU Occlusion Culling は無効で確定（2026-09-06・2回測定）**。スクリプト対策後の
  揺れの少ない状態で再測定しても **PlayerLoop 17.41→38.69ms / `WaitForSignal` 9.24→29.80ms** と
  2.2〜3.2倍に悪化した。CPU側(`GPUResidentDrawer` 0.87ms)は軽く、**悪化はGPU側**
  ＝深度ピラミッド生成と2パス描画のコストが、遮蔽で減るぶんを上回る。
  Shadow Casters 0・SetPass 792 と描画状態切替が少ない構成では効かない。再検討不要。
  また有効時は間接描画に切り替わるため **Stats の Triangles/Draw Calls が計測不能**になる
  （2パス方式で Draw Call は増えるのが正常）
- **2026-09-06 時点の到達点: PlayerLoop 101.69 → 17.41ms、GC 95.3KB → 1.2KB。**
  最大項目は `Semaphore.WaitForSignal` 9.24ms(27%)。設定でできることは出尽くした
- 未着手の残り: **LOD**。GRDはDraw Callを減らすが**三角形は減らさない**（6.3M残）。
  逆にLODGroupは三角形を減らすが**Draw Callは減らさない**ので両方要る。詳細は [[kmx-lod-plan]]

**B. スクリプト性能（2026-09-06 完了）**
Profilerに ProfilerMarker で区間計測を仕込んで特定→対処。マーカーは今後の切り分け用に残してある。
- `ComInner` 3.42→0.14ms/回。原因は `DataExchangeProcess` の**未解決タグの毎フレーム引き直し**。
  `GetTagValue` は解決成功時しかキャッシュしないため、存在しないタグは永久にフルパスを走る
  （現案件は511件×2＝1022回/回が全て空振り。PLC⇔MICKS間のデータ交換設定で、
  内部モードでは相手側タグが無い）。出力未解決の項目は50回に1回だけ引き直す形にした
- `CardboardScript` 0.694→0.0425ms/回、GC 23.4KB→0。原因は動作テーブルの
  `LastOrDefault(述語)`＝**リスト全体走査＋クロージャ確保**。time/value が decimal で比較も重い。
  前進探索 `CommonFunction.FindActionSpan` に置換（旧LINQとの等価性を実データ35,760ケースで検証・不一致0。
  **全テーブルに同一timeの重複行があり**、LastOrDefaultは最後・FirstOrDefaultは最初を返す差も合わせた）
- `MotionActionTable` も同じLINQパターンで 0.92→0.21ms。同じ関数を使う
- `LedScript` 1.15ms/6.5KB→0.09ms/0B。①MaterialPropertyBlockを作って
  SetPropertyBlockしない死にコード ②`renderer.materials` を毎フレーム（配列確保）
  ③状態不変でも毎フレーム適用（キーワード切替は重い）。変化時のみ適用へ
- `GlobalScript.SetTagData` が1タグのために List+Dictionary+内部List を確保していた。
  センサ・吸引・サイクルタグ通知・MainProcess と毎フレーム経路ばかり。
  `SendTagsToDatabase` に切り出し、1タグ時は `[ThreadStatic]` バッファを使い回す
  （全SetDatas実装がリストを保持しないことを確認済み。通信は自前スレッドから呼ぶのでThreadStatic）
- 結果: **PlayerLoop の GC 14.3KB → 1.3KB**。スクリプト合計3ms程度でもう当てる価値は薄い
- 残: `MotionInternal` 0.47ms/128B、`MPX_R6` 176B、`WorkCollisionScript` 0.6KB

**C. 設計上の借金（2026-09-05 完了）**
- ~~`ParameterLoader` の `works` が clear されない~~ **対応済み**。ロード開始時に実体を破棄して
  クリアする。`GlobalScript.works`（プールの供給元）は毎回作り直されるのに、その中身を作る
  このリストだけ保持され、F5で初回ロードのインスタンスが使われ続けていた
- ~~変換・削除の判定が原点基準~~ **対応済み**。削除は元から形状基準（`bounds.ClosestPoint`）
  だった。変換をアタッチと同じ「原点が範囲内 OR 形状が範囲内」の和に変更
- ~~`rigi.WakeUp()`~~ **停止済み**。吸盤をアタッチへ移行したため不要。戻せるよう
  コメントアウトで残し、理由と戻す条件をコメントに明記してある
  （吸盤を使う案件では必要になる）。
  **この処理はプール復帰したワークの起床も兼ねていた**。止めた直後にワークが
  生成されなくなった（生成位置に居座り next で near != null になる）ため、
  `MultiObjectFactoryScript` の生成処理で1回だけ起こす形に置き換えた
- ~~診断ログ `[WorkAttach]`~~ **撤去済み**

**D. 運用・データ（2026-09-05 完了）**
- 吸引→アタッチ移行の完了。変換ツールはワーク図の右クリックから使える。
  **段ボールの製函（`CardboardScript.SetSuction`）は吸盤の接触情報が必要なので変換不可**だったが、
  チェックポイント方式でIO駆動に切り替えたため依存は解消済み
- ~~変換済みアタッチ3件の対象ワーク名が空欄~~ **解消済み**（3件とも「段ボール」設定済み）
- ロード時の「親モデルが存在しません」6ユニット（IOLinkLED／製品ストッパ／製品切り離し／
  上内フラップ折り／箱立・横送りX軸吸引W／シート束ストッパ）はデータ側の未解決参照
- 情シス依頼（依頼文は作成済み・未送付）: `graph.oculus.com`（メモリ11GB膨張の原因・優先）、
  `fonts.gstatic.com`

**E. ロードマップ（[[kmx-work-handling-roadmap]]）**
- ~~`isChange` と旧3画面の削除~~ **完了（2026-09-05）**
- ~~英語対応フェーズ2~~ **常用画面は完了（2026-09-05）**。`TimingChartView` /
  `UnitOperationView` / `WorkAdjustPanel(F9)` に `Lang.T()` を適用、`en.json` は123エントリ。
  **未対応：`Com/Ros2/ComRos2PlanPanel.cs` の30箇所**（ROS2経路計画パネル）。
  使う案件が限られるため保留。辞書方式なので必要時に追加できる。
  記号のみの文言（▲▼▶ / ＜＞ / ΔT=）と `Editor/PrefabImporter`（ビルド対象外）は不要
- ~~ワークフローのスイムレーン図と直接編集~~ **実装済み（2026-09-06）**。未実装分は上の0bを参照。
  仕様書: `docs/ワークフロー スイムレーン図 仕様.md`
  図解: https://claude.ai/code/artifact/cd3f7f49-182c-4315-94d4-1d82fb7a4bcc
  要点: レーン=ワーク名／横軸=工程順とサイクル内時間の2モード／現ワーク図を置き換え。
  時間軸は `InnerProcess.json` の `onTiming`/`offTiming`/`cycle` から引ける。
  サイクル番号は制約充足（トポロジカル順に「時刻が戻ったら+1サイクル」）で一意に決まる。
  **図より先に検査だけ実装する価値がある** — 受け渡しの隙間＝ワーク落ちを検出でき、
  現案件の重なりは各100msしかない

**F. 完了済み（2026-09-05）**
- 旧ワーク設定3画面の削除（15ファイル）。`TnExpansion` は `TnPrmWorkOp` しか
  ツリーに追加しないため到達不可だった。`AppDefine.CloseWorkCreate/Transfer/Delete` は
  ノードが無く `FindAll(...)[0]` で必ず例外になる状態だった
- ワーク生成の「ワーク変更」(`isChange`/`change`)を両リポジトリから削除。
  生成位置に固定されるため搬送中の形状変更に使えず、変換が上位互換。今後はアタッチ／変換へ。
  未参照だった旧 `ObjectFactoryScript` も同時に削除
- `GlobalScript.GetTagData(TagInfo)` の根本修正。従来は無条件に `tagDatas[..][TagInfo.Tag]` で
  名前検索しており、デバイスアドレス形式（`d_plc_y1[896]`等）で登録されたタグは
  `TagInfo.Tag` が空で必ず失敗し常に0を返していた。手組みTagInfo（値が自身に入らない）と
  登録済みTagInfo（Tagが空でもValueは更新される）の両方に対応するため、
  **名前で引けたらその値、引けなければ自身のValue**を返す形にした

**G. 決定事項（再検討不要）**
- **PLC制御のシミュレーションは実機接続で行う**（2026-09-07 決定）。
  ラダー＋デバイス値からの自前シミュレートは可能だが、応用命令の裾野が長く
  中途半端な再現は誤った安心を与えるため不採用。
  GX Simulator3 に `ComMcProtocol`（既存・三菱MCプロトコル対応済み）で繋ぐ案も
  検討したが、**実機を用意する運用でよい**との判断。
  なお `ComInner`（IOタイミング＋動作設定）は「ラダーが無い設計段階で
  タイムチャートを検証する」ための別目的の仕組みで、置き換え対象ではない。
  ラダーには軸の動作プロファイルが入っておらず、モーション（MICKS・位置決めデータ）は
  どちらにせよ別入力が必要。
- **GPU Occlusion Culling は無効で確定**（2回測定して悪化）。詳細はAを参照
- **LOD対応は不要**（塗り律速で三角形は約4msの寄与しかない）。詳細はAを参照

**Why:** 一度に扱えない量の課題が並行しているため、着手順と背景を残して判断をやり直さないようにする。

**How to apply:** 「次は何をやる？」と聞かれたら、まず**スイムレーン図の動作確認**（0番）を提示する。
性能をさらに詰めるなら残る大物は**LODのみ**で、着手前に方針を詰める必要がある。
[[kmx-performance-profiling]] [[kmx-work-handling-roadmap]] [[kmx-workop-adjust-panel]]
