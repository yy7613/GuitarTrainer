# コントリビュートガイド

Issue、改善提案、プルリクエストを歓迎します。変更を送る前に、以下を確認してください。

## 開発環境

- Windows 11
- .NET SDK 10
- 必要に応じて WASAPI 対応のオーディオ入力デバイス

NuGet パッケージは初回の `dotnet build` 時に復元されます。

## ローカルでの確認

```powershell
dotnet build -c Release
dotnet run --project GuitarTrainer.Cli -c Release -- selftest
```

オーディオ処理や演奏判定を変更した場合は、必要に応じて CLI の診断コマンドも実行してください。詳しいコマンドと手動確認項目は [docs/08-testing.md](docs/08-testing.md) にまとめています。

## 変更の方針

- UI の変更では、WPF アプリを起動して表示と操作を確認してください。
- DSP や解析の変更では、`selftest` が成功することを確認してください。
- 音源、解析キャッシュ、個人設定、IDE の作業ファイルはコミットしないでください。
- 仕様や操作に影響する変更には、対応するドキュメントの更新を含めてください。
