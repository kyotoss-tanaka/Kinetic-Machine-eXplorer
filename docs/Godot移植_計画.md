# KMX の Godot への移植（計画と決まり）

2026-12-12 作成。ブランチ `godot-port`。作業フォルダは `c:\Users\momos\source\repos\Kinetic-Machine-eXplorer-godot`（git worktree。Unity 版の作業フォルダとは別）。

## 1. なぜ移すか

- Unity は 1 ライセンス年 100 万円 × 開発者 3 人＝年 300 万円。規約上 Pro に下げられない（12/12 田中さん）。
- Godot 4（.NET 版・C#・MIT ライセンス・無料）へ、試験をしながら少しずつ移す。最終的にはこのリポジトリが Godot 版の Kinetic-Machine-eXplorer になる。
- まず評価（読み込み・描画・計算の速さを Unity 版と比べる）。結果を見て、本当に移すかを田中さんが決める。

## 2. 形

```
Kinetic-Machine-eXplorer/
├─ Assets/ Packages/ ProjectSettings/   … Unity 版（移し終わるまで動かし続ける）
├─ Core/          … エンジンに依らない C#（Unity 版と Godot 版の両方が同じソースを使う。refine-URP で作る）
├─ CoreTests/     … Core の試験（dotnet test。Unity は読まない。godot-port で作る）
├─ Godot/         … Godot 版のプロジェクト（project.godot・C#）
└─ docs/
```

- Unity は `Assets` の外を読まないので、`Godot/`・`Core/` を置いても Unity 版に影響しない。
- `Core/` は Unity からはローカルのパッケージ（`Packages/manifest.json` に `file:../Core`、package.json と asmdef）として読む。Godot からは csproj で `../Core/**/*.cs` を含める。
- 機構の解き方などは同じコードを使い、「Unity 版と同じ結果か」を同じ試験で確かめながら移す。

## 3. 進め方

1. **評価**（まだ Core は作らない）
   - 7603 の機械を Godot で読み込んで表示する。読み込み時間・メモリ・fps（全部表示してカメラを回す）を測る。
   - 公平に比べるため、3D は Unity のプレハブと同じ細かさにする（KMXTool の GLB は面を減らしてあるので、それで測ると Godot が有利に出る）。Unity から細かいままの GLB を書き出すか、Pixyz なし変換（`docs/SolidWorksからプレハブ変換_Pixyzなし_引継ぎ.md`）の途中のファイルを使う。
   - 同じ PC で Unity 版の数字も測って並べる。
2. **最初の Core**：揺動機構の解き方（`ExMechSwingInfo`）を Core に移し、Unity 版と Godot 版で同じ結果か試験で確かめる。
3. その後、機構・通信・モータ負荷・タイムチャートの順に移す（順は田中さんと決める）。

### 今どこまで（2026-12-12）

