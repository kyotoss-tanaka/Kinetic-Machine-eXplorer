---
name: kmx-build-load-hang
description: 実行ファイルがローディング100%で止まる時の調べ方（Player.log の場所）と、2026-10 の原因（TMP の文字幅測定・ROS の WSL 判定）
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-08T04:09:52.483Z
---

実行ファイルがローディング画面のまま止まった時は、まず Player.log を見る。
場所：`%USERPROFILE%\AppData\LocalLow\Kyoto Seisakusho Co., Ltd_\<productName>\Player.log`（会社名の末尾の「.」は「_」になる）。

2026-10-07 の例：「Organize Unit：最後のユニット」100% で止まった。ROS が原因と思われていたが、違った。
- 本当の原因：CanvasMenuBaseScript.InsetEdgeItems が、非表示の物も含めて全部の TMP_Text で GetPreferredValues を呼んでいた。実行ファイルでは、まだ表示していない文字はマテリアルが null で、MaterialReference の中で NRE になる。
- その結果 Awake が途中で止まり、ロードの最後の menuInfoScript.SetEvents → ResetEvents でも NRE になる。そこで LoadParameter のコルーチンが止まっていた。エディタでは再現しない。
- 直したこと（未コミット）：
  - 文字幅は、表示中でフォントとマテリアルがある文字だけ測る（try/catch も付けた）。
  - ParameterLoader の SetEvents 呼び出し（2か所）を try/catch で囲み、ロードは最後まで進めるようにした。
- ROS：ユーザーの希望で、WSL に Ros2Info.json の wslDistro が無い PC では ROS 連携を無効にした。
  - 判定は ComRos2Launcher.IsWslDistroInstalled。reg.exe で HKCU\...\Lxss の DistributionName を読み、3秒で打ち切る。wsl.exe は呼ばない（未導入 PC ではインストールの入力待ちになり得るため）。
  - 接続先 ip が自分の PC（127.0.0.1 / localhost / ::1）の時だけ判定する。
  - 2026-10-08 にユーザーが「ROS は OK」と確認した。修正後のビルドは Load Finished まで進んだ。

**How to apply:** 「固まる」と言われたら、推測せずに Player.log の最初の例外を探す。起動中に UI を組む処理で、非表示の TMP の寸法を測らないこと。
