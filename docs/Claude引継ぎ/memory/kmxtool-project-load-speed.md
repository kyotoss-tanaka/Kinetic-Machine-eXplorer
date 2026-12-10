---
name: kmxtool-project-load-speed
description: KMXTool のプロジェクトを開くのが遅かった原因（ユニットごとの右クリックメニューのサブメニュー）と進み具合の窓
metadata:
  type: project
---

2026-11-09（KMXTool 0cf5fec でプッシュ済み）。D974（36MB・ユニット219）で開くのに 15 秒以上 → 約 2.4 秒。
- 原因：TnUnit のコンストラクタで右クリックメニュー（「ユニットタイプ変更」のサブメニュー）を組み立てていた。サブメニューに項目を足すと ToolStripDropDown がウィンドウのハンドルを作り Screen.FromRectangle で配置を計算するため、1 ユニット数十 ms。初めて開く時に作る（Opening で BuildMenu、e.Cancel=false）に変更。
- 内訳（直後）：ファイル 0.2 秒・JSON 0.6 秒・ツリー（表示中の TreeView）1.5 秒。
- 進み具合：`Componet/LoadingProgress.cs`（別の STA スレッドの小さな窓。画面のスレッドが止まっても動く）。OpenProject で 読み込み（バイト数）→ 設定（流れる表示）→ ツリー（TnUnit.CreatedCount／ユニット数）。変換の知らせは閉じた後に出す。
- 測り方：ビルドした KMXTool.dll を参照するコンソールで TnProject を作って時間を見る・dotnet-stack report でスタックを取る（~/.dotnet/tools にある）。

**Why:** ツリーのノードを作る処理に重い物があると、件数に比例して遅くなる。
**How to apply:** ノードを足す時は、右クリックメニュー（特にサブメニュー）を後で作る。関連 [[kmxtool-encoding-caution]]
