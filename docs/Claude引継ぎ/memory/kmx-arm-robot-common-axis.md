---
name: kmx-arm-robot-common-axis
description: 2軸アーム(ArmRobot)の部品を共通の1軸まわりに「初期姿勢からの変化分」で回すように直した件（2026-10-16・R9240 C1/C5）と、向きの仮想確認ログの見方
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-10-16T08:45:18.011Z
---

2026-10-16、R9240（新型の2軸アーム C1_ROBO・C5_ROBO）で、動かすと平行リンクの接続点が最大約430mm外れた。
- 原因：二軸リンク・第一姿勢保持リンク・第二姿勢保持リンクの初期の localEulerAngles が Y=180°（CAD で Z 軸が裏返し）。従来は部品ごとに自分の Z 軸で localEulerAngles.z を決め打ちの式で入れていたため、この3つだけ逆に回った。
- 直したこと（ArmRobot.cs、未コミット）：8部品すべてを、第一アームの回転軸1本のまわりに「初期姿勢からの変化分」で回す（ApplyAngles・PartDeltas）。組み立て直後に試しの姿勢3つで6部品の向き64通りを試し、接続点（linkChecks）のずれ最小を選ぶ（DecidePartSigns）。第一・第二アームは +1 固定。天吊り（CeilingArmRobot）も同じ処理。
- 結果：C1・C5 とも「逆向き=なし・ずれ 0.0mm」。共通の軸にしただけで直った。ユーザーが動作 OK を確認。
- ログ：`[ArmRobot] <unit>: 回す向きを仮想で確認：逆向き=… つながる点のずれ 最大 …mm`。2mm 超は警告（割り当てか回転の中心を疑う）。動作中は `ずれ：…mm` が1秒に1回。
- 判別：C1/C5 は原動部が新型で W0334624 が無く、ARM の detect に W0724058-（第一アームの中の部品）を足して判別させた（ページ経由で RobotModels.json に反映済み）。
- 未確認：R8790 など既存モデルでの回帰（今のデータでは試せない）。
- F1_ROBO（MPX-R6）も同じ方式に（MPX-R6.cs）。加えて：逆解の肘の向きを初期姿勢の FK→IK 往復で選ぶ（DecideElbow）／アームが「2軸目→1軸目」に伸びなければ目標の X を反転（xSign。isRvs を切り替えても肘の選び直しと打ち消し合い無効だった）／X 反転時は θ も変換（ユーザー定義：R6 座標で X+ が 0°・下が 90°・X- が 180°。回る向きは仮想で回して決める DecideThetaSign）／MPX-RX.ForwardMPX は 1/1000 度にする前に丸める（90°→90000 が 0 に化けた）。F1 のヘッド旋回はロボットの θ ではなく別ユニット「不良排出ヘッド旋回」。ユーザー確認 OK、2026-10-16 に4コミットに分けて refine-URP へプッシュ済み（ae2aeb6 まで）。

**Why:** 新しいロボットで「回転方向が逆」と言われたら、まず部品の初期の localEulerAngles の Y=180° を疑えるように。
**How to apply:** ユーザーの希望：過去の検証情報（型・部品・初期角度・向き・ずれ）をロボットごとに残してデバッグできるようにする（設計相談中）。他の型（MPX-R3/R6 など）にも同じ問題が起きうる。関連：[[kmx-robot-definitions]]、[[kmx-robot-definitions-artifact]]
