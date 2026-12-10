---
name: kmx-device-key-and-waits-plan
description: KMX の最終形の方針（ユニット＝アクチュエータ＋機器番号・名前の対応・前後の条件を図面から）と、HMX/QDX へ出したデータの形の案（11/14・未決定）
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-02T05:19:42.185Z
---

2026-11-14 田中さんの方針（HMX の調査セッション経由で共有）：
1. 各ユニットが「どのアクチュエータで、どの機器番号か」分かる形にする（QDX 連携）。
2. 名前のルールを決め、MICKS・電気配置図・KMX の名前を引けるようにする。
3. 前後の条件（A が着いたら B）は保留中。機械設計が図面に入れ、KMX でも読む。KMX のシミュレーションを内部 IO で動く形（開始の IO で動き、完了の IO を返す）にする案。
4. isExternal（レジスタで動く）ユニットは MICKS かモーションユニット。

こちらから HMX セッションへ出した案（未決定・未実装）：共通の鍵＝機器番号（deviceNo）。ユニットに device{deviceNo, actuator, micksMech, qdxDevice}。行は今の startDev（指令 Y）/endDev（確認 X）を QDX で埋め、endName を QDX の位置名に合わせる。前後の条件は行に waits[{unit, to, state}|{dev, value}]（IO は二重に持たない）。何段かは every/phase。書き出しは Datas/KmxSequence.json（format "kmx-seq 0.1"、hmx-ladder の auto の欄名に寄せる）。正本は KMXTool プロジェクト。

KMX のタイムチャートの今の持ち方：プロジェクトの act.timeChartSetting.actTables（trg・start/end・time・startName/endName・startDev/Tag・endDev/Tag・isContinue）、品種は kindActTables。出力は ActionInfo.json / TimeChartDataList.json。前後の条件は無い・7603 は IO 欄が空・手入力。

11/20 HMX d2 へ回答（3D を見るだけで入れる試作）：
- 削除モデル＝hideModelSetting（4 つの照合・SetActive(false)）。
  - mode は名前だけを照合する。
  - parent は「自身か親のどれかの名前と完全一致」で、道筋の部分一致ではない（GetScenePath は List<string>）。"*" の特別扱いは無い。
  - 機番では絞らず、シーン全体に当てる。ユニットの動作モデルは当たっても隠さない（hiddenObjs.Remove）。
  - 7603 の「調整ねじ」は、どの部品にも当たらない古い行。
  - 順番：照合は付け替えの前に元の木で行う。そのあと PreModelRestruct で入れ物を「動作モデルの元の親」の位置に作り、Organize で先祖にユニットの無い物だけ #機番 へ出し、最後に SetActive(false)。
  - 先祖が隠れれば動作モデルも見えない。B の充填ヘッド（L135）は L1-06 の非表示で隠れる（コードでたどった結果で、画面では未確認）。
  - 11/21 d2 へ訂正済み。KMXTool のモデル確認（ModelCheck.CheckHidden）は部分一致で見ていて、KMX とずれている（未修正）。
- ユニットの鍵は mechId + ユニット名。GUID は UnitInfo.json に出ていない。
- 部品は KMXTool の GetModelPath が決めた path（model 完全一致かつ道筋に group/）を HMX も読むよう勧めた。
- 7603 の R0230 の名残 9 件は enabled=false で KMX には出ていない。
- QDX への持たせ方は「対比表 xlsx に機器番号の列を足す」案A を勧めた。田中さんは d2 経由で OK（作るのは田中さんがこのセッションで決めてから）。
- 予備品・交換部品は KMX のユニットにしない。
- UnitInfo.json の形を d2 へ説明済み：
  - path＝prefab ルートの m_Name から「/」区切り。
  - 品種は書き出し時の selectedKindId で有効分だけ。
  - 7603 は 57 件、path が空なのは 13 件。

