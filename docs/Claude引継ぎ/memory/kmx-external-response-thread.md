---
name: kmx-external-response-thread
description: 外部通信のシリンダ完了IOが遅れてPLCで詰まり判定→通信を専用スレッド化し、開始・完了の判定(Tick)を受信直後に通信スレッドで回す（2026-11-05、64613ee・62cee56 プッシュ済み）
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-11-17T09:07:20.384Z
---

2026-11-05。外部通信（MCプロトコル R8120 リニューアルKTB）で KMX が作るシリンダの完了IOが遅れ、PLC 側で詰まり判定になった。

- 計測で分かったこと：毎回 約100〜170ms 遅れ（開始に気づくまで・完了ON・送信待ちがすべてフレーム依存。実フレームは約50ms）。加えてメインスレッドだけが 300〜600ms 止まることがあり、その時 約1秒遅れた。止まりの間も通信スレッドは動いていた（GC でプロセス全体が止まっているのではない）。
- 対策（ユーザーと合意して段階的に実施）：
  1. プロセス優先度を「通常以上」（MainProcess.RaiseProcessPriority。エディタは停止時に戻す）
  2. ComProtocolBase：受信・送信・接続を専用スレッド ComThreadLoop で Cycle 周期に（以前はメインのコルーチンが Task.Run を起こしていた）。周期が100ms以上空くと [通信スレッド] ログ
  3. MotionInternal：FixedUpdate を判定 Tick（開始・波形・完了IO・継続インターロック）と見た目に分割。外部通信の開始IOで動くユニットは EnsureComTicker で ComProtocolBase.AddTicker に登録し、受信直後に通信スレッドで Tick。内部通信・バケット・回り続ける軸・記録再生は FixedUpdate で同じ Tick。通信スレッドが0.5秒回っていなければ FixedUpdate が代わりに判定。timeScale=0 では判定を止める（isTimeStopped）
  4. KssBaseScript.SetTagBit：ビット書き換えを CompareExchange に（2スレッドから書くため）
- 通信スレッドからは Unity の機能を呼ばない：タグはメインで引き当て済みの TagInfo の値だけ読み書き（ReadTag/WriteTag）、== null でなく ReferenceEquals、isBacket は isBacketLogic に写す。
- [応答遅れ] ログ（予定より100ms以上遅れた時だけ・末尾に判定がどちらか）で確認→ステップ2後は出なくなった（ユーザー確認 11/05）。

- 2026-11-06 追加（11-09 d6fef00 でプッシュ済み・11-09 ユーザー確認済み）：Direct Com Info の下に応答時間の表。MotionInternal.CheckResponseLog が毎回 ResponseStats.Add（lock・Unity不使用）。表は遅れの大きい順に最大8行（ユニット(完了IO)・予定・直近・最大の遅れ・遅れ回数/回数）、100ms以上で橙。ロードし直すと消える・Resetボタンあり。送信時刻の書き換え途中（Done<Start）は次の判定で測るよう修正

- 2026-11-17（8527128 でプッシュ済み・Unity 未確認）：ユーザー「通信と描画を分けたので表はもういらない／隠すで OK」→ 標準で閉じる形に。見出しの行（合計・Show/Hide・Reset）だけ残し、表は ResponseTable にまとめて開閉。計測と [応答遅れ] ログは残す。理由：時計合わせ中は実時間の表が PLC から見た遅れと合わない・実機では手がかりとして要る
- 2026-11-12（11/13 KMX 876210e でプッシュ・実機未確認）：ユーザー「昨日まで遅れてなかったのに +44〜58ms」。ビルド(11/06)・設定(11/04)・書込ブロックは同じで、前回の起動のログにも MC「受信 6ms・送信 25ms」→ 昨日と同じ。内訳＝受信 1 往復 6ms＋判定待ち 0〜25ms＋書込 3 ブロック(X0・X4096・M8081)×1 往復 約 8ms。表の Last は「開始IOの受信開始→全ブロック送信完了」。対策（ユーザー了承）：ComMcProtocol.Send を上書きし**値が変わったブロックだけ書く**（1 秒ごとに全ブロック・切断で全部送り直し・失敗したブロックは次の周に）。基本クラスに GetWriteValues/WriteValues を分けた。次の案は 1406（複数ブロック一括書込）。ログの「前の周：受信/送信 ms」で往復の時間が分かる。

**Why:** 描画の重さ・止まりが PLC への応答に直結していた。
**How to apply:** 他の動作スクリプト（MotionActionTable 等）で同じ相談が来たら、この Tick＋AddTicker の形に載せる。関連：[[kmx-performance-profiling]] [[pc-heavy-defender-monitor]]
