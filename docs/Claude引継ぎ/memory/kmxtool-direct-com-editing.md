---
name: kmxtool-direct-com-editing
description: KMXToolで直接通信の接続先・タグ・ユニットタグを編集する仕組み（MMS不要）。データの持ち方と再ロード時の確認
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-07T00:06:36.090Z
---

2026-10-07 に KMXTool 10d931e で push した（ブランチ refine-AllSetting）。ユーザーの要望は「MMS の設定ツールが無くても設定できるようにしたい」。

- データ（MechSetting）：
  - `connections`（KmxConnectionSetting）：機番ごとの接続先。
  - `unitTagDefs`（KmxUnitTagSetting）：ユニットタグの定義。
  - `isTagEdited`：KMXTool で編集したかの印。
  - どちらも id を持ち、名前を変えた時にタグの参照を付け替える。
  - タグ（KMXDBSetting）は接続名とユニットタグ名で参照する。保存時に値を写す（ApplyConnectionsToTags / ApplyUnitTagsToTags）。KMX への出力は今までどおりタグの値を使う。
  - 古いプロジェクトでは、表示する時にタグから組み立てる（EnsureConnections / EnsureUnitTagDefs）。
- 画面：
  - PostgreSQL 設定に接続先の表（直接通信の時だけ出す）。
  - 使用可能タグリストを編集できるようにした（CmpPrmTags。行は TagRow で、tag だけを JSON にする）。
  - 機番の下にユニットタグのノード（CmpPrmUnitTags・TnPrmUnitTags）。直接通信の時だけ TnCom が出し入れする。
- MMS設定からロードし直す時、isTagEdited の機番は上書きしてよいか確認する。ユニットタグの定義は MMS の全部を取り込む。
- KMX が直接通信で使えるプロトコル：McProtocol / McProtocol_UDP / MICKS / OPC_UA / EtherNetIP。
- ユニットタグの展開は「タグ[i].項目」。MC では DW=2、QW=4、それ以外=1 ワードで詰める。項目のオフセットの値は KMX では使っていない。
- KssDataGridView は見出しに「タグ」を含む列をタグ参照として扱い、mechSetting が無いと例外になる。タグを定義する表では `UseTagAssist = false` にする。

**How to apply:** ここに機能を足す時や、タグ・接続先の不具合を調べる時に参照する。関連: [[kmxtool-encoding-caution]], [[kmx-architecture-conventions]]
