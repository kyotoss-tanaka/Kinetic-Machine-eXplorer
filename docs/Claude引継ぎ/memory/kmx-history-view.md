---
name: kmx-history-view
description: TimeController の Prev/Next は「見るだけの履歴」(HistoryRecorder)。予定表方式は不採用。継続インターロックが開始タグを読む癖
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-09-30T13:57:09.590Z
---

2026-09-30。内部処理で Prev を押すと、終わった動作が動かない問題への対応。

- **採用：見るだけの履歴**（`Assets/Scripts/Common/HistoryRecorder.cs`、未コミット・動作確認待ち）。直近 10 秒の見た目を記録する。対象はシーン内の Transform（UI・カメラ・ワークを除く。動いた物をワーカースレッドで探す）、ユニットの表示、ワークの表示・親・位置と子。Prev の間は `Time.timeScale=0` で FixedUpdate を全部止め、機構側の状態には触らない。今まで戻ったら記録の最後に戻して `ComInner.ResyncClock()` を呼ぶ。
- 候補はユニット（unitObject）の下の Transform ＋ `AxisMotionBase.CollectOutsideDriven()`（スプロケット）だけ。シーン全体だと 77k 個で 17ms/フレーム、ユニットの下だけ＋Burst で 9.4k 個・約 1ms。
- 一時停止を外すと、表示中の時刻から記録を再生し（速さは TimeController のスライダー）、今に追いついたら続きを動かす。
- Application Settings の「Use History (Prev / Next)」で ON/OFF する（既定は OFF。衝突のトグルを実行時に複製して追加）。OFF の時の Prev は以前の動き（ComInner の時刻を戻す）のまま、とユーザーが決めた。4 つの設定は `AppSettings`（PlayerPrefs。PC・アプリ単位）に保存して、起動時に反映する。2026-09-30 にユーザーが一通り動作を確認した。
- **不採用：予定表（1ms 刻みの先計算）**。照合で 38 ユニットが一致するところまで作ったが、ワークを戻せないので不要とユーザーが判断した。
- timeScale=0 対策として、カメラのキー移動と `CanvasMenuBaseScript` のダブルクリック判定を unscaled に変えた。今は有るが過去には無いワークは、描画だけ切って隠す（`ConveyorFallScript` が OnDisable で自分を消すため、SetActive は使えない）。
- ComInner：読み込み最後の長いフレームの分を最初の時刻に入れないようにした（以前は時刻が一度に 2312ms 進み、トリガが一斉に出ていた）。
- 実行時コードの癖：継続動作のインターロック `GetTagValue(end, ref _StartInput)` は、取ってある tagInfo を名前を見ずに返すため、実際は**開始タグ**を読む。このままでよいかはユーザーに確認中。

**Why:** ユーザーは「ワークが戻らないのは微妙」と判断し、完全に戻す方式ではなく見るだけの方式（案1）を選んだ。
**How to apply:** LED やシグナルタワーの色は記録していない（「今」の色のまま）。要望が出たら追加する。関連: [[kmx-architecture-conventions]], [[unity-pooled-coroutine-trap]]
