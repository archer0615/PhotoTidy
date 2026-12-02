# PhotoTidy

## Opt-in copy workflow (GUI)

The GUI has four explicit stages: scan preview, copy preflight, user-initiated copy, and results. Preview (including CLI `--json` and `Preview.bat`) reads source and existing destination entries but creates no output folders or media. Preflight may create and delete a temporary permission probe in the closest existing destination ancestor. Only pressing the copy button creates destination folders and copies eligible media; source media remain unchanged. The preflight summary separates ready bytes from verified targets and reports free-space errors before any copy starts.

Scan a source and select an output folder, then run **複製預檢** and **複製已確認檔案**. The preview, CLI, JSON mode and `Preview.bat` remain read-only. Copy preflight rescans metadata and compares SHA-256 fingerprints recorded during the preview; this increases scan I/O, particularly for large video collections. The copy service accepts only dated items without unresolved warnings, and treats a confirmed Live Photo pair as one eligibility decision. It checks existing targets by content and never overwrites them. New copies use exclusive temporary files on the target volume, SHA-256 validation, and a no-overwrite final move. A retry verifies any completed side before copying the missing side. Source files are never written by this workflow.

The GUI reports per-file preflight and copy outcomes in the detail pane. If a process is forcibly terminated, a `.phototidy-*.partial` file may remain in the destination; investigate it before manual removal. Real iPhone file metadata and 10,000/50,000/100,000 item performance have not yet been measured. Use actual transferred originals to verify HEIC/MOV time-zone, GPS and ContentIdentifier behavior. The copy workflow has no CLI write command.

## Windows 圖形介面（第一版）

GUI 可加入多個來源、選擇預定整理位置，再按「產生整理預覽」。掃描時可以取消；結果可搜尋來源／目標路徑、篩選待確認與警告、依路徑或拍攝時間排序，點選項目查看時間證據、原始標籤和警告。它只讀取來源與既有目的地，並不建立預定輸出資料夾，也不複製或修改媒體。返回設定後，舊預覽不代表目前檔案狀態；重新掃描會清除舊結果。

需要 Windows 10 19041 或更新版本、.NET 10 SDK（建置）、ExifTool 的 Windows `exiftool.exe`。GUI 先尋找程式旁或 PATH 中的 `exiftool.exe`；找不到時使用畫面上的選擇按鈕。空來源不會啟動 ExifTool。一般使用者只需選來源及預定整理位置；若資料夾尚不存在，可在檔案總管建立父資料夾後，於欄位輸入預定子資料夾路徑。

```powershell
dotnet restore src/PhotoTidy.Gui/PhotoTidy.Gui.csproj --source https://api.nuget.org/v3/index.json -p:Platform=x64
dotnet build src/PhotoTidy.Gui/PhotoTidy.Gui.csproj -p:Platform=x64 --no-restore
dotnet publish src/PhotoTidy.Gui/PhotoTidy.Gui.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o .\publish\PhotoTidy
```

發佈後複製**整個** `publish\PhotoTidy` 資料夾，在 Windows 檔案總管雙擊其中的 `PhotoTidy.Gui.exe`。這是未封裝的資料夾式部署；自足發佈包含 .NET runtime，`WindowsAppSDKSelfContained` 將 Windows App SDK runtime 放在輸出資料夾，無須另外安裝這兩者。ExifTool 不隨專案發佈，請自行提供 `exiftool.exe`（或合法的完整 ExifTool 發行檔組），將其放在程式旁、PATH，或在畫面選取。發佈資料夾不是單一 EXE。Windows App SDK 官方[未封裝發佈文件](https://learn.microsoft.com/windows/apps/package-and-deploy/unpackage-winui-app)與[自足部署文件](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)說明這兩種相依性。

大量檔案重複量測：在本機準備約 10,000、50,000、100,000 個受支援的測試檔，分別記錄 Windows 工作管理員的 PhotoTidy 與 ExifTool 私用工作集峰值、按取消至回到設定的秒數、掃描時拖動視窗及搜尋／排序時的反應時間；每種規模重啟程式三次，記錄檔案類型、磁碟、ExifTool 版本、Windows 版本與是否有既有目標。清單不載入縮圖，WinUI ListView 虛擬化視覺項目；Core 仍將計畫與中繼資料全部保留於記憶體，搜尋結果另保留輕量參照列。大規模量測尚須在有測試檔與套件的 Windows 主機進行。

## Preview safety notes

For a quick Windows launch, double-click `Preview.bat` and enter one source folder, the planned output folder, and optionally the ExifTool executable path. Alternatively run `Preview.bat "D:\iPhone" "D:\Organized" "C:\Tools\exiftool.exe"` from a command prompt. The batch file keeps the console open when launched interactively. Use the CLI directly for multiple `--input` folders or `--json` output.

The preview checks every target's parent directory, including the output root. If any required directory is occupied by a file, preview fails with exit code 2; changing the filename suffix cannot resolve this conflict. A confirmed unique ContentIdentifier photo/video pair remains confirmed when a third same-basename file has no identifier. A contradictory identifier on an opposite-kind same-basename file sends the pair to review.

An empty source can produce an empty preview; it does not validate whether ExifTool is installed. ExifTool JSON parser fixtures do not establish the tags emitted by real iPhone files transferred over Wi-Fi. Verify real HEIC/HEIF and MOV samples before relying on those fields for a future copy workflow.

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
