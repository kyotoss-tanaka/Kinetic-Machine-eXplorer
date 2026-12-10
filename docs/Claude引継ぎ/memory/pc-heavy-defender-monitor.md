---
name: pc-heavy-defender-monitor
description: PC が重い時の切り分け（2026-10-19/21）。原因は ROS ではなく Defender(SenseIR/MsSense/MsMpEng)＋SKYSEA。記録スクリプトの場所と測り方の罠
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-12-02T08:02:34.447Z
---

2026-10-19 と 10-21 に「PC が重い・キーボードが遅い・Unity が遅い」。どちらも WSL/ROS は無関係（10/19 は2日起動しっぱなしの ROS も止めたが、重さの本体は別）。
- CPU 全体 64〜90%、カーネル時間 24〜37%。上位は MsMpEng（ウイルス対策）・MsSense（Defender for Endpoint）・SenseIR（自動調査。10/19 8:48〜 と 10/21 15:44〜。PowerShell を十数本起動する）・CtlCli（SKYSEA）。Unity 自体は 1〜8%。
- SenseIR の起動はイベントログ（Microsoft-Windows-SENSE/Operational）に残らない。プロセスを見張るしかない。除外設定(Get-MpPreference)は管理者でないと見えない。会社管理のソフトなので止めない。相談先は情報システム（Unity のプロジェクト・Library・エディタを除外してもらう案）。
- 記録スクリプト：`%USERPROFILE%\Documents\pc_load_monitor.ps1`（30秒ごと・`Documents\pc_load_log\pc_load_yyyyMMdd.csv`・`-Once` で1回だけ）。10/21 16:18 に最小化ウィンドウで起動した。
- 測り方の罠：Get-Process では Defender のプロセスの CPU 時間が読めない（0 になる）→ パフォーマンスカウンター（\Process(*)\% Processor Time ÷ 論理コア数）で測る。PowerShell 5.1 は BOM なし UTF-8 の .ps1 の日本語で壊れるので BOM 付きで保存。wsl.exe に `bash -c '…$VAR…'` を渡すと `$` が消えるのでスクリプトファイルにして渡す。

- 2026-11-09 14:16 も同じ形：CPU 93%・カーネル 54%。SenseIR 13:30〜、MsSense は 6:00 に再起動。加えて WSL で `scripts/build-view-arm64.sh`（hmx-view の arm64 パッケージを tar+gzip、1.2GB）が 14:10〜 動いて 1 コア使用（KMX とは別作業）。記録スクリプトは 10/27 で止まっていた。WSL は `wsl -e sh -c "ps -eo pcpu,etime,args --sort=-pcpu"` で中身を見る。

- 2026-11-11 14:35 ごろ「ものすごく重い」（調べ始めた時は収まりかけ・記録無しで特定できず）。SenseIR・スキャン・WSL・メモリ(空き20GB)・ディスク(98%空き)は無関係。見つかったこと：
  - **CPU のクロックが AC 接続中でも 1,092MHz 固定（% Processor Performance 43〜46%）**。電源プラン「パナソニックの電源管理」の最大状態は 100%、温度の制限(Throttle Reasons)も 0 → 絞っているのは別（パナソニックの電源ユーティリティ／Intel の熱制御の疑い・管理者でないと見えない）。性能が半分なので、普段の常駐ソフト(MsMpEng・MsSense・SKYSEA・WMI・Edge・VS Code)だけで 80〜90%、待ち行列 32。論理コアが 13 と出る（Core Ultra 7 165H）。
  - **SenseNdr.exe（Defender for Endpoint）が 11/02 12:44 から約 5 分ごとに異常終了**（c0000005・v2.4.0.9・14 日で 2,835 回）。1 秒ごとに見たら異常終了の瞬間に重くはならない→重さの原因ではないが情報システムへ報告すべき異常。
  - WUDFHost(pid 2840) が電源プランを数秒ごとにリセットする警告（UserModePowerService id=12）が作業中だけ 1 時間 500〜1,200 回。電源管理のドライバーと思われ、クロックの件と関係する可能性（未確認）。
  - 数秒ごとの `powershell -EncodedCommand`（Write-Result・AST 解析）は Claude Code のコマンド確認で、こちらがコマンドを打つ時だけ。調査そのもの(powershell)も 10〜30% 使う。
  - 測り方：クロックは `\Processor Information(_Total)\% Processor Performance`。異常終了は Application の id=1000。記録スクリプトは 10/27 から止まったまま。

