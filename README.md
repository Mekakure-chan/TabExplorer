# TabExplorer － タブ式エクスプローラー

Windows 10（64ビット）向けのファイル管理アプリです。最大4つの枠に別々のタブを並べて、移動元と移動先を見ながらフォルダーを整理できます。

**[最新版をダウンロード](https://github.com/Mekakure-chan/TabExplorer/releases/latest)**　・　[使い方とショートカット](使い方.md)　・　[更新履歴](https://github.com/Mekakure-chan/TabExplorer/releases)

![4分割で各枠に16タブを開いた例](docs/workspace.png)

## 起動する

1. Releases の **Assets** から `TabExplorer-バージョン-win-x64.zip` をダウンロードします。GitHub が自動生成する「Source code」は開発用です。
2. ZIPをフォルダーごと展開し、`TabExplorer.exe` を起動します。インストーラーはありません。
3. 「場所・ドライブ」でフォルダーを選び、「＋」で新しいタブを開きます。右上の歯車か Ctrl＋コンマで共通設定を変更できます。

.NET Framework 4.7 以降を使用します。画像の高画質化には Microsoft Edge WebView2 Runtime も必要です。付属の DLL と Sumi フォルダーは EXE と一緒に置いてください。

更新時はファイル操作が終わってからアプリを終了し、新しい ZIP を別フォルダーに展開して起動します。タブや設定は同じ Windows ユーザーの `%LOCALAPPDATA%\TabExplorer` から引き継ぎます。

## 主な機能

- **タブと分割**　各枠のタブを色分けし、別名やピン留めを設定できます。タブの検索、枠をまたぐドラッグ、起動時の配置復元に対応しています。
- **ファイル整理**　別枠のフォルダーやタブへ直接ドロップできます。別ドライブへの操作は初期設定でコピーです。設定で移動に変更できます。
- **画像**　WebP を含むサムネイル、フォルダーの代表画像、解像度表示、Space キーでのプレビュー、ローカルでの高画質化に対応しています。

## ソースからビルドする

Windows x64 で、このリポジトリのルートから PowerShell を使用します。

1. 対応するリリースの ZIP から `TabWebP.dll` と `Sumi` フォルダーをルートにコピーします。WebP 用 DLL は、[build-webp.ps1](build-webp.ps1) に記載した libwebp と Visual Studio の x64 開発者 PowerShell でも作成できます。
2. `.\build.ps1` を実行すると、.NET Framework 付属の C# コンパイラーで `TabExplorer.exe` を作成します。
3. 検証専用の Windows 環境で `.\qa\cache.ps1` と `.\qa\run.ps1` を実行できます。GUI 試験は実際のデスクトップやクリップボードを使用します。

高画質化エンジンのソースは [engine](engine) にあります。再ビルドする場合は上記の Sumi を配置したうえで、別の作業フォルダーに npm で `esbuild`、`upscaler@1.0.0`、`@tensorflow/tfjs@4.11.0`、`@upscalerjs/esrgan-medium@1.0.0`、`@upscalerjs/esrgan-thick@1.0.0` をインストールし、`.\engine\build.ps1 -SumiProject <作業フォルダー>` を実行します。モデルと WebView2 の DLL は配布 ZIP のものを使用します。

## 同梱コンポーネント

[libwebp](libwebp-LICENSE.txt) ・ [WebView2 ライセンス](Sumi/LICENSE.txt) ・ [WebView2 通知](Sumi/NOTICE.txt) ・ [TensorFlow.js、UpscalerJS、モデルほか](Sumi/third-party.txt)
