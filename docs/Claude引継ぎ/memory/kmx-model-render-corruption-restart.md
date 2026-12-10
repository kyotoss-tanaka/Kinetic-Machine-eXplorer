---
name: kmx-model-render-corruption-restart
description: 起動時にモデルの見た目だけが崩れた（倍率・位置が狂って見える）件は Unity 再起動で直った。データ・プレハブ・コードは原因でなかった（2026-10-10）
metadata:
  node_type: memory
  type: project
  originSessionId: dcfbc36d-e6b5-450b-8f5c-082ab3c964cf
  modified: 2026-10-10T08:29:12.342Z
---

2026-10-10 の現象：シーンにモデルを置いて起動すると、部品が散らばり、一部が巨大に見えた。Ctrl+F5 の再読み込みでは正常だった。Unity を再起動したら直った。

調べて分かったこと：
- 段階ごとに倍率を測るログを入れて比べた。Transform の倍率は、シーンのモデル・Addressables のモデルとも、全段階で1のままだった。崩れていたのは描画だけ。
- ロード中に「Trying to render a BatchRendererGroup ... wrong cbuffer setup」の警告が出ていた。URP の GPU Resident Drawer（Universal Render Pipeline Asset の m_GPUResidentDrawerMode: 1、10/8 から有効）が疑わしい。切って試してはいないので未確定。
- ParameterLoader.LoadPrefabModel は、PrefabInfo の名前と同じルートオブジェクトがシーンにあればそれを型に使う。無いときだけ ServerData の Addressables から読む。ServerData/6780D のバンドルは 2025-10-28 製で、PackExpo 版が元と推定。シーンに置くのは Assets/3DModels/6780D 版（2026-08-07）。両者の差は部品の追加程度で、倍率の差は無い。
- Assets/StreamingAssets/Datas/ は .gitignore で Git 管理外。git diff で「データは同一」と判断してはいけない（一度それで誤った）。

2026-10-10 夕方に確定：GPU Resident Drawer を切ると起きず、入れると起きる（ユーザー確認）。ROS の再起動で再現した。切った状態で F5 すると直る。
- 有効化は 9/6（c9b2ce4）。PlayerLoop 33→18ms の効果があるので、切ったままにはしない方針。
- 崩れを起こす操作を切り分け中：ROS の Stop（切断→DCS表示を消す）か Start（再接続→SafetyZoneScript が箱を作り直す）か。ユーザーの結果待ち。
- MeshRenderer.allowGPUDrivenRendering は内部向け（API リファレンスに無い）。DisallowGPUDrivenRendering も internal クラス。GPUResidentDrawer.ReinitializeIfNeeded はエディタで設定を変えたとき用で、実行中の作り直しには使えない。

**Why:** 同じ症状を見て、データやコードの変更を疑って長く遠回りした。
**How to apply:** 見た目だけ崩れる相談では、まず Unity の再起動を勧める。続くなら GPU Resident Drawer を Disabled にして切り分ける。関連：[[kmx-load-speed]]、[[kmx-build-load-hang]]
