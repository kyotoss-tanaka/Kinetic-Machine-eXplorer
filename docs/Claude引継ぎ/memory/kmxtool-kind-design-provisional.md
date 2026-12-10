---
name: kmxtool-kind-design-provisional
description: "KMXTool の品種（productKinds）は値ごとの差分を足していく作り。11/25 に品種別サイクル時間（新名さんの PR #1）をマージしたが、田中さんは暫定の扱いで、品種の考え方は作り直したい"
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-11-24T23:30:11.770Z
---

2026-11-25 KMXTool PR #1（新名さん・koichiro-niina）を refine-AllSetting にマージした（d2bc881）。
- 中身：品種別サイクル時間 kindCycleTimes。奥田さんの要望。
- 経緯：田中さんの判断でマージ。

今の品種の作り：
- 値ごとに「品種ID → 差分」の一覧を足していく形（kindEnableds・kindActTables・ロボットのヘッド・kindCycleTimes）。
- 値を 1 つ足すたびに、次の 5 か所を作る：持ち方・Get/Set・品種間コピー・画面・書き出し。
- 書き出しは選んでいる品種（selectedKindId）の分だけ。KMX は実行中に品種を切り替えられず、切り替えるには出力し直す。

**田中さんの考え（11/25）：** 今回の対応は暫定。品種の考え方をもう少しちゃんと作りたい。

**Why:** 値ごとの差分を足し続けると、足し忘れや作りのばらつきが増える。プロジェクトの JSON に kindCycleTimes が残るので、作り直す時は移し替えが要る。

**How to apply:** 品種で変えたい値の追加を頼まれたら、まず品種の作り直しの話（田中さんの判断待ち）を確かめてから進める。新名さんは PR と報告を一緒に出す運用（11/25 田中さんが返事済み）。関連 [[kmx-architecture-conventions]]
