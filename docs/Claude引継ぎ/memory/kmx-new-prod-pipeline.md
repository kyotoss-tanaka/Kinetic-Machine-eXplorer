---
name: kmx-new-prod-pipeline
description: 新しい製番を作る流れをKMXTool「初期プロジェクト作成」のボタン一つに。KMX/KMXTool 両方プッシュ済み（2026-11-09）・線画ナビ書き出しもKMXToolから
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-11-08T23:23:12.927Z
---

正本は KMX リポジトリの docs/新しい製番を作る流れ_引継ぎ.md（2026-11-09 に今の作りへ書き直し済み）。

- 2026-11-09 プッシュ：KMX e56840f（refine-URP。シーンの機械プレハブ入れ替え＋docs）、KMXTool 532ff2c（refine-AllSetting。DlgNewProd/NewProdPipeline/KidsAccess/DlgLineArt/LineArtExport/タグ初期値/ロード確認の条件）。
- 2026-11-09 プッシュ（2回目）：KMX bc3a964（リニアのポイント表示・TP・ユニット情報）と 6fe11aa（開いている Unity で受ける KmxToolBridge・作成用シーン SimurationBuild・KMXLauncher）、KMXTool fdd1ace（UnityBridge）。実機では未確認。
- 7763（S1820）で一度通した。その後の変更（シーン入れ替え・「製番 製番名」・タグ初期値・プレハブのロード）と、KMXTool からの線画ナビ書き出しは未検証。
- Unity の StreamingAssets\Datas は今 7763 の内容。R8120 に戻す控えは scratchpad の datas_backup_R8120（ユーザーの指示待ち）。
- Addressables 作成を省くかは、ユーザーに聞いたまま未回答。
- PrefabImporter の DEV_PC 部分はこの PC では未コンパイル。
- このPCに残した未コミット：Canvas/AppSettings/MotionInternal/ResponseStats/シーン/ProjectSettings/kmx_ros2 など（別作業。触らない）。

**Why:** 作業は複数 PC・複数セッションにまたがる。
**How to apply:** 続きを頼まれたら、まず docs の引継ぎと origin の最新を見る。関連 [[kmx-line-art-navigation]] [[industry-toolkit-401-is-expected]] [[kmx-project-merge-prefab-offset]]
- 2026-11-09 追加・プッシュ済み（KMX eb8c499・KMXTool fd72719）：プロジェクト右クリック「アプリケーション書き出し...」（DlgAppBuild・NewProdPipeline.RunUpdateAsync・Unity側 mode=update）。図面更新時に、ライセンスPCは印を付けたプレハブだけ .sldasm から変換し直し、無ければUnityにあるプレハブで作る。図面フォルダ名=製番が条件（変換先は図面の2つ上のフォルダ名）。実機未確認。
