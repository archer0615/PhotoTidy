# PhotoTidy

Windows 本機照片與影片整理工具的**唯讀預覽原型**。核心 `PhotoTidy.Core` 不依賴 UI，提供 WinUI 3 可直接引用的 `OrganizePlan`、`PlanItem`、`MediaMetadata` 等模型。沒有資料庫、網路呼叫或雲端服務；CLI 不建立輸出資料夾，也不搬移、刪除、覆蓋或修改媒體。

## 需求與執行

- 安裝 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 與本機 [ExifTool](https://exiftool.org/)；ExifTool 需在 PATH，或以 `--exiftool` 指定執行檔。
- 輸入可重複提供，掃描副檔名 HEIC、HEIF、JPG、JPEG、PNG、DNG、MOV、MP4，遞迴讀取一般資料夾，跳過連結及預定輸出資料夾。

```powershell
dotnet run --project src/PhotoTidy.Cli -- --input "D:\iPhone" --input "E:\Archive" --output "D:\PhotoTidy-Preview" --exiftool "C:\Tools\exiftool.exe"
dotnet run --project src/PhotoTidy.Cli -- --input "D:\iPhone" --output "D:\PhotoTidy-Preview" --json
dotnet run --project tests/PhotoTidy.Tests
```

`--output` 是**預定目標根目錄**，預覽不會建立它。每筆包含來源路徑、目標路徑、分類、配對狀態與識別碼、拍攝時間、GPS、逐欄依據、警告；`--json` 可供後續 UI 使用。退出碼 0 表示沒有警告，1 表示預覽包含警告，2 表示參數或執行錯誤。

## 規則

1. 優先使用 EXIF `DateTimeOriginal`，其次為 QuickTime `Keys:CreationDate`、`UserData:DateTimeOriginal`、XMP；保留原始欄位與選取理由。不同可靠候選相差超過 2 分鐘則送至 `待確認\日期待確認`。不使用檔案建立／修改時間、檔名或缺少拍攝地時區的 QuickTime `CreateDate` 推算本地拍攝時間。
2. 可用時間時規劃 `年份\年月\YYYYMMDD_HHMMSS_原檔名`。無可靠時間進 `待確認\日期待確認`；沒有 GPS 不影響日期分類。GPS 只在可讀、有效範圍內顯示。
3. 唯一一張照片與一段影片的 `ContentIdentifier` 相同才確認 Live Photo。單邊識別資訊、重複識別資訊、同檔名卻缺識別資訊，或配對的時間衝突，均進 `待確認\配對待確認`。已確認配對中一端完全沒有時間時可繼承另一端的可靠時間，並留下依據。
4. 目標檔名若與現有檔案／資料夾或其他計畫項目衝突，預覽改用 `__2`、`__3` 後綴，並列出警告。所有檢查都是讀取檔案系統；不保證未來真正執行時目標未變，實際複製階段還需重新檢查並採用禁止覆蓋的原子建立。

## 真實 iPhone 樣本驗證

目前測試以假中繼資料和 ExifTool JSON 片段檢查規則；需另用使用者經 Wi-Fi 傳到 Windows、檔名未變更的真實 HEIC/HEIF、JPEG、PNG、DNG、MOV、MP4 樣本驗證各裝置與匯出途徑的 tag 群組、時區與偏移、GPS 符號、Live Photo 雙端 `ContentIdentifier`、慢動作／編輯後影片，以及缺標籤時的待確認結果。不同匯出軟體可能抹除或改寫標籤。先確認唯讀預覽結果，再考慮加入複製功能。
