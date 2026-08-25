# Codex Rate Tray

Codex の5時間枠と週枠のレート制限残量を、Windows の通知領域（タスクバー右下）へ表示する小さな常駐アプリです。

![通知領域での表示例](package/assets/tray-example.png)

## 主な機能

- 10秒ごとに5時間枠と週枠の残量・リセット時刻を更新
- オレンジのアイコンで5時間枠、緑のアイコンで週枠を表示
- 透明背景のピクセル数字で、残量を 0〜99 で表示（100% は表示上 `99`）
- それぞれの残量が10ポイント以上下がったときだけ通知（メニューでオン／オフ可能）
- Windows ログオン時の自動起動
- 左クリックまたは右クリックで、両方の残量・リセット時刻・手動更新を確認
- メニューから [TiboのX](https://x.com/thsottiaux) を開くリンク

## 導入

配布用のZIPを展開し、`Install.cmd` を実行してください。詳しい手順は [導入手順書](package/導入手順書.html) を参照してください。

ソースからビルドする場合は、PowerShell で次を実行します。

```powershell
.\package\Build.ps1
```

ビルド後、`package/Install.cmd` を実行します。

## 注意

このアプリは Codex CLI の `codex app-server` と `account/rateLimits/read` を利用します。これは将来変更される可能性があるため、動作確認済みの Codex CLI バージョンを専用に利用します。