11/20 7603 のプロジェクトは 2 つある：
- A＝D:\3Dシミュレータ\Project\7603 リニューアルKTB初号機：新しい CAD。prefab 10 本で P0・G1 が無い。
- B＝…_X14：旧。
- B の prefab 以外の設定を A へ移した（控え .bak-20261120）。反基準側マガジン送りの group も 05 に直した。
- A では部品の指定 66 件が見つからない：P0 20、G1 14、版・名前の変更 24、R0230 の名残 8。
- 足りない部品は設計者に設定してもらう方針。KMXTool に「ユニット構成 > モデル確認」を追加した（8edcae3、refine-AllSetting にプッシュ済み）。
  - 確かめる内容：モデルなし／親モデル違い／親モデル未指定／同じモデル（動作・子モデルを 2 ユニットで取り合う）／候補が複数／非表示の当たり無し。
  - 部品の照合は ModelPathFinder.IsInGroup に 1 本化した。
- **11/21 田中さん：使うのは B(_X14) だけ。** A は触らなくてよい。
  - B で田中さんが無効にしたのは、充填ヘッドと充填ヘッド２だけ（11/21 08:47）。横送りW/Lシート・集積ヘッド・マガジン送りLED は有効のまま。
  - 「充填ヘッド」は機構ではなく、吸引中を示す LED。設定がそもそもおかしいので無効のままにする。
  - LED のユニットはデバッグ用。HMX は LedInfo.json に同じ mechId・name がある行を UnitInfo から読み飛ばす（田中さんの決定・d2 へ依頼済み）。KMXTool/KMX は直さない。
- 11/21 B(_X14) も直した（控え .bak-20261121）：反基準側マガジン送りを 05 へ、充填ヘッドの子モデル L125 を外した。
- 11/21 ManualOpInfo.json の件：
  - 実行フォルダのものは R0230 のまま。StreamingAssets の古いファイルが残っていたのが原因。
  - 田中さんの決定（「HMX」は言い間違いで訂正済み）：QDX が ActionInfo/RobotInfo/UnitInfo から作り、IB も QDX が割り付ける。7603 のファイルは QDX の実装ができてから差し替える。
  - 11/21 決定（田中さんが QDX のセッションで決め、こちらではお任せ）：QDX のもの（zip の KMX/ManualOpInfo.json か GET /tpgen/{製番}/kmx-manual-op）が正。KMX の ManualOpInfoBuildHook とメニューは残し、コードは直さない。
  - ビルドで作り直されても、同じ組み合わせの IB は引き継ぐ。完全に揃えたい時は、ビルド後の出来上がりを QDX のもので上書きする。
- 機器番号の表は QDX の設定ブックの「3Dのユニット」シートに持つ。KMXTool の直しは不要。
- 移すのに使った書式（System.Text.Json と同じ書き方）は、セッションの scratchpad の kmxjson.py に置いた（一時置き場）。

11/21 HMX の窓口は d2 → d8 → **human-machine-experience-77**（Opus）に代わった。UnitInfo.json を書き出し直した知らせなどは 77 へ送る。
- HMX は pi5 実機（View だけで KMX は動いていない）で、three.js で姿勢を出したい。
- 11/21 22:48 田中さんが B を全部書き出し直した（Datas とビルドの Datas は同じ中身・UnitInfo 55 件）。77 へ知らせ済み。
  - 充填ロボットZ軸は内部（mode 0・dir 1・offset −600・cycle 32400＝集積 3 回に 1 回）。08:47 の外部（dir −1）は古い。
  - KMX の動きが正しいと田中さんが確認した。Time Controller の 10800 は最初のユニットの cycle を表示しているだけ。
- 動いている KMX.exe は PrintWindow で窓を撮って確かめられる（緑の吸着パッドの画素の高さで動きを追った）。
- 11/21 田中さんの OK で、KMX に RobotAssemblyExport.cs と MPX_R6.BuildAssemblyRecord を作った（Ctrl+Shift+E で Datas/RobotAssembly.json を書き出す）。1afda5c で refine-URP にプッシュ済み。11/22 に田中さんがエディタで書き出し、77 へ知らせた（集積ロボット・確かめ用の組 9 つ）。
- 拡張機構は HMX が KMX の計算を写す（書き出しは要らない）。
- 11/23 HMX のとりまとめ役 human-machine-experience-d5 から、RobotAssembly の質問 4 点が来て答えた。
  - コミット済みか：1afda5c。
  - 置き場所：Datas の中で、名前は製番ごとに変わらない。
  - MPX-R6 だけを出す。
  - 拡張機構で出すと楽な値：(a) KMX が実際に使った値（ピボット・長さなど）、(b) 主軸を動かした時の部品の姿勢の 1 次元の表。(b) を勧めた。
  - 田中さんは 11/23 から 1 週間ドイツ出張。KMX の作業の OK は d5 が取る。
