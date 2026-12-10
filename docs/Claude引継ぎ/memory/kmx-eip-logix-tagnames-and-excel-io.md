---
name: kmx-eip-logix-tagnames-and-excel-io
description: EtherNet/IP の Logix タグ名（メンバー・Program:・多次元）を KMX で通す直し（CipTagPath）と、直接通信の設定を 1 つの Excel で入出力する仕様（2026-12-07）
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-12-07T02:42:00.455Z
---

2026-12-07、田中さんの依頼。

- KMX：ComEthernetIP.MakeTagPath が NodeId をまるごと 1 つのシンボルセグメントで送っていた → `.` を含む名前（UDT のメンバー、Program:名前.タグ）と多次元 `[1,2]` は PLC に 0x05 で断られていた。Assets/Scripts/Com/CipTagPath.cs（新規・Unity 不使用）で区切りごとのセグメントにした。読めない書き方は今までどおりまるごと。整数のビット（Status.5）は未対応。SplitBySize の見積もりも実際のパス長に。12/07 880045b で refine-URP へプッシュ済み。
- 機番（田中さん 12/07）：Excel の機番はプロジェクトにある機番だけ。書き出しで機番の列に選択肢（入力規則）、読み込みでプロジェクトに無い機番の行は警告して読み飛ばす（貼り付けは入力規則を通るため両方）。
- 試験：QDX の plcsim_rt/build/Release/logix_rt.exe `<stem> --control --cip <port>`、stem は QDX の work/_plcsim/acd/test/program（SAL-300 のタグ表 .sym）。この PC では 44818・44919 が bind できない（Get-NetTCPConnection には出ない）→ 50123 で試した。試験クライアントは scratchpad の ciptest（CipTagPath.cs を一緒に csc でコンパイル）。直す前は全部 0x05、直した後は全部読めた。KMX 本体（Unity）をつないだ試験はまだ。
- 仕様書（Claude Docs）：https://claude.ai/artifact/GMzxuBoRNLNYAFoWgbhRke 「直接通信の設定 Excel 一括入出力 仕様書」。見本の Sheet：https://claude.ai/artifact/G4uNYcAmXan9oXg7uK4Ge7 。田中さんが Excel の形（接続先・ユニットタグ・タグ・書き方の 4 シート、全機番 1 ファイル、PostgreSQL 設定の画面にボタン）を OK。
- データタグが空の EtherNet/IP のタグは PLC のタグ名から作る（田中さんの指示）。`: . [ ] ,` は `_` に置き換える（KMX はタグ値を「名前」「名前[i]」「名前.項目」で登録するので、名前に [ や . があると取り合う。ComProtocolBase.cs 1664〜1785）。
- 元になったのは園田さんの CSV 仕様書 https://claude.ai/artifact/QvEGpTX4h6va1j1PBB8CTv （「master から分ける」は誤り：GitHub の master は最初の 2 コミットだけ。refine-AllSetting から）。
- 田中さん：今後は MMS の設定（Setting.xml）が無いプロジェクトが増える（KMXTool の新規作成は初期値のタグ）→ 画面に出ない項目で KMX が使うものは Excel に出す。調べた結果 KMX が使うのは ProgramNo（ComMicks.cs:830、MICKS のレジスタ。6780D は R21 をプログラム 1〜28 で読む）と IsUnsigned（ComEthernetIP.cs:1440、型を教わる前の書き込み）の 2 つだけ → タグのシートに「プログラム番号」「符号なし」列。使用可能タグリストの画面にも ProgramNo の欄が無い（新規では設定できない）→ 画面にも足す案。仕様書に「データの流れ」の図を足した。
- 12/07 田中さんの決定：(1) この Excel の仕様で作る・園田さんの CSV 仕様は破棄 (2) 替えられるなら EPPlus → ClosedXML（ほかの所も） (3) EIP のデータ型 None は今のまま（None はデータ型として受け、ビットは「.」で表す） (4) データタグ空は記号を _ に置き換え (5) 使用可能タグリストの画面にもプログラム番号・符号なしを足す (6) 田中さんが今のブランチ（KMXTool refine-AllSetting）で作る。仕様書の最後の章に表で記録済み。
- 12/07 田中さん「このセッションで作って」→ KMXTool refine-AllSetting で実装（12/07 4a28062 ClosedXML・1b9a98f タグの表・4188127 Excel 入出力でプッシュ済み。画面での確認は田中さん待ち）：
  - EPPlus→ClosedXML 0.105.0（csproj・Program.cs のライセンス行削除・ExcelReader を Cell/Range/GetFormattedString に、OpenWorkbook＝共有で読んでから開く・KmxDataExchangeInfo の不要 using）。
  - Setting/TagAddress.cs（レジスタの読み書きを CmpPrmTags から移す。EIP は NodeId＝PLC タグ名・RegisterType 空/0/-1・OnProtocolChanged・LogixTagName.Check/ToDataTag。名前は英字数字_、先頭区切りは「:」可＝Local:5:I.Data）。Setting/TagUsage.cs（CmpPrmTags のダブルクリックの使われ方探しを切り出し。元は結果を何にも使っていなかった）。
  - CmpPrmTags：列「プログラム番号」「符号なし」・EIP でデータタグ空なら名前を作る・保存時に EIP を XML の形へ。
  - Setting/Excel/DirectComExcel.cs（Export/Read/Summary）＋CmpPrmPostgres に「Excel に書き出す」「Excel から読み込む」（直接通信の時だけ）。読み込みは pendingImport に置き「適用」で ApplyImport、「キャンセル」で捨てる（Ctrl+Z ではない）。ユニットタグの定義は変わったタグにだけ写す（MMS のオフセット 0,1,2 と KMXTool の 0,2,4 が違うため。ApplyUnitTagsToTags は呼ばない）。
  - 試験：scratchpad の kmxtooltest（KMXTool.dll を参照するコンソール）で 7603・1503 は書き出し→読み込みで何も変わらない、1503 で EIP の名前づけ・警告・誤り、6780D でプログラム番号 20 個が残る、IO 割付・モデル定義の書き出しと読み込み（ツリーが付ける parent を試験で付ける必要あり）を確認。画面（ボタン・確かめの窓・新しい列）は動かしていない。試験で読んだ 6780D・7603 のプロジェクトファイルは directMode が False だった（ボタンは出ない。理由は未確認）。

関連 [[kmxtool-direct-com-editing]]
