---
name: kmx-ads-twincat
description: Beckhoff ADS（TwinCAT 3）直接通信を KMX/KMXTool に追加（12/9 プッシュ KMX 8ddccbb・KMXTool 450b66a・実機未確認）。enum ADS=14・NetId 既定・ルート必須
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-12-09T09:44:54.094Z
---

2026-12-09 に直接通信へ ADS を追加（ユーザー指定：TwinCAT3・変数名で指定・相手は TwinCAT 実機）。両方ビルドは通り 12/9 にプッシュ済み。TwinCAT 実機では未確認。

- KMX: Assets/Scripts/Com/ComAds.cs（新規）。eProtocolType.ADS = 14（None の後ろ。KMXTool の MMS ConnectionSetting と数値を合わせる）。KmxDirectData に adsNetId / adsPort / adsLocalNetId、GlobalScript.adses、ParameterLoader で振り分け
- 仕組み：つないだら ReadState → 変数ごとに 0xF009 シンボル情報（型名）＋0xF003 ハンドル。毎周 Sum Read 0xF080 / Sum Write 0xF081。0x710/0x711 が出たらつなぎ直して取り直す（5 秒あける）
- 既定値：TCP 48898・AMS ポート 851・相手の NetId は IP＋.1.1、この PC は接続した IP＋.1.1。PLC 側にこの PC へのルートが無いと応答が無い（ログに出す）
- ユニットタグは 変数名.項目（配列は 変数名[下限+i].項目）を個別に読む。ビットのタグを WORD 等につなぐとビットに分ける
- KMXTool: TagAddress.IsPlcName（EIP と ADS）・TwinCatName.Check、接続先の表に AMS NetId / AMS ポート / この PC の NetId の列、Excel の接続先シートに 3 列追加、プロトコルを ADS にするとポート 5000→48898

**Why:** 実機で試すまで電文のずれは分からない。**How to apply:** 不具合の相談が来たら、まず Player.log/Editor.log の [ADS] 行（接続・PLC の状態・無い変数）を見る。関連: [[kmx-eip-logix-tagnames-and-excel-io]] [[kmxtool-encoding-caution]]
