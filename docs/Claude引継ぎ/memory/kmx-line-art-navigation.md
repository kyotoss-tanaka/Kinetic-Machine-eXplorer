---
name: kmx-line-art-navigation
description: 製造部向け線画ナビ（全体→グループ→ユニット→部品）をエディタで書き出しWebで見る。KMX実行時の線画モードは不要と決定（2026-10-28。11-04 にコミット・プッシュ済み：KMX 7c00cdf/85c3404、KMXTool 5d993d7）
metadata:
  node_type: memory
  type: project
  originSessionId: e06be3f2-6aed-4b48-b3c4-bee0cb78359f
  modified: 2026-11-07T00:21:26.570Z
---

目的（ユーザー談 2026-10-28）：製造部が配管・ユニット配置をするとき見やすくするため。スマホのブラウザから見たい。グループ(A〜Z=プレハブ)→ユニット→部品(シリンダ・センサ・モータ等)と一段ずつ入る形が理想。将来は WebGL で回せるようにしたい（今は画像ベース）。

- KMX 実行時の線画モード（Eキー）は「通常の実行時は不要」と言われ撤去済み。KMX 本体に残したのは HiddenUnit.kind（1=カバー）と、RenewHiddenObjs がカバーを非表示にしないことだけ。
- KMXTool：非表示モデル設定に「非表示 / カバー（線画の図で非表示）」タブ、HiddenModelSetting.covers、KmxHiddenUnitInfo.kind、KssDataGridView.ClearHistories。コミット済み（5d993d7）。
- カバー判定：本当の目的は「機械のアクリルカバーだけを除外」（ユーザー談 10/28）。最終＝KMXTool のカバー登録 ＋ CAD の標準品名がカバー かつ 材質がアクリル/ポリカ/PET等（R8790 で約35件）。半透明ルールは撤去：半透明はユニット内の位置決め・ガイド等のアクリル板（標準品名プレート、約100件）も消してしまうため。標準品名カバーだけだと SUS 板金カバー約370件まで消えるので不可。名前「ｶﾊﾞｰ」案も不採用（0件）。
- CAD のプロパティ：Pixyz の Metadata（getProperties）に SolidWorks のプロパティがある。KSS部品種別（購入品/部品/補材/組立/その他）、KSS標準品名、KSS材質１、KSS表面処理１、KSS熱処理、KSS部品コード、KSS図番、KSS購入品品名。値は半角カナなので NFKC で直す。今はカバー判定（標準品名）にだけ使用。加工部品を一覧に出して材質を見せる案は「加工部品の一覧は不要・今のままでOK」と言われ取りやめ（10/28）。
- エディタ書き出し：Assets/Scripts/Editor/LineArt/（PrefabLineArtRenderer＝描画、LineArtNavigationExporter＝3段の書き出し、LineArtComponentClassifier＝部品の見分け、LineArtViewer.html＝表示ページのひな形、LineArtNavigationWindow＝メニュー「Kyotoss/Export Line Art Navigation」）。出力は図ごとに PNG と .js（LineArtLoaded(名前,{image: data URI, labels: ushort RLE の base64})）、manifest.json と manifest.js、index.html。ユーザーは index.html をダブルクリック（file://）で開く→ fetch も画像の getImageData も file:// で止まるため、<script> 読み込み＋data URI にした（Edge ヘッドレスで file:// 動作確認済み）。.bin はアーティファクトで配信不可。アーティファクト v4 はまだ旧形式（fetch＋.txt）で、手元の navi.html は新形式。次に公開するときは .png/.txt を null で消してから .js を送る。既定の保存先 Documents\KMX_LineArt\<機番>。
- 見る方向は斜めの4方向 45/135/225/315°（8方向も試したが 0/90/180/270° は分かりにくいと言われ外した 10/28）。R8790 で 134MB・各方向87図。ボタンは角度表示＋⟲⟳。アーティファクトは2方向の旧版のまま（ファイル数上限）→社内Webサーバーかダブルクリックで見る。縮小は50%まで。45°と315°の図は鏡に見えるが正しい（ユーザーも納得済み）。
- 操作：右の一覧で選んで下の階層へ進むので、戻るボタンも右の一覧の上に置いた（左上のパンくずだけだと分かりにくいと言われた）。
- 部品の見分け：CAD名の決まり「項番2桁+図番コード_型式_メーカー-n」、Copy of X^元名 は ^ の後ろ。種類はメーカー＋型式の頭（SMC MGP/MY1/CDQ2→シリンダ、MH→チャック、HG-→モータ、VRGF→減速機、D-M9/EE-SX/E2E→センサ 等）。R8790 で部品1732（その他757・締結343が多い）。表示は締結とその他を最初は畳む。
- R8790 の同名プレハブは Assets/3DModels/G822 を使用（Resources/Pixyz にもある）。
- アーティファクト https://claude.ai/artifact/BGUWTbYocS21h8PrKgEdVJ （v4 で3段構成。公開元は scratchpad の nav/R8790。ファイル350個超のため3回に分けて公開）。

- HMX 連携（11/7 ユーザー「HMXの機能として使いたい」）：QDX で作る HMX 画面の電気部品リストに「アセンブリのパス」を書いてもらい、それで機器番号⇄部品をつなぐ。CAD に機器番号は無い（あるのは図番・購入品型式・KSS電気部品=1 の印 286件）。Unity の階層＝最上位/○○.sldasm/○○/ﾃﾞﾌｫﾙﾄ/＋SolidWorks のツリーそのまま（インスタンス番号付き）→ CadPath で 3 段を除く。最上位は省かない（C6 が C0 と F0 の両方にある）。
- 11/7 実装（未書き出し）：部品はノード単位（key=型式名|親）・manifest の comps[].paths・カードに CADのパス＋パスをコピー・index.html?part=<パス> と window.LineArtNav.openPart(path)（NFKC・\ 区切り可・部品の中の物は親の部品・複数ユニットなら一番小さいユニット・隠れていたら写る向き）。表示側は試しの manifest で Edge 確認済み。実データのパスは再書き出し後に確認。

- 書き出しが遅い件（11/7）：RenderTexture.GetTemporary は大きさが図ごとに違うと溜まる一方で書き出し中は解放されない→ Unity が 72GB・空き 1.3GB でディスク入れ替え（R8120 で 1 方向 9 分）。NewRT/FreeRT で都度解放に変更。透かしは PixelBounds＋SubFrame（投影を切り抜き＝画素の並び同じ）で部品の周りだけ描く。効果は未計測。PC のメモリ不足中は dotnet build も OOM → `-m:1 -nodeReuse:false` で通る。

**Why:** バッチモードは Industry Toolkit の 401 で落ちる（[[industry-toolkit-401-is-expected]]）。Unity を画面ありで -executeMethod LineArtNavigationExporter.ExportFromCommandLine -lineArtMech R8790 -lineArtOut <dir> で起動しユーザーに Continue を押してもらうか、開いている Unity のメニューから書き出してもらう。エディタ起動中は別インスタンス不可。
**How to apply:** 続きはこのファイル群から。再書き出しが要る変更（分類ルール等）はユーザーの操作が要ることを先に伝える。
