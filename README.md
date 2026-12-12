# ClipAI

Windowsのクリップボードからテキストを取り込み、AIで部分編集するWinFormsアプリです。

## Windows向けの配布版

[GitHub Releases](https://github.com/khatada/clipai/releases) から `ClipAI-win-x64.zip` をダウンロードし、展開します。Windows x64向けの配布版には.NETランタイムが含まれます。AI編集を使う場合は、PowerShellでAPIキーを設定して同じセッションから起動します。

```powershell
$env:OPENAI_API_KEY = '<APIキー>'
.\ClipAi.exe
```

## ソースから起動

Windowsと.NET 9 SDKが必要です。鉤括弧の中を自分のOpenAI APIキーに差し替えてください。

```powershell
$env:OPENAI_API_KEY = '<APIキー>'
dotnet run --project .\ClipAi.csproj
```

起動前にテキストをコピーしておきます。「誤字だけ直す」などの指示を書いて **AI編集** を押します。左に原文、右に編集結果が表示されます。右側を手直しして **結果をコピー** を押すと、クリップボードに書き戻されます。

## AI接続

既定モデルは `gpt-6-luna` です。必要に応じて `OPENAI_MODEL` をResponses APIの `apply_patch` 対応モデルに設定できます。

AI編集を押すと原文と指示をOpenAI APIに送信します。編集ループにはResponses APIの `previous_response_id` を使います。アプリ内の `clipboard.txt` はメモリ上の作業コピーです。パッチエンジンは行単位の厳密な文脈一致でV4Aを適用し、不一致や曖昧な一致をAPIに返します。

初版ではプレーンテキストを扱います。プレビューは原文と結果の左右表示です。