- 2026-11-14 クロックの続き：**ファームウェア（BIOS/EC）が絞っている**と判明。System ログ Kernel-Processor-Power id=37「プロセッサのスピードはシステム ファームウェアによって制限されます」（11/12 12:04・11/13 12:04・18:13 再起動直後）。`% Performance Limit`=52・Performance Limit Flags=2・1092MHz（最大 3800）が **AC でも電池でも同じ**。温度の制限 0。Kernel-Power id=105（電源の切り替え）が 11/12・11/13 に各 12 回、電池だけで 14% まで使った時間もある。System ログは 11/11 16:26 より前が残っていない（いつからかは不明）。Windows Update はアプリの実行環境だけ。常駐：Intel DTT(dptftcs)・Intel IPF(ipfsvc)・Panasonic PC快適NAVI・BattMon。疑い：AC アダプタの電力不足（純正以外・USB-C・ドック）、パナソニックの省電力設定（BIOS/快適NAVI）。切り分け：純正アダプタを直接挿して再起動→ % Performance Limit を見る。だめなら情報システムへ id=37 を添えて。共有メモリの測り方は scratchpad の shm_probe.ps1。機種は Let's note FV5（CF-FV5-2、BIOS V1.50L10 2024/08/26）。電源プランの最大状態 100%・ブースト等の隠れ設定は見えない。入っている物：PanasonicPCSettingsUtility（PC設定ユーティリティ）・PC快適NAVI（PCComfortAgent_PowerSaver あり）・Intel DTT/IPF。Web では「充電優先モード（電池約50%以下で CPU の最大性能を制限）」がある機種あり。上げる方法の候補：純正アダプタ直挿し・PC設定ユーティリティ/快適NAVI の電池と省電力の設定・BIOS 更新（情報システム）。

- 2026-11-14 18:12「Defender の検査が重い」→ レポート（Claude Docs）https://claude.ai/artifact/WWUdGn18qTiMjTKLdFCrnM 。MsMpEng 4〜14%（平均9%）で単独トップだが PC 全体 99%・カーネル 37〜45%・1092MHz。起動24hの累計 MsMpEng 50,860s / MsSense 16,542s / CtlCli 19,572s（3つで約1コア）。夜のクイックスキャン 28分→45分→61分と伸びている。設定：ScanAvgCPULoadFactor 50・ScanOnlyIfIdle・DisableCpuThrottleOnIdleScans True。Defender 更新 11/02 12:43（4.18.26100.4）の1分後から SenseNdr 異常終了（24hで308回、継続中）。MsMpEng の IO カウンターは保護プロセスで 0。測定スクリプト scratchpad の defender_probe.ps1。
- 同日 21:38 も重い：MsMpEng 5〜15% で同じ程度。他に vue-tsc（HMX の型チェック 21:23〜）・SenseIR 起動 21:20（CPU 2秒で静か）・WmiPrvSE 6〜9%（起動からの累計 29,379 秒）。WMI-Activity の 5858 を見ると **McAfee Client Argent Service（McCAgt.exe）が 15 秒ごとに `SELECT * FROM Win32_Process Where Name='mcmanage.exe'`**（2 時間で 480 回）→ WMI の負荷の一因の疑い（未確認・情報システム案件）。Get-Counter の Process(*) は重い時に 1 回 20 秒かかる → Win32_Process の CPU 時間を 8 秒あけて 2 回取って差を見る方が速い。

- 2026-12-02 16:3x 再び「温度は低いのに 1.2GHz しか出ない・純正 AC」：% Performance Limit=52・Flags=2・1092MHz のまま（11/14 と同じ）。AC Online・充電中 11W・電池 91%。id=37（Kernel-Processor-Power・ファームウェアによる制限）が 12/02 10:32 にも出ており、起動（11/30 8:56）からずっと制限中。Core Temp：パッケージ 15.1W（TDP 28W）・倍率 18・実効 1.4GHz・最高 90℃前後。Windows の電源プランの隠れ設定（powercfg /qh）にも制限は無い→**純正 AC でも直らないので、アダプタではなく BIOS/EC 側**。Kernel-Power 105（電源の変更）が今日 6 回、スマートカードリーダーの再接続と同時刻（ドックか USB-C の抜き差しの疑い・未確認）。

**Why:** 「また重い」と言われた時に、ROS を疑う前に Defender/SKYSEA を見られるように。
**How to apply:** まず CSV を見て、重かった時刻の SenseIR調査・上位5 を確認する。関連：[[ros-wsl-cpu-load]]