- 11/25 田中さんがこのセッションで「作る」と答えた。拡張機構の表の書き出し ExMechTableExport.cs を作った（未コミット・ビルドはエラー 0・まだ書き出していない）。
  - Ctrl+Shift+E で RobotAssembly.json と一緒に Datas/ExMechTable.json を出す（format "kmx-exmech-table 0.1"）。
  - 主軸を「今の値 → 最小 → 最大 → 今の値」と 1°/1mm ずつ動かし、最小 → 最大の間で RenewPos 後の部品の姿勢を記録する。姿勢は prefab の元の親（designPath の親）から見た local。終わったらユニットの下の transform を全部元に戻す。
  - 範囲：内部の主軸は動作設定の target*dir+offset。外部の主軸は ExMechScript.FixedUpdate で覚えた、実行中に動いた範囲（seenMin/Max）。どちらも無ければ ±180°/±100mm（source="default"）。
  - check：主軸 0 の時の各スロットの回転中心（基準から見た mm）と、ExMechInfo.AddCheckValues（並行リンクは solver・rodLen・面内の rodLen・linkR・linkN など）。
  - exModeChange の機構（スライダークランクの入れ替え）は未対応で、warning だけ出す。
  - 7603 B で有効な拡張機構は横送りLアーム（並行リンク・ダブル・外部 mode3 d_mech_pos[0].x rate1000）の 1 つだけ。基準側1枚目ストッパーは type 0 の欄が空で、普通の回転ユニットとして動く。
  - d5 のセッションは終わっていた。11/25 にとりまとめ役が human-machine-experience-b3 に代わり、同じ依頼が届いた。b3 へ、ここまでの進み具合と形式の要点を送った。基準側1枚目ストッパーは拡張機構ではないことも訂正した。
  - 11/25 10:38 に田中さんが書き出した。中身を確かめ、07fcfe3 でコミットした（refine-URP・未プッシュ）。b3 へ知らせた。
    - 横送りLアーム：seen 0〜95°・96 行・solver fourBar。
    - プレート（ダブルの 2 段目の ±）が 23→24° で ＋v から −v に跳ぶ（47°）。KMX 自体の動きで、保留中の案2 の件（[[kmx-exmech-feature]]）。
  - 田中さんの OK（直す・案1 も）で、案1＋案2 を直した（未コミット）。外部の主軸で seen だけの範囲には、両側に 10 刻み足す（range.margin）。
  - 11/25 14:37 に書き出し直し、表で確かめた（アーム2・プレート＝v、アーム1 は回転 0、ロッド1・3 は一定）。030f5bf でコミットし、07fcfe3 と一緒に refine-URP へプッシュした。b3 へ知らせた。
- 77 へ答えた案：拡張機構は主軸 1 つの値の 1 次元の表（KMX 実行中に順に動かして書き出す）。ロボット（7603 は集積ロボット＝MPX-R6）は表にせず、組み立てで決まる値と関節の情報を書き出し、HMX が約 40 行の逆運動を写す。作るかは田中さんの判断待ち。

- 12/02 HMX のとりまとめ役 human-machine-experience-22 から「シフトモニタを 3D で見せたい。ステーション（SHT1・CS1・CFD4 …）の位置は KMX にあるか」。回答：KMX にシフト・ステーションの考えは無い。7603（R8120）は Conveyer/Linear/Backet/Path/WorkDelete が空で WorkCreate 1 件だけ。MICKS 0x500〜0x502 は ComMicks.cs に番号の定義だけで未使用。案（未決定・田中さん判断待ち）：KMXTool に機番ごとの「ステーション」の表→Datas/StationInfo.json（id＝QDX のステーション名・order・基準 model/unit・pos/rot mm・flow・work、有無デバイスは QDX から引く）。F9 パネルと Ctrl+Shift に足す。HMX へは基準＋ずれとワールド mm の両方。→ 同日、田中さん「ちょっと考える必要があるので保留」（22 経由）。作らずに待つ。再開は HMX から知らせが来る。
**Why:** HMX が「止まった時に何を待っているか」を設計の順番と突き合わせるため。
**How to apply:** 実装に入る前に田中さんと形を決める。関連 [[kmx-architecture-conventions]]
