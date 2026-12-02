# PhotoTidy

Windows 本機照片與影片整理計畫的唯讀原型。Core 不依賴 UI、資料庫或雲端服務。CLI 只讀取來源與既有目標路徑，輸出預覽；不建立輸出資料夾，也不複製、搬移、刪除、改名或覆蓋媒體檔。

## 執行

需安裝 .NET 10 SDK 與 ExifTool；ExifTool 可放在 PATH，或指定完整路徑。支援 HEIC、HEIF、JPG、JPEG、PNG、DNG、MOV、MP4。

```powershell
dotnet build src/PhotoTidy.Core/PhotoTidy.Core.csproj
dotnet build src/PhotoTidy.Cli/PhotoTidy.Cli.csproj
dotnet build tests/PhotoTidy.Tests/PhotoTidy.Tests.csproj
dotnet run --project tests/PhotoTidy.Tests
dotnet run --project src/PhotoTidy.Cli -- --input "D:\iPhone" --input "E:\Archive" --output "D:\PhotoTidy-Preview" --exiftool "C:\Tools\exiftool.exe"
dotnet run --project src/PhotoTidy.Cli -- --input "D:\iPhone" --output "D:\PhotoTidy-Preview" --json
```

`--output` 是預定目標根目錄，可以位於輸入資料夾內；掃描會跳過該子樹。與輸入完全相同則拒絕。重疊輸入會去重；輸入／輸出祖先上的連結會拒絕，掃描時遇到連結會跳過並警告。若列舉途中無權限或 I/O 失敗，`ScanWarnings` 會標示「Scan incomplete」與路徑。ExifTool 無法啟動會使整批預覽失敗；單檔讀取失敗才列為待確認。

退出碼：`0` 表示完整且沒有待確認或警告；`1` 表示有待確認、衝突、讀取警告或掃描不完整；`2` 表示參數／環境／整體預覽錯誤。JSON 輸出固定使用 `OrganizePlan` 結構（`Items`、`ScanWarnings`），每個項目有來源、目標、分類、配對狀態與 ID、拍攝時間、GPS、證據及警告；供後續 WinUI 3 使用。文字預覽顯示相同資訊。

## 判斷規則

- 時間候選依序取 `ExifIFD:DateTimeOriginal`、`IFD0:DateTimeOriginal`、`Keys:CreationDate`、`UserData:DateTimeOriginal`、`XMP-exif:DateTimeOriginal`、`XMP-photoshop:DateCreated`。Exif 的 `OffsetTimeOriginal` 和內嵌 offset 會保留。兩端都有 offset 時比較 UTC 瞬間；只有一端有 offset 時送待確認。無效的明示 offset 會保留原值並要求人工確認。超過兩分鐘的衝突也待確認。不使用檔案時間、檔名或缺少可靠時區的 `QuickTime:CreateDate` 猜測拍攝時間。
- 可靠日期的目標為 `年份\年月\YYYYMMDD_HHMMSS_原檔名`；日期不足為 `待確認\日期待確認`。同一 `ContentIdentifier` 恰好一張照片、一段影片且時間不衝突才確認配對；只有同來源資料夾的同檔名是待確認線索。確認配對的一端可繼承另一端可靠時間，並記錄證據。配對不確定則為 `待確認\配對待確認`。
- 確認配對共同採用照片原檔名主體及相同日期前綴。若任一目標遇到既有檔案、資料夾、其他計畫項目或來源檔案，整組採用相同 `__2`、`__3` 後綴，記錄衝突。這僅是唯讀預覽；真正複製階段仍須重新檢查並禁止覆蓋。
- ExifTool 使用 `-json -G1 -a -s -n -api LargeFileSupport=1 -- <path>`。讀取有群組名稱的 EXIF／QuickTime Keys、ItemList、UserData、XMP、GPS 欄位；`-n` 輸出數值 GPS，GPS 南／西方向取負，並限制緯度 ±90、經度 ±180。缺 GPS 不影響日期。ExifTool 的 JSON 即使加 `-a`，同名 JSON key 仍可能被抑制；人工 JSON 重複欄位會要求複核，真實媒體上的同群組重複 tag 尚需樣本確認。參見 [ExifTool JSON 說明](https://exiftool.org/exiftool_pod.html)及 [QuickTime tag](https://exiftool.org/TagNames/QuickTime.html)。

## 尚待實檔驗證

請提供經 Wi-Fi 傳到 Windows、未改名的 iPhone Live Photo HEIC/HEIF 與 MOV 成對檔，以及各一份 JPEG、PNG、DNG、MP4（若有），最好涵蓋跨時區、GPS 南／西、沒有 GPS、缺一端及重複檔名案例。以 `exiftool -json -G1 -a -s -n -time:all -gps:all -ContentIdentifier -- <path>` 核對實際群組名稱、時間及 offset、GPS 正負號、ContentIdentifier 與重複欄位。人工 JSON 測試不能取代真實 iPhone 媒體驗證。
