---
name: unity-pooled-coroutine-trap
description: SetActive(false)でコルーチンは停止するが参照は残る。プール再利用でMyFixedUpdateが二度と動かなくなる罠
metadata: 
  node_type: memory
  type: reference
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-09-07T00:28:49.327Z
---

**`SetActive(false)` すると Unity はそのGameObjectのコルーチンを停止するが、
`Coroutine` の参照変数は null にならない。** 再度有効化しても
`if (coroutine == null) StartCoroutine(...)` の判定を通らず、二度と再開しない。

KMXの `BaseBehaviour` がこの形で、**プール返却されたワークは以後 `MyFixedUpdate` が
一切動かなくなっていた**（2026-09-07 修正、コミット `624f376`）。

**症状:** 時間経過でフレームレートが落ちる。
`ConveyorScript.MyFixedUpdate` が1回あたり18倍（0.216→3.88ms）、
`PlayerLoop` 22.82→101.45ms。

**原因の連鎖:** `ObjectScript.MyFixedUpdate` にある生存距離判定
（原点からの距離が `alive` を超えたらプールへ返却）が停止
→ 落下したワークが永久に残る → 全コンベアが毎サブステップ走査し続ける。
「Floor接地で消える」処理は**存在しない**。消えていたのはこの生存距離判定。

**特定の決め手:** Profiler で `ObjectScript.MyFixedUpdate` が **Calls 6（2インスタンス）**
しかないのに、診断ログの works合計 は 16 だった。動いていたのは
「まだ一度もプール返却されていない個体」だけ。

**採った対策:** `OnDisable` で参照を消す案は**派生クラスが base を呼ばないと破綻する**ため不採用。
コルーチンが生きていれば毎FixedUpdate直後に `tickFrame` を更新し、
更新が2フレーム以上止まっていたら停止とみなして張り直す（ライフサイクル非依存）。

**How to apply:**
- Unityでプールを使うとき、`Coroutine` 参照を「動いているか」の判定に使ってはいけない
- 「時間経過で重くなる」系は、まず**何が単調増加しているかをログで特定**する。
  静的解析で当たりを付けようとして何度も外した（captured/workFilters/owners/rideAnchors は
  すべて安定していた）
- 診断は「10秒ごとに各コレクションの件数を1行に出す」形が効いた

[[unity-projectsettings-reload-trap]] [[kmx-performance-profiling]]
