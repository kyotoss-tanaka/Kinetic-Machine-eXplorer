---
name: kmx-loop-axis-all-continuous
description: 全部の動作が連続（サイクル一杯つながった）バケットは内部動作で一度も始まらない→サイクル時刻で回す「回り続ける軸」にした（2026-10-21・KMX 4a77e5f プッシュ済み）
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-21T06:28:06.783Z
---

2026-10-21、G823 のラベラーバケット CV（30mm/300ms をサイクル 2400 に 8 個並べた設定）が内部動作で全く動かなかった件。

- 原因：KMXTool は先頭の動作もサイクルをまたいだ前の動作の続きと判定するので（KmxActionInfo.cs の isContinue）、**全部が isContinue=true** になる。ComInner は連続の動作の開始タグを ON にしないので、一度も始まらない。
- 先頭だけ連続を外しても不可。動作の長さとサイクルが同じなので、次の開始時刻が前の受け渡し中（開始 ON・完了待ち）に来て消え、1 サイクルおきに止まる。20ms 刻みでコードを写したシミュレーションで確認した。
- 対処（MotionInternal、4a77e5f）：全部が連続のバケットは isLoopAxis にする。開始タグを待たず、ComInner と同じサイクル時刻から trg を過ぎた動作の進みを足して、SetBacketPosition に絶対位置で渡す。ユーザーの選択は「止まらず回し続ける」。
- 外部（PLC）の動き（ユーザーの回答）：トリガ時刻にトリガ IO が ON なら動かし、OFF なら待つ。時刻基準なので、上の対処と整合する。
- バケットの向きは外部動作と同じく dir を掛けず、ストロークの符号だけ見る。dir=-1 で値が減ると、MoveBacket が毎フレーム折り返しと誤判定して位置を積み上げる（isBacketMoveRvs が true にならない）。
- 対象はバケットだけ。全部が連続の直動・回転軸は、今も始まらない。
- 実際のユニット設定（unitSettings 側）はサイクル 300ms・0→60mm/300ms の 1 動作・加速度 0。dxfUnitSettings は DXF の読み込み結果で、書き出しには使われない別物（18 個の動作はこちら）。見る場所を間違えないこと。実機での動作確認はまだ。

**Why:** 「外部と内部の処理は同じであるべき」。PLC は時刻基準でトリガを見るので、内部も時刻基準にそろえた。
**How to apply:** 内部動作が「全く動かない」時は、まず書き出した ActionInfo の isContinue が全部 true になっていないか見る。関連: [[kmx-backet-path-feature]], [[kmx-history-view]]
