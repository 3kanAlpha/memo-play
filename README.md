# MemoPlay

Nintendo DSiソフト「うごくメモ帳」で作成した`.ppm`ファイルを再生するWindowsデスクトップアプリです。

PPMの画像と音声をアプリ内でデコードするため、再生時に外部ライブラリやネットワーク接続は必要ありません。

ビルド済みの実行ファイルを[Releases](https://github.com/3kanAlpha/memo-play/releases)で配布しています。

## 機能

- PPMの画像と音声の同期再生
- ファイル選択とウィンドウへのドラッグ＆ドロップ
- フォルダー内のPPMを1フレーム目のサムネイルで一覧表示
- 再生、一時停止、シーク、コマ送り
- 再生音量の調整
- PPMに記録されたループ設定の反映
- 作者名、作者ID、作品ID、更新日時、フレーム数などの表示
- 1フレーム目のサムネイルを埋め込んだ音声付きMP4動画への書き出し

PPMの編集機能は実装していません。

## 動作環境

- Windows 10またはWindows 11
- [.NET 7 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/7.0)
- MP4を書き出す場合は[ffmpeg](https://ffmpeg.org/download.html)

`ffmpeg.exe`は、MemoPlayの実行ファイルと同じフォルダーに置くか、環境変数`PATH`から実行できるようにしてください。
PPMの再生だけであればffmpegは不要です。

## ビルドと起動

.NET 7 SDKをインストールし、リポジトリのルートで次のコマンドを実行します。

```powershell
dotnet build FlipnotePlayer.sln -c Release
dotnet run --project FlipnotePlayer -c Release
```

単一のexeファイルを生成したい場合は、以下のコマンドを実行します。

```powershell
dotnet publish FlipnotePlayer/FlipnotePlayer.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o artifacts
```

`artifacts/`に実行ファイルがビルドされます。

## 使い方

1. 「フォルダーを見る」を押してPPMが入ったフォルダーを選択するか、「PPMを開く」で`.ppm`ファイルを直接選択します。
2. ファイルブラウザでは、再生したいサムネイルをダブルクリックします。PPMファイルやフォルダーをウィンドウへドロップすることもできます。
3. 画面下部のボタン、シークバー、音量スライダーで再生を操作します。
4. 動画へ変換する場合は「MP4に保存」を押して保存先を選択します。

キーボードではSpaceで再生と一時停止、左右キーでコマ送り、Ctrl+Oでファイル選択、
Ctrl+Shift+Oでフォルダー選択を操作できます。

MP4はH.264とAACを使用し、元の256×192ピクセルを768×576ピクセルへ整数倍で拡大して保存します。
PPMの1フレーム目はMP4のカバー画像として埋め込まれます。

## テスト

`sample/`にPPMファイルがある状態で、次のコマンドを実行します。

```powershell
dotnet run --project FlipnotePlayer.SmokeTests -c Release
```

MP4の生成まで検証する場合は`--export`を付けます。

```powershell
dotnet run --project FlipnotePlayer.SmokeTests -c Release -- --export
```

## 参考リンク

- [PPM format](https://github.com/Flipnote-Collective/flipnote-studio-docs/wiki/PPM-format)
