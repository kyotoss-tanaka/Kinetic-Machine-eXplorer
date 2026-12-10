---
name: zscaler-ssl-inspection-unity
description: 社内 Zscaler の SSL 検査は Unity ドメインが除外済み。UPM の証明書エラーが再発したら除外漏れを疑う
metadata:
  type: reference
---

社内は Zscaler で SSL インスペクションを行っており、Node.js 製ツール（Unity Package Manager など）は
Windows 証明書ストアを見ないため `unable to get local issuer certificate` が発生する。

**2026-08-20 時点で情シス対応済み**。以下 5 ドメインが SSL 検査の除外リストに入り、素の Node で HTTP 200 になる。
`packages.unity.com` / `download.packages.unity.com` / `api.unity.com` / `license.unity3d.com` / `core.cloud.unity3d.com`
（`github.com` は以前から除外済み）

再発時の切り分け — 発行者が `Zscaler` なら除外漏れ、`DigiCert` / `WR3` なら除外済み:

```powershell
$h='packages.unity.com'
$t=[Net.Sockets.TcpClient]::new($h,443)
$s=[Net.Security.SslStream]::new($t.GetStream(),$false,({$true}-as[Net.Security.RemoteCertificateValidationCallback]))
$s.AuthenticateAsClient($h); $s.RemoteCertificate.Issuer
```

暫定回避策（情シス対応が待てない他 PC 用）はユーザー環境変数 `NODE_EXTRA_CA_CERTS` に
Windows ストアから書き出した Zscaler ルート CA の PEM を指定する。生成スクリプトは
`C:\Users\ky11249\.certs\setup-unity-upm-ca.ps1`。設定後は Unity Editor と Unity Hub の完全再起動が必要
（起動中プロセスは環境変数を継承しない）。今は不要なので環境変数は削除済み。
