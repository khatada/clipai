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

起動前にテキストをコピーしておきます。起動後は **クリップボードから追加** でも、新しいタブにテキストを取り込めます。「誤字だけ直す」などの指示を書いて **AI編集** を押します。左に原文、右に編集結果が表示されます。右側を手直しして **結果をコピー** を押すと、クリップボードに書き戻されます。

原文で一部を選択して **AI編集** を押すと、その範囲だけを編集します。原文の選択範囲外はAPIへ送信せず、結果の前後にそのまま残します。選択がなければ原文全体が対象です。

**誤字・脱字を修正** を押すと、指示を入力せずに校正を開始できます。原文を選択しているときは、その範囲だけが対象です。結果を確認したら **結果をコピー** で書き戻します。

### スクリーンショット

Windowsでスクリーンショットを撮ってクリップボードに入れ、ClipAIを起動するか **クリップボードから追加** を押します。新しい画像タブに、縦横比を保ったプレビューが表示されます。**画像をコピー** を押すと、元の解像度でクリップボードに戻せます。テキストと画像のタブは同時に開けます。

## AI接続

既定モデルは `gpt-6-luna` です。必要に応じて `OPENAI_MODEL` をResponses APIの `apply_patch` 対応モデルに設定できます。

AI編集を押すと編集対象のテキストと指示をOpenAI APIに送信します。編集ループにはResponses APIの `previous_response_id` を使います。アプリ内の `clipboard.txt` はメモリ上の作業コピーです。パッチエンジンは行単位の厳密な文脈一致でV4Aを適用し、不一致や曖昧な一致をAPIに返します。

AI編集はプレーンテキストが対象です。テキストのプレビューは原文と結果の左右表示です。

## 動作チェック

`dotnet run --project tests/ClipAi.Checks.csproj --configuration Release` で、選択範囲の合成とV4A適用をAPIキーなしで確認できます。
