---
name: kmx-project-merge-prefab-offset
description: 複数製番を並べるためのプレハブ初期オフセット（機番単位）と KMXTool のプロジェクト統合の設計（2026-10-21・KMX 49fafd4/ac329d2・KMXTool d333271〜78df162 プッシュ済み）
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-21T07:39:59.125Z
---

2026-10-21 実装・プッシュ済み。実機（画面）の確認はまだ。

**プレハブ初期オフセット（機番内の全プレハブ共通）**
- KMXTool：DxfFileSetting に prefabPosX/Y/Z(mm) と prefabRotX/Y/Z(度) を追加。入力欄は CmpPrmDxfFiles のプレハブ一覧の下。PrefabInfo.json の各行に pos(m)/rot を出力する。軸はスイッチと同じ Unity 軸（Y が上）。
- Unity：LoadPrefabModel の PlacePrefab で、シーンのプレハブも Addressables のプレハブも機番の Pose に置く。GlobalScript.mechPoses と mechFrames（回転のある機番だけ）を持つ。
  - スイッチ・シグナルタワーは DeviceObjects（原点）の下に置くため、Pose を掛けて置く。親がある場合は親側で打ち消されて相対位置が変わらないことを、式で確認した。
  - バケット経路は planeFrame=mechFrame でループ面を決める。手入力の経路座標は機番の回転で回す。
- 追従しない物：床 y=0、重力、コンベアの上方向（傾けた時）。ROS の障害物の AABB は、RY が 90° の倍数以外だと膨らむ（未対応）。
- ユニットはロード中に「#機番」（原点）へワールド姿勢のまま移す。そのため、ロード後にプレハブの根元を動かしても付いてこない。

**プロジェクト統合（KMXTool：ファイル → プロジェクト統合）**
- Setting/ProjectMerger.cs。A をもとに、B の機番を A のデータベース（同じ名前、無ければ最初の物）へ移す。A・B は変更しない。
- 相対パスのファイルは、AB の同じ相対パスへコピーする（パスは書き換えない）。同じ名前で中身が違えば中止する。機番が重複していても中止する。
- MMS の Setting.xml はまとめずに両方を登録する（ユーザーの指示）。名前が重なれば B 側を Setting_<機番>.xml にする。
- Addressables はコピーしない。別々に作ったカタログは同じ名前の monoscripts bundle を含むため。Unity の「Register Prefab to Addressables (Multiple Folders)」で、まとめて作り直す（製番名は G822_G823 のようにつなぐ）。
- 合わせて直した物：
  - TnDatabase の MMS 読み込み：同じ DB 名でも DB を増やさず、その中に機番を追加する（以前は同じ名前の DB が 2 つになっていた）。
  - KmxPrefab：Addressables の製番フォルダを 1 つしか残さない不具合。
- G822（K:\2025\G800\G822\06_Ｍ設計\シミュレーション）と G823 で、画面なしの統合を試して成功した（出力は破棄済み）。ユーザーは「G822 を更新中なので、まだ統合しないで」と言っている。
- ユーザーによると配列モードは必ず true。ただし G823 の Setting.xml の IsArrayMode は false。→ 2026-11-04 統合時にそろえる修正（KMXTool 411fd6c）：統合した機番の isTagArray=true、コピーした MMS xml の postgreSQL の IsArrayMode だけ true（Latin1 でバイト置換、masterLogSQL 側は触らない）。

- 2026-10-21 夕方：G822 の更新後、ユーザーの指示で Desktop\3Dシミュレータ\Project\G822_G823 SAL-300 Rod assembler and Labeler に統合した（画面なし）。その後「KMXTool で作っているので止めて OK」と言われ、こちらで作った分は 11-04 にユーザーの了承を得て削除済み。K: の G822 フォルダはユーザーが統合版（R8790_G822…_G823…）に組み替えており、元の G822 単独 json はもう K: に無い（テストはデスクトップの G822 で行う）。
- 選び方はフォルダ単位（ユーザーの指摘）。A・B はプロジェクトのフォルダを選び（中の「フォルダ名.json」か、唯一の json を使う）、保存先は場所と名前を指定して「名前\名前.json」を作る。
- 失敗談：bash で日本語パスと $N を組み立てて誤った場所（3Dシミュレータ直下）に出力した。作成日時で新規作成と確かめてから消した。日本語パスを exe に渡すときは PowerShell を使う。

**How to apply:** 統合を実行するのは、ユーザーが G822 の更新完了を知らせてから。関連: [[kmx-architecture-conventions]], [[kmx-backet-path-feature]]
