---
name: kmx-inner-timing-no-skip
description: 内部処理（ComInner）で処理が重いと動作が欠けていた→予定の時刻を通しの時刻で持ち、遅れても飛ばさず始める（12/4・未コミット）。直接通信は IO を受けて動くので対象外
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-04T05:23:00.482Z
---

2026-12-04 田中さん「今の動作方法は処理が重いときに動作が欠けてしまう。表示が遅れるのはいいが、動作が欠けるとシミュレーションとして致命的。ロボットだけでなく通常のタイムチャートも同様。直接通信は IO を受けて動作するので今のままで OK」。

原因（ComInner.RenewData）：
- act（ユニットごとの時間割）は今待っているタイミング act.no の開始時刻 trg を「前回から今回までの間に通り過ぎたか」だけで見ていた。前の動作の完了（出力タグ）が重さで遅れ、その間に次の trg を通り過ぎると、完了後にはもう通過が見えず、そのサイクルの動作を飛ばした。
- timings（on〜off の間だけ ON の信号）は「今その間にいるか」で決めていたので、短い ON の間をフレームの間に丸ごと飛び越すと一度も ON にならなかった。

直し（未コミット）：
- ActionTiming.due＝今のタイミングを始める予定の通しの時刻（ms）。OFF 中に elapsedMilliseconds ≥ due なら開始（遅れても飛ばさない）。完了・連続動作で次へ進む時は AdvanceTiming で due に trg の差（負ならサイクルを足す）を足す＝次は元の時間割どおり。初め・時刻が戻った時（コマ送りで戻す）は NextOccurrence で今から決め直す。1 サイクル以上遅れたら予定を今のサイクルに合わせ直してログ（[ComInner] …遅れたため）。
- timings：on を通り過ぎた（Crossed）のに ON でなければ、FixedUpdate が 1 回進むまで ON を保つ（latched）。

**Why:** シミュレーションとして動作の抜けは致命的。表示の遅れは許容。
**How to apply:** 内部処理で「動作が抜ける」と言われたら、ComInner の due と Crossed を見る。MotionInternal 自体は SimClock の経過時間で位置を決めるので、重い時は位置が飛ぶだけで欠けない。関連 [[kmx-part-mass-metadata]] [[kmx-external-response-thread]]
