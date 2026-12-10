---
name: kmxtool-encoding-caution
description: KMXTool/KMXのコード編集時の注意（SJIS事故歴・数値enum永続化・ビルド検証手順）
metadata: 
  node_type: memory
  type: feedback
  originSessionId: 974b1e22-8647-4fa6-8608-fb770659bc6d
  modified: 2026-08-29T04:48:55.745Z
---

KMXTool/KMX編集時の注意点。

- KMXToolのFrmAppMain.cs/Program.csは元Shift-JISで、Edit時にUTF-8化けさせる事故を起こした（gitから復元しUTF-8(BOM)化済み）。現在リポジトリ内は全てUTF-8だが、**別リポジトリの日本語C#を編集する前は必ずエンコーディングを確認**（Readで文字化け表示＝SJISの兆候）。
- KMXTool/KMXともenumはJSONに**数値で永続化**される（JsonStringEnumConverter未使用）。enumの途中挿入は既存データを壊す。eProtocolTypeはKMXTool（MMS準拠）とUnityで数値一致が必須（EtherNetIP=11, None=12）。protocolの数値は「MMS設定からロード」時点でプロジェクトファイルに保存されるため、enum変更後は再ロードが必要。
- ビルド検証: KMXToolは `dotnet build ...KMXTool.csproj -o <scratchpad>`（bin\Debugはexe起動中ロックされがち）。Unityは `MSBuild Assembly-CSharp.csproj`（ファイル列挙式なので新規.csはCompileエントリ追加が必要。Unityが後で再生成する）。
- Unity新規.csはBOM付きUTF-8にする（既存規約）。
- CmpPrm系画面の追加パターン: Tn*ノード＋CmpPrm*(cs/Designer/resx=CmpPrmHiddenModel.resxコピー)＋FrmAppMainのビュー分岐＋AppEvent/AppDefineのcloseイベント一式。

**Why:** 同じ事故・手戻りを繰り返さないため。

**How to apply:** KMXTool/KMXのコード編集・enum追加・画面追加の際に参照。
