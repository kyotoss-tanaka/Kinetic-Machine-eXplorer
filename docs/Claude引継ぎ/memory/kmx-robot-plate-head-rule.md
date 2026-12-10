---
name: kmx-robot-plate-head-rule
description: ロボットのアーム先端プレートは定義の図番で探し、無ければ登録したヘッドのユニットを使う（名前「ヘッド」では探さない）。全型共通。MPX-R2 追加
metadata:
  type: project
---

2026-11-09 ユーザーの決定：
- アーム先端のプレートは、定義（RobotModels.json）の名前／図番で探し、見つからなければ**登録したヘッドのユニットをプレート兼ヘッド**として使う。名前の「ヘッド」では探さない（設計者が気軽に付けるため。R9270 N1 で別組立「R9270-N2-04-移載ヘッド-1」が当たり、L2=688.7mm・回転中心がずれてヘッドが先端から外れた）。
- 2軸アーム以外も同じ作り：`RobotArmFinder.FindPlate(role, HeadObject, defaults…)` を ArmRobot・MPX-R3/R3S/R6/R2 で使う。定義で役割を書いていなければ名前で探さずヘッドのユニット。
- ヘッドのユニットの原点＝KMXTool でヘッドを付けた部品（unit の path の部品）の原点（AxisMotionBase.PreModelRestruct で容器を moveObject の位置に置く）。
- 定義の ARM・CEILING_ARM の「ヘッド」は ["W0334721-"] のみ（ユーザーがページで編集、反映済み）。

MPX-R2（S0730 S1_完成品移載）を追加：`MPX-R2.cs`。判別 W0809410-（原動部）。部品 アーム1/2/3/4・フィン・リンク1/2（両側）・プレート。r1=r2=520mm（モデルから測る）。角度の式でなく「どの点を中心にどれだけ回すか」で置く（部品の Z 軸裏返しに強い）。目標 X＝肘のある側が +、Y＝下が +（**X の向きは未確認**。初期姿勢の目標 (0, 439.5) をログに出す）。組み立て時に仮想で動かしてつながる点のずれを確認しログ。定義とページ（図付き）は R3 の前に追加済み。実機未確認。2026-11-09 プッシュ済み（KMX e9c104a）。

**Why:** ヘッドの名前の取り違えでロボットの見た目が崩れたため。
**How to apply:** 新しいロボット型を作る時も FindPlate を使う。関連 [[kmx-robot-definitions]] [[kmx-robot-definitions-artifact]] [[kmx-arm-robot-common-axis]]
