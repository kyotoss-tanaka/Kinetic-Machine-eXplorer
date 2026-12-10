---
name: ros-wsl-cpu-load
description: VmmemWSL の CPU 負荷の原因と対策（2026-10-14）。模擬の制御ループ500Hz→10Hz、Unity の /tf 購読停止、RViz は CPU 描画で5コア食うので普段は起動しない
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-10-13T23:39:26.044Z
---

VmmemWSL（WSL 全体）の CPU 負荷の内訳と、2026-10-14 に入れた対策。

- 模擬ロボットの制御ループ（ros2_control_node）が 500Hz で空回りしていた。FANUC ドライバの実機用（Stream Motion）の既定値。KMX は計画専用で、実機の状態は OPC UA、実機の動作は CSV＋KARELなので、ROS の制御ループは運用で使っていない。
  - WSL の ~/ros2_ws/src/fanuc_driver/fanuc_hardware_interface/config/ros2_controllers.yaml の update_rate を 10 に変更（元は .bak）。FANUC パッケージのファイルなので配布キットには入らない。
  - 効果：ROS のプロセス合計がコア約0.77個分 → 約0.09個分。
- Unity の Assets/Resources/ROSConnectionPrefab.prefab の listenForTFMessages を 0 に変更（未コミット）。KMX のコードは /tf を使っていない。
- RViz は WSLg の GPU 描画だと3D表示が真っ黒なので、kmx_start.sh で CPU 描画（LIBGL_ALWAYS_SOFTWARE=1）にした。代わりにコア約5個分を使う。ユーザーの方針：RViz はデバッグ用で、普段は起動しない（Ros2Info.json の launchRviz=false）。RViz を閉じても launch 全体は止まらない。
- RViz を閉じた状態の VmmemWSL：PC 全体の 1.7%（コア0.22個分）。
- VmmemWSL は保護プロセスで、Get-Process の CPU が 0 になる。`Get-Counter "\Process(vmmemWSL)\% Processor Time"` で測る。

**Why:** 「VmmemWSL が重い」と言われたとき、RViz の CPU 描画と制御ループの周期をまず疑えるようにするため。
**How to apply:** 本来の形は、KMX 専用の起動ファイルで制御ループ自体を起動しないこと（後日の宿題）。関連：[[ros-endpoint-crash-on-reconnect]]
