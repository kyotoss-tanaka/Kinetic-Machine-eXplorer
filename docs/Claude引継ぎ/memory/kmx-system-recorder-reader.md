---
name: kmx-system-recorder-reader
description: 三菱システムレコーダ(RD81RC96)の記録を読むコードは KMX Assets/Scripts/SystemRecorder と SystemRecorderTest にある。読めるファイル・制約・HMX への回答（11/16）
metadata:
  node_type: memory
  type: reference
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-11-16T09:56:37.641Z
---

- KMX：Assets/Scripts/SystemRecorder/（68b53cb 2026-06-05）。書式クラス（名前空間 SystemRecorderReader、Unity 非依存）＋ SystemRecorderReader.cs の SysRecReader.ReadRecoderData(フォルダ)（ここだけ GlobalScript.useDeviceDatas・TagInfo に依存）。
- 単体の試験アプリ：C:\Users\ky11249\source\repos\SystemRecorderTest（WinForms、git 管理外）。
- 読むのは RSI・dev.mri・.mrb・.mrd のみ。EVT\EVEN2.LOG・link.mrl・sc.mrr・record.melrc・cache\ は未対応。KMX が使うデバイスだけ・変化点だけ持つ。.mrb＝最新(dtEnd)、.mrd 末尾＝最古(dtStart) の扱い（向きと差分値の意味は未検証）。
- 使う所：CanvasMenuSysRecScript（3D 再生）、TimeChart/SysRecHistoryBuilder.cs（タイムチャート）。正常時と停止時の比較機能は無い。
- 三菱の書式文書はリポジトリに無い（コメントは文書の番号付き）。所在は田中さんに。
- 11/16 HMX の調査セッション(human-machine-experience-d2)に回答：外部 API は無い、書式部分を切り出して「フォルダ→JSON」の .NET コマンドにするのを勧めた（作るかは田中さん判断）。

- 11/16 追加回答で挙げた KMX の怪しい所（未修正）：ビットデバイスの先頭番号を OffsetDec/16 にしている（先頭0以外で未検証）、T の TC 番号を start×8、差分ブロックの頭をデバイス番号でそろえ直す（64B 区切りに合わない範囲でずれる）、デバイス種別表に B/SM/SD/L/F/R が無い。HMX が読んだ記録：35 秒・差分 27,464 件・約 1.27ms ごと・新→古・差分比較単位 64B。差分の値の意味（その時刻の状態か変わる前か）は「最新の差分と基準を比べる」で HMX が確かめる予定。

関連 [[kmx-device-key-and-waits-plan]]
