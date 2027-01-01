# TabExplorer

最大4つのフォルダーを並べて、ドラッグで整理できるタブ式ファイル管理アプリです。

Windows 10・11（64ビット）で基本操作を確認しています。

**[最新版をダウンロード](https://github.com/Mekakure-chan/TabExplorer/releases/latest)**　｜　[使い方](使い方.md)　｜　[更新履歴](https://github.com/Mekakure-chan/TabExplorer/releases)

「Assets」から `TabExplorer-` で始まるZIPをダウンロードし、すべて展開して `TabExplorer.exe` を開きます。

![TabExplorerの全体画面。左の画像を右上の「カレンダー」にドラッグし、右下に印刷データを一覧表示した3分割の例](docs/workspace.png)

- **タブと分割を自動で復元**　次に開くと、前回の続きから作業できます。
- **画像をAIで最大4倍に拡大**　画像はPC内で処理し、元の画像を残して同じフォルダーに保存します。
- **別ドライブへのドラッグ**　コピーと移動のどちらを普段使うか選べます。

<details>
<summary>画像をどこにドロップすると高画質化できる？</summary>

上部の星付き画像アイコンにドロップします。倍率や保存形式はアイコンの右クリックで変更できます。

![画像を高画質化アイコンへドラッグする操作例](docs/upscale.png)

初回に WebView2 Runtime が必要な場合は、画面の案内からインストールできます。

</details>

<details>
<summary>別ドライブへのドラッグを「移動」に変えるには？</summary>

初期設定はコピーです。「設定」→「基本設定」で **移動する（元を残さない）** を選び、「保存」を押します。今回だけ移動するなら、`Shift` を押しながらドロップします。

![基本設定で別ドライブへのドラッグを「移動する」に切り替えた画面](docs/drive-drop.png)

</details>

<details>
<summary>動作環境とアップデート方法</summary>

Windows 10 は実機、Windows 11 は Hyper-V 上の Enterprise 26H2 評価版で、4分割・64タブの復元やフォルダー作成、名前の変更、元に戻す操作を確認しました。.NET Framework 4.7 以降を使用します。

Ver2.29以降は **設定 → アップデート → 更新を確認** から更新できます。

Ver2.28以前からの更新や手動更新では、処理が終わったらアプリを閉じ、新しいZIPを別のフォルダーにすべて展開してください。同じWindowsユーザーで新しい `TabExplorer.exe` を起動すると、タブと設定を引き継ぎます。

</details>

<details>
<summary>開発者向けのビルド手順</summary>

Windows x64 で、このリポジトリのルートから PowerShell を使用します。

1. 対応するリリースの ZIP から `TabWebP.dll` と `Sumi` フォルダーをルートにコピーします。WebP 用 DLL は、[build-webp.ps1](build-webp.ps1) に記載した libwebp と Visual Studio の x64 開発者 PowerShell でも作成できます。
2. `.\build.ps1` を実行すると、.NET Framework 付属の C# コンパイラーで `TabExplorer.exe` を作成します。
3. 検証専用の Windows 環境で `.\qa\cache.ps1` と `.\qa\run.ps1` を実行できます。GUI 試験は実際のデスクトップやクリップボードを使用します。

高画質化エンジンのソースは [engine](engine) にあります。再ビルドする場合は上記の Sumi を配置したうえで、別の作業フォルダーに npm で `esbuild`、`upscaler@1.0.0`、`@tensorflow/tfjs@4.11.0`、`@upscalerjs/esrgan-medium@1.0.0`、`@upscalerjs/esrgan-thick@1.0.0` をインストールし、`.\engine\build.ps1 -SumiProject <作業フォルダー>` を実行します。モデルと WebView2 の DLL は配布 ZIP のものを使用します。

</details>

<details>
<summary>同梱ライブラリとライセンス</summary>

[libwebp](libwebp-LICENSE.txt) ・ [WebView2 ライセンス](Sumi/LICENSE.txt) ・ [WebView2 通知](Sumi/NOTICE.txt) ・ [TensorFlow.js、UpscalerJS、モデルほか](Sumi/third-party.txt)

</details>
