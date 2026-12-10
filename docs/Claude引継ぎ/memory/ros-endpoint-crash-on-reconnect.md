---
name: ros-endpoint-crash-on-reconnect
description: ros_tcp_endpoint v0.7.0 は Unity 再接続時にまれに exit 1 で落ちる（以前から）。2026-10-10 に respawn・生存確認・ログ保存で対策
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-10-10T06:27:55.169Z
---

現象：パネルが「稼働・未接続」のまま戻らない。move_group と kmx_planner は生きていて、ros_tcp_endpoint だけが居ない。Unity 側は "Connection to 127.0.0.1:<port> failed（拒否）" を繰り返す。

原因：Unity が再接続すると、endpoint は通信スレッドで古い購読・配信ノードを破棄して作り直す（server.py unregister_node → executor.remove_node）。これがメインスレッドの MultiThreadedExecutor.spin() と競合し、まれに exit 1 で落ちる。
- 落ちるのは毎回、"Connection from" と再登録のあと0.3〜1秒後。
- 9/29・10/9・10/10 に運転中の単独死を確認。毎回ではない（10/9 は63回目の再接続で落ちた）。
- 以前は kmx_start.sh が「launch が動いていれば何もしない」作りで、死んだ endpoint を放置していた。kmx_status.sh も endpoint を見ていなかった。

対策（2026-10-10、kmx_ros2/ と WSL ~/ros2_ws の両方に反映。コミットはまだ）：
- kmx_bringup.launch.py の endpoint に respawn=True, respawn_delay=2.0 を追加
- kmx_status.sh の running_full 判定に endpoint を追加
- kmx_start.sh：endpoint が居なければ同一条件でも stop→再起動。kmx_bringup.log を日時付きで残す（直近10本）
WSL 側の元ファイルは .bak で残している。

**Why:** 落ちた瞬間のエラー文はまだ取れていない（ログが上書きされていた）。次に起きたら kmx_bringup.<日時>.log に traceback が残るので、そこで原因を確定させる。
**How to apply:** 未接続の相談では、まず WSL で `pgrep -f default_server_endpoint` を確認する。ポートの取り合い [[ros-port-10000-conflict]] とも切り分けること。
