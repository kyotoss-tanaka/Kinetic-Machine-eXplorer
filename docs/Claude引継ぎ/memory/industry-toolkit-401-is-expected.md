---
name: industry-toolkit-401-is-expected
description: Kinetic-Machine-eXplorer の起動時に出る com.unity.industry.toolkit の 401 は仕様通りで、Continue で進めてよい
metadata:
  type: project
---

`Packages/manifest.json` の `com.unity.industry.toolkit: 3.2.2` は Unity Industry ライセンス専用パッケージ。
このアカウントのライセンスは **Unity Personal + Asset Store**（エンタイトルメント全 55 件、industry / pixyz はゼロ）
なので、起動時に必ず HTTP 401 `You are not signed in` が出る。**サインインしても解決しない。Continue で進めてよい。**

- 2026-08-20 に本人が「pixyz はこのライセンスでは使えない、だから合っている」と確認済み。バグではない。
- 判定根拠: `%LOCALAPPDATA%\Unity\licenses\packages\packageAccessControlList.xml` が「ライセンス必須パッケージ」の一覧で、
  `com.unity.industry.toolkit` が含まれる。Pixyz 本体は含まれず単体では HTTP 200 で取得できる。
- 権限確認コマンド: `Unity.Licensing.Client.exe --showEntitlements`
  （`<Unityインストール先>\Editor\Data\Resources\Licensing\Client\`）

## 潜在的な注意点

`Assets/Scripts/Editor/PrefabImporter.cs` は Pixyz を `#if PIXYZ_PLUGIN_FOR_UNITY` ガードなしで直接参照している
（using 16 本 + 実 API 38 行）。`PIXYZ_PLUGIN_FOR_UNITY` は asmdef の `versionDefines` が
`com.unity.industry.toolkit [3.2.2]` の存在を条件に定義するため、現環境では define が立たない。
今コンパイルが通っているのは `Library/PackageCache` に Pixyz 実体が残っているからで、
**`Library` を削除すると PrefabImporter.cs がコンパイルエラーになる可能性がある**。
その場合は asmdef の versionDefines を Pixyz パッケージ自体を条件にするよう変更するのが実態に合う。
なお [[zscaler-ssl-inspection-unity]] とは別問題。
