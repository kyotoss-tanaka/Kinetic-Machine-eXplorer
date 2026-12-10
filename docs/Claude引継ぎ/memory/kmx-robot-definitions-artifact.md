---
name: kmx-robot-definitions-artifact
description: RobotModels.json を編集するアーティファクトのURLと、「反映して」と言われた時の書き戻し手順
metadata:
  node_type: memory
  type: reference
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-07T05:56:59.813Z
---

2026-10-07 に作った編集ページ：https://claude.ai/artifact/D4Rb3LMbBZJjQjLU64Da6c （db capability、公開範囲は本人のみ）。
ページは「型（判別順）→ アーム → 名前の一覧」で編集する。型の追加・削除はできない（型はコードにあるため）。直す時は Artifact read で HTML を取り直す。

- データ：collection `robot-models`、doc `current`。中身は `{definitions:[{name,type,detect,arms}], savedAt, appliedAt}`。ページで保存すると savedAt が更新される。savedAt > appliedAt なら「KMX に未反映」と表示される。
- 「ロボット定義を反映して」と言われたら：
  1. ArtifactData get で読む（out_dir に保存すると楽）。
  2. `Assets/StreamingAssets/Datas/Robots/RobotModels.json` に書く。
     - 先頭の説明コメントを付ける（type・name・detect・arms の説明、親の書き方、パラレルは判別のみ）。
     - BOM なし UTF-8、CRLF。arms の無い型は1行、ある型はアームごとに1行で書く。
  3. コメントを除いて JSON として読めるか確かめる。
  4. ArtifactData update で appliedAt = savedAt にする（if_version を付ける）。
- 保存すると、arms のキーの順番は store が並べ替えることがある。C# では辞書として引くので問題ない。名前の一覧の順番（探す順）は保たれる。
- ページの TYPES（アーム名・注記・既定の名前）は、各型の C# の finder.Find 呼び出しに合わせて書いてある。コードを変えたら、ページも直して同じ URL に publish する。

- 図：HTML の `<script type="application/json" id="diagrams">` に埋め込んである（約 68KB）。作り方は次のとおり。
  - prefab の YAML から、各 MeshFilter の m_LocalAABB をワールド座標→ロボットの座標に直して投影し、凸包を取る。
  - 定義の名前と同じ探し方（前順・Contains・parent:）で、部品をアームに分ける。
  - 図は型ごとに複数（例1…）。手元の R8790・R0230 と、K: の設定ファイルの全プロジェクトのロボットから作った（同じ形はまとめた）。2軸3・天吊り2・R3 5・R6 3・CRX 1。
  - ユーザーの指示：製番は書かない。灰色（アームに入らない部品）と、ねじなど 30mm 未満の部品は描かない。
  - これらの MPX・アームロボットは、アームが縦の面で動く向きで付いている（回転軸がワールドの水平方向）。図は「アームの回転軸の方向から、上下は実機の上下」で描く。
  - プレートが無くヘッドを回すロボット（R3 など）は、ヘッドを「プレート」の位置に描き、行に注記する。
  - R3S・M-20iD25・RS007L・パラレルは図なし。
- K: の設定ファイル（`K:\2024\3200\322\21_アプリケーション\設定ファイル`）：
  - プロジェクトの json の `postgresSettings[].mechSettings[].unitSettings`（木構造）で、`act.robotSetting` があるユニットがロボット。`model.parentModel{group, model}` がモデル。
  - 2026-10-07 に23台を確認した。モデルが見つかった17台は、全部判別とアーム探しが OK だった。
  - パラレル4台（Q1910）は prefab が無い。6780D の FANUC は、設定のモデル名「01S1_CRX-30IA_FANUC-1」という入れ物が無い（入れ物は -2。-1 は J 部品の名前の一部）。
  - 確認用に PNG を自前で描いて見比べた（numpy・PIL は無い）。

関連: [[kmx-robot-definitions]]
