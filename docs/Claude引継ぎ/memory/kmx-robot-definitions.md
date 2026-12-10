---
name: kmx-robot-definitions
description: ロボットの派生をコードを直さず登録する定義ファイル(Datas/Robots/RobotModels.json)。型ごとにアーム→名前の一覧。KMX開発者用
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-07T04:12:44.614Z
---

2026-10-07 に作った（未コミット）。きっかけは R8790（SAL-300）のロボット3台が認識できなかったこと。

- 定義ファイル：`Assets/StreamingAssets/Datas/Robots/RobotModels.json`。git で管理している（.gitignore で例外にした）。KMXTool の出力では消えない。コメント付き JSON、BOM なし。
- 形（ユーザーの希望で、同じ日に作り直した）：**型ごとに1件**。`{name, type, detect[], arms{アーム名: [名前…]}}`。並び順＝判別する順（GetRobotType のコードの順に合わせた）。
- 名前の書き方：`名前`＝その物、`parent:名前`＝親、`parent:parent:名前`＝親の親（R3S のプレートで使う）。上から探して最初に見つかった物を使う。
- コード：`RobotDefinitions.Finder(unitSetting, RobotType, children)` → `finder.Find(アーム名, 既定の名前…)`／`FindAll`（R3S のアーム4・5 は同じ部品が4つ）→ `finder.Log()`。定義にそのアームがあれば定義だけで探し、無ければコードの既定の名前で探す。コードの既定は、定義ファイルと同じ名前を持たせた予備。
- 対象の型：ARM・CEILING_ARM（ArmRobot.DefinitionType で分ける）・MPX_R3・MPX_R3S・MPX_R6・CRX_30iA・M_20iD25・RS007L。**パラレル4種（YF03N4・MPX_PI・MPS2_3AS・MPS2_4AS）は保留**（判別だけ）。探し方が複数取得・完全一致・入れ子と特殊なため。
- 移行で変えた動き：
  - R3 の isFin は「フィン（W0459419）が見つかったか」で決める。以前は W0282640 でも true になり、その時は fin が null で落ちていた。
  - R3 のアーム3・プレートは、フィン付きとフィン無しの図番を1つの一覧にまとめた（フィン付きを先に探す）。
  - R3・R3S・R6 は、アームが揃わない時は組み立てない（isAssembled）。R3S のフィン無しは、以前から arm3 名が "" で壊れていた。
  - axisType は R3 だけ「アーム1が見つかったら 3」にした。
- 動作確認できるモデル：R8790（ARM・CEILING・R3・R6）、R0230（R6・CRX）。R3S・M-20iD25・RS007L のモデルは無い。RS007L は以前から判別名が無い（detect 空）。
- R8790 での確認：ROBO1（天吊り）・ROBO2（R3）・ROBO3（R6）は、作り直す前の形でユーザーが OK を確認済み。R6 のアーム2-2 に W0971610 を足した。プレートが無いモデルはロボット設定で head を登録する（名前「ヘッド」で探すのは不要と言われた）。R6 でヘッドをプレートにする時は PlatePivot を作り、head_offset は回転軸まわりのねじれ角で求める。
- ユーザーの方針：KMX の開発者が新しいロボットを登録する時に使う。KMXTool で設定する必要はない。

**How to apply:** 派生ロボットは、型のアームの一覧に名前を足す（[[kmx-robot-definitions-artifact]] のページからでもよい）。新しい型は、C# クラスで Finder を使って作り、定義と、ページの TYPES に足す。関連: [[kmx-architecture-conventions]]
