---
name: ros-path-planning-exec-deck
description: 経営層向け「ROSによるロボット経路計画」スライド（2026-10-09作成）のURLと、その前提になった事実（FANUC確認済み・確認工数100〜200h等）
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-10-09T01:47:16.166Z
---

2026-10-09 に経営層向けスライド（PDFで配る想定・11枚）を作成: https://claude.ai/artifact/3ZH2DgE6ado59XvGUYMKvx
（Slides 型。元ファイルはセッションの scratchpad にあったので、直すときは artifact を read してから）

その後、社内テンプレート（Documents\プレゼンテーションテンプレート.potx。京都製作所ロゴ・「N.見出し」型・本文は「セクション見出し」レイアウト）で作り直した版が本命:
Documents\ROSによるロボット経路計画.pptx / .pdf（python-pptx で生成、PowerPoint COM で画像・PDF化して確認）。
テンプレートの癖: 文字に lang="ja-JP" を付けないと和文が明朝になる。プレースホルダーの位置は left/top/width/height を全部指定しないと幅0で縦書き風に崩れる。

2026-10-09 技術交流会（社外参加あり）向けの技術資料も作成: Documents\ROS2経路計画_技術資料.pptx / .pdf（21枚）。
中身の出典は kmx_ros2/（planner_node.py が正。HANDOFF*.md は古い値あり）と WSL Ubuntu-22.04 の
/home/kmxros/ros2_ws/src/fanuc_driver/fanuc_moveit_config/config/*.yaml。社外向けなので内部パス・開発中機能(cuRobo等)は載せていない。
WSL で find / を使うと /mnt/c まで走って止まらない。対象を絞ること。

ユーザーから聞いた前提:
- 現状: 作業ポイントごとに待機位置を持ち、インターロック確認後に進入。待機位置間は経由ポイントで干渉回避。座標は大半タッチパネル手入力。
- 経由ポイント1点追加でも全品種を実機目視確認。100h以上、ひどいときは200h。製造部が困っている。
- ROSの担当は待機位置間の経路のみ。品種ごとに計画 → CSV → ロボットコントローラで実行。待機⇄作業は従来プログラム（最小限）。
- 干渉範囲は3D CADから。計画経路はKMXで確認する。
- CSVでの実行はFANUCで動作確認済み。他メーカーは今後確認。

**Why:** 同じ説明資料の改訂や、別の聞き手（製造部・顧客）向けの作り直しを頼まれる可能性が高い。
**How to apply:** ROS導入の説明を頼まれたらまずこの前提を使う。[[robo-sync-vs-kmx-research]] の ROS2 の位置づけと矛盾しないようにする。