- 1. の評価は済んだ。結果は `docs/Godot移植_評価結果.md`。表示の速さは移す妨げにならない。
- 決まったこと：Godot 版の描画は Mobile（M3 の組み合わせ。田中さんが触って確認）。普段は 60fps 上限・VSync 切り（Unity と同じ）。カメラの操作は KMX の CameraController・InputManager の写し。
- 次は 2. の最初の Core。分担：順番と時期は unity-プランちゃん、Assets から Core へ動かすのは unity-コーダ君、Core の試験と Godot 側で使う所は godot-コーダ君。
- Core を置くブランチ（12/12 田中さん決定）：Core は refine-URP で作り、godot-port は refine-URP を取り込んで受け取る。Core の中身を直すのは refine-URP だけ（二つのブランチで同じファイルを直して食い違わないように）。Core の試験（CoreTests/）と Godot 側で使う所は godot-port で作る。
- 12/12 夜、2. の最初の Core が済んだ。refine-URP の 4b17687（下準備）・82df0ff（SwingSolver）を godot-port に取り込み（5547431）、Unity で書き出した 7603 の答え（swing_*.json、CAD\Test の中）と Core の答えが一致した（6ab6e3a）。maxDev が float の誤差で違った（Unity 5.08 µm・.NET 84.7 µm）ので、Core の角度を atan2・倍精度に直し（refine-URP f314d02）、答えを書き出し直した。今は maxDev 0.061 µm で Unity と同じ、残る違いはアーム角の 3e-5° だけ。試験の許す差は角度 1e-4°・maxDev 0.01 µm・長さ 1 µm（7e8bb73）。Godot 版の土台（Godot/App：M3 の見え方・KMX のカメラ・非表示・部品ごとの選択と非表示・床）と座標の変換（Godot/Bridge）もできた。
- 可動部の引き方は、KMX と同じく KMXTool が書き出す UnitInfo.json の path で引く形に直した（32114bd。7603 で可動部 44 が全部引けた）。
- 機構の Core の順（unity-プランちゃんと決めた）：揺動 → ピストンクランク → スライダークランク → レバー → ゼネバ → 並行リンク。ピストンクランク（refine-URP 822349f、揺動と共通の所は AxisSearch にまとめた）は、7603 の 4 つで Unity の答えと違い 0（0337c88）。7603 に無い機構は D974 で答えを取る順に変えた（揺動 → ピストンクランク → 並行リンク → スライダークランク・レバー・ゼネバ）。12/12 夜、6 種類とも Core に入り、.NET の Core が Unity の答えと一致した（godot-port fb0900d、CoreTests 101 本）。並行リンクの一直線の先で組み方が裏返る件は「物理的にまわらないので今のまま」（田中さん）。D974 のﾎﾙﾀﾞ供給ﾘﾌﾀｰ（スライダークランク）は「おかしい」（田中さん）ので refine-URP の Core で直した（d5948c1）。
- 12/13、Godot 版の 7603 で、機構 6 つ（ピストンクランク 4・揺動 1・並行リンク 1）が Core の Solver で主軸に付いて動き、田中さんが触って「動作 OK」（app_7603.cmd、godot-port e9f3921）。ユニットの組み方・腕に付く部品の付け替え（ExMechLooseParts）は KMX の写しで Godot/Shared に置き、付け替えは Unity と違い 0。主軸は仮に手（K・J・N）で動かしている。
- 次：動作の Core（MotionActionTable は済み 05f6da5 → 設定の型 → MotionInternal → AxisMotionBase・MotionLinear）。来たら、仮の手の動かし方を「時刻で動かす」に置き換える。
- 12/13、起動の読み込み画面を KMX の KmxLoadingScreen の写しにした（godot-port 8c48d65）。最初に描けるまで出し、読み込み中は 3D を描かない。機構の Initialize も KMX と同じくユニットの繰り返しの中へ。KMX.exe と並べて撮り、見え方は同じ（ロゴは出さない）。数は変わらず。最初に描けるまでが 5.5 → 6.2 秒（読み込みの途中で約 50 回 1 フレーム返すため。KMX と同じ形）で、「軽く速く」の作業で見直す。続けて動作の Core（refine-URP 53378aa、MotionPlan）を取り込み（c368b60）、時刻で動かす所へ進む。選択の色・挙動を KMX に合わせるのは最後（KMX は選んだ時に枠の色だけ変える）。
- 12/12 に移植を始めた。unity-コーダ君：Core の下準備（package.json・asmdef・数学の型・ログ、A のファイル 1 つで確かめる）→ ExMechSwingInfo を Core へ。godot-コーダ君：CoreTests/ の土台と Godot の csproj の準備 → 取り込み → 試験。

## 4. 決まり

- **Unity 版の作業とぶつからないように：** Unity 版は `refine-URP`（元の作業フォルダ。Unity Editor が開いている）。この worktree を Unity で開かない。`Assets` の中のファイルを Core へ動かすのは、計画の担当（KMX の計画のセッション）と順番を決めてから。KMXTool は触らない。
- **客先のデータはコミットしない：** プレハブ・GLB・プロジェクトの JSON・.sldasm は、リポジトリの外（D:\Work など）から読む。`Godot/.godot/` と取り込んだ 3D は `.gitignore` で外す。D:\Work に書いてよいのは田中さんが許した所だけ（`D:\Work\7603 リニューアルKTB初号機_オプション\CAD\Test`）。
- **コミット・push：** コミットはこの変更のファイルだけ。push は田中さんの指示があってから。コミットの最後に `Co-Authored-By: Claude <そのセッションを動かしている本当のモデル名> <noreply@anthropic.com>`（例：`Claude Opus 5.5`、`Claude Fable 5.1`。12/12 に固定の名前をやめた）。
- **ソフトを入れる時は先に聞く**（Godot .NET 版は田中さんが入れる。.NET SDK 9.0・10.0 はこの PC にある）。
- **画面の言葉は現場の用語**（可動部・固定部・動作モデル・子モデル・取付先。「動く物」は使わない）。機構の種類は正式な名前だけ（スライダークランク機構・ピストンクランク機構・ゼネバ機構・レバー機構・並行リンク機構・揺動機構）。
- 返事は日本語。
