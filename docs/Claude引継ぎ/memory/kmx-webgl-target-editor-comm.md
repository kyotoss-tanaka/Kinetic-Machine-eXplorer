---
name: kmx-webgl-target-editor-comm
description: エディタのビルド先がWebGLのままだと直接通信がつながらない（pingスタブ）。WebGLビルドはそもそも直接通信なし
metadata:
  node_type: memory
  type: project
  originSessionId: 80739915-7993-442e-b74f-66c6954f79c8
  modified: 2026-10-06T00:29:59.521Z
---

2026-10-06 に起きたこと。HMX 用に WebGL をビルドした後、エディタで直接通信（MC・MICKS・OPC UA）が全部つながらなくなり、Ping も Connected も False になった。ユーザーはポートの変更のせいだと思っていた。

- 原因：ビルド先が WebGL だとエディタでも `UNITY_WEBGL` が有効になり、`ComProtocolBase.SendPing` が WebGL 用のスタブ（必ず false）になる。`Connect()` は IsPing が true の時だけ接続を試みるので、どこにもつながらない。
- 見分け方：Assembly-CSharp.csproj の DefineConstants に `UNITY_WEBGL` / `PLATFORM_WEBGL` がある。Direct Com Info で全部の接続先が Ping False、R:0 / S:0 になる。
- 対処：ビルド先を Windows に戻すと通信できた（ユーザーが確認済み）。コードでも `#elif UNITY_EDITOR` の分岐で .NET の Ping を使うようにした（未コミット）。
- WebGL ビルドでは、PLC への直接通信はもともとしない（ブラウザから TCP/UDP は使えない）。ComHmi（HMX 経由）か ComInner だけで動く。

**How to apply:** 「通信できない」と言われたら、まずビルド先が WebGL になっていないかを確認する。関連: [[kmx-architecture-conventions]]
