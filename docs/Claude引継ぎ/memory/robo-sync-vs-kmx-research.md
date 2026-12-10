---
name: robo-sync-vs-kmx-research
description: パナソニックコネクト Robo Sync の調査結果と KMX との比較・事業ポジション考察（2026-08 時点）
metadata: 
  node_type: memory
  type: reference
  originSessionId: 58a4000b-469f-4aec-b680-ea985e603f91
  modified: 2026-08-21T00:08:20.492Z
---

2026-08-21 に実施した Robo Sync 調査と KMX 比較の要点。

**比較レポート（アーティファクト）**: https://claude.ai/code/artifact/89d5fdb9-9da1-4dee-994d-8d29f5365f7a

## Robo Sync（パナソニック コネクト）の要点
- 2025-10-20 提供開始のロボット制御プラットフォーム（SaaS）。ROS2 ベース（公式は非公表、パートナー TechShare の資料 https://techshare.co.jp/product/dobot/panasonic/ に「ロボット制御PF（ROS2ベース）」と明記）。
- ROS2 はユーザーから完全に隠蔽。ブロック型ビジュアルプログラミング＋テンプレート＋3Dプレビューのノーコード UI。
- 対応は**協働ロボット限定**（産業用は対象外）: Universal Robots, AUBO, DOBOT, FAIRINO, FANUC, Techman。メーカー追加は Panasonic 側でのドライバ実装フロー。
- 価格: 当初 月額5万円/台 → 2026-04 に Standard 月額2万円 / 買い切り60万円（最大5台）へ再編。
- 2026-04 拡充: 画像認識強化（数量カウント・面積検査・バーコード）、1枚画像ハンドアイキャリブレーション（特許出願済）。将来はテキスト→動作シナリオ自動生成を予告。
- MoveIt2 利用有無・DDS 構成・シミュレータ実装は非公開。
- 主な出典: https://news.panasonic.com/jp/press/jn251020-1 / https://news.panasonic.com/jp/press/jn260422-2 / https://saas.connect.panasonic.com/jp-ja/robosync/

## KMX との比較の結論
- 同じ ROS2 でも立場が正反対: Robo Sync は「ROS2 を内蔵して隠す制御プラットフォーム側」、KMX は「ROS2 ネットワークに参加するクライアント（Unity デジタルツイン）側」。
- 守備範囲が重ならず競合ではない（協働ロボ制御 vs 産業用ロボ＋専用機の検証）。むしろ ROS2 ベース制御PFは KMX のトピック契約（/kmx/plan_request 等）の将来の接続先候補。
- KMX 固有の価値: DCS ゾーンのライブ可視化、Stream Motion、FANUC CSV/FTP 転送、カム機構等の自社機械モデル。

## KMX の事業ポジション考察（Claude の評価）
- 汎用シミュレータ単体販売は厳しい（RoboDK / Visual Components / Emulate3D / 無償 ROBOGUIDE が競合、機種追加の保守負担、WSL+ROS2 構成の重さ）。
- 「京都製作所の機械に付く商品力・サービス」としては強い: 自社カム機構・パラレルリンクのモデルは他社に無い参入障壁。商談デモ・SAT前検証・教育・納入後の有償デジタルツイン提供に転用可能。
- 「専用機＋ロボット＋搬送を一体検証するデジタルツイン」のポジションは競合が薄い。
- 課題: セットアップ簡略化（顧客配布はビューア＋タグ再生モードに割り切る案）、収益は機械代込み＋保守/受託型、PLC 接続のバーチャルコミッショニング実績づくり。
