---
name: kmx-one-plc-two-mechs
description: 2 つの機番が同じ PLC/MICKS（IP・ポート同じ）に直接通信する時、2 つ目の機番のタグが 1 つ目の機番で登録され動かなかった→12/3 KMXTool・KMX とも直した（856a727/3784f8f でプッシュ済み）
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-02T14:21:55.147Z
---

2026-11-12 調査（G822_G823 統合プロジェクトの話から）。KMXTool KmxPostgres は直接通信のつなぎ先を IP+ポートでまとめ、mechId は最初の機番だけ。KMX はつなぎ先ごとに通信 1 本で、タグもデータ交換も最初の機番で登録していたので、2 つ目の機番のユニットに IO が届かなかった。

2026-12-03 田中さん「進めてください」で直した（KMX 856a727・KMXTool 3784f8f でプッシュ。確かめは別の方）：
- **KMXTool**：KMXDBSetting.mechId（string?・null は書かない＝プロジェクトには保存しない）。KmxPostgres の書き出しでタグを JSON で写し、写しに機番を入れる。接続は今までどおり IP+ポートで 1 本。
- **KMX**：
  - KMXDBSetting.mechId。ComProtocolBase.MechOf(tag)＝タグの機番、空なら接続先の機番（古い出力はこれまでどおり）。SetDbData/SetDbPointer はタグの機番で登録・引く。
  - 同じデバイスを別の機番のタグも指す時（まとめた受信で重なる）は、2 つ目の機番の登録を 1 つ目の TagInfo に差し替えて同じ入れ物を使う（DataType が同じ時だけ）。
  - ついでに直した既存の不具合：まとめた受信の中の 1 点のタグを「名前[0]」で引いて見つからなかった（SortedTagName）／前のまとまりに収まるタグでまとまりが縮んだ（Math.Max）。
  - データ交換：ParameterLoader がタグに出てくる全機番のデータ交換を読み、DataEx.mechId を入れる。ComProtocolBase は出力タグが「その機番で」この接続先にあるものを選び（hsRegMechTag）、DataExchange.MechId で引く。
  - TagInfo.Owner（object・登録した通信）と ComProtocolBase.FindByTag。MotionInternal の完了 IO の通信の判定（3 か所）を FindByName→FindByTag に（同じ DB の直接通信は全部同じ Name で、最初の通信を返していた）。
  - ComEthernetIP：NodeId タグのまとまりの鍵を「機番/DataTag」に、学習した CIP 型の鍵を NodeId（配列方式は機番/DataTag）に。
- 残り：OPC UA の受信は directData.tags を DataTag で引き直すので、同じ名前のタグが 2 機番にあると取り違える（未対応）。

- 12/3 確かめた方から「タグは登録できているが通信できていない」。疑い：ComMicks.StoreReceived が values[i] の null を見ずに入れていた。MICKS はまとめ受信が 1000 ワードまでなので、2 機番の離れた番地が 1 つのまとまりになり、間の番地（入れ物 null）で NullReference→受信が毎周失敗（例外は CommonFunction.DebugLog で出ていなかった）。null を飛ばすよう直した（941bfb0 でプッシュ）。
- 同時にログを足した（941bfb0）：[ComMechs]（接続ごと・機番ごとのタグ数・登録数・データ交換数・共有数・入れ物なし）、[DataExchange] つながった件数とタグが見つからないもの、[ComState]（接続・受信の成否が変わった時）、[ComError]（通信の例外・スタック 3 行）、[TagMiss]（ユニットが引いて見つからない DB・機番・タグ、300 件まで・ロード後のみ）。

- 12/3 新名さんの PR #1（KMX・fix/com-unit-tag-block 96369de）を田中さんの指示でマージ（5fbc901）。ユニットタグ（x,y,z の組）は CreateSorted でほかのタグとまとめない。まとめると入れ物が先頭のタグにしか無く 2 つ目の機番に入らない・DataCount（組の数）とワード数の単位違いで読む量が膨らんでいた（S1700 414W）。

**Why:** 1 台の MICKS・PLC を 2 つの機番で分けて使う構成（G822/G823 など）のため。
**How to apply:** 確かめる時は KMXTool で書き出し直した Postgres.json の tags に mechId があるか、KMX の Direct Com Info で両機番のユニットが動くかを見る。関連 [[kmxtool-direct-com-editing]] [[kmx-external-response-thread]] [[kmx-claude-handoff]]
