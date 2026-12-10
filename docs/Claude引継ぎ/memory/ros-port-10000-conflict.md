---
name: ros-port-10000-conflict
description: Path Planning が Running/Disconnected のとき、Windows 側でポート10000 を他プロセスが握っている（2026-10-09 は Claude Code 拡張の MCP サーバー）
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-10-10T06:36:34.112Z
---

2026-10-09 に起きた現象：KMX の Path Planning パネルが「ROS2 Running/Disconnected」になった。
WSL の中では ros_tcp_endpoint が「Starting server on 0.0.0.0:10000」とログに出していたが、実際には待ち受けていなかった（ss -ltn に出ない）。

原因：WSL は networkingMode=mirrored（C:\Users\ky11249\.wslconfig）で、Windows とポート番号を共有している。
Windows 側では VS Code の Claude Code 拡張の MCP サーバーが 127.0.0.1:10000 を握っていた。
この拡張は起動のたびにランダムなポートを使い、その日はたまたま10000になった。ログは %APPDATA%\Code\logs\<日時>\window*\exthost\Anthropic.claude-code\Claude VSCode.log の "MCP Server running on port N"。

**Why:** endpoint は bind に失敗してもエラーを出さないので、ROS 側だけ見ても原因が分からない。
**How to apply:** Disconnected の相談では、まず Windows で `Get-NetTCPConnection -LocalPort 10000` を確認する。VS Code が握っていたら、ウィンドウを再読み込みして別のポートにしてもらい、その後 KMX で Restart する。
2026-10-09 の応急処置：急ぎの動作確認のため、ポートを一時的に10010へ変更した。変更箇所は Assets\StreamingAssets\Datas\Ros2Info.json の port と、WSL の ~/ros2_ws/src/kmx_planner/launch/kmx_bringup.launch.py の ROS_TCP_PORT。
2026-10-10 に両方とも10000へ戻した（WSL の起動ファイルはリポジトリ版と一致）。

関連：[[kmx-build-load-hang]]（ROS は WSL が無いと無効）、[[kmx-webgl-target-editor-comm]]
