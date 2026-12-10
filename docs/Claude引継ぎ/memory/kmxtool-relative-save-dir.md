---
name: kmxtool-relative-save-dir
description: KMXTool のシステム設定「保存フォルダパス」(saveDir2) が相対パスだと出力先から黙って外れていた→プロジェクトのフォルダ基準に直した（12/3 c44394f でプッシュ済み）
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-11-22T12:43:38.048Z
---

画面に出ている「保存フォルダパス」は txtSavePath2＝saveDir2（txtSavePath1＝saveDir は非表示で使われていない）。参照ボタンは GetRelativePath で、プロジェクトの下なら相対パスで入れる。

直す前（refine-AllSetting）：
- SystemSetting.saveDirs が `Directory.Exists(saveDir2)` を相対のまま見ていた → KMXTool の作業フォルダ基準になり、たいてい無いと判定され黙って外れる。
- AppDefine.OutputSettingFile も KMX.exe/sln の判定を相対のまま行っていた。
- NewProdPipeline.FindExeDir も同じ。
- 結果：strUnityDataPath（Unity 側）にだけ出て、実行環境の Datas は古いまま。どちらも無いと「出力先が設定されていません」。

2026-11-22 の直し（KMXTool・ビルド 0 エラー・12/3 c44394f で refine-AllSetting へプッシュ。同時にツリーへのドロップで開く機能 680b2ce も）：
- saveDirs プロパティを `GetSaveDirs(ProjectSetting)` に変え、project.GetAbsolutePath で絶対パスにしてから見る。
- OutputSettingFile は判定の前に絶対パスにする。FindExeDir も同じ。
- 「存在しません」の表示が saveDir（非表示の方）を出していたのを、実際の出力先に直した。

**Why:** 「出力したのに KMX.exe に反映されない」の原因になる。
**How to apply:** 実行環境の Datas が古い相談が来たら、まずこれ（直す前のビルドを使っていないか）を確かめる。関連 [[kmx-new-prod-pipeline]] [[kmxtool-encoding-caution]]
