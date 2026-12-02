using PhotoTidy.Core;

var passed = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
void Run(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine($"PASS {name}");
}
static CaptureCandidate At(string tag, int day, int hour = 12, int priority = 0) =>
    new(tag, "2026:11:" + day, new DateTime(2026, 11, day, hour, 0, 0), null, priority);
static ScannedMedia Media(string file, MediaKind kind, string? id = null, params CaptureCandidate[] times) =>
    new(Path.Combine("C:\\source", file), kind, new(times, null, id, [], []));
var output = Path.Combine(Path.GetTempPath(), "PhotoTidy-tests-" + Guid.NewGuid().ToString("N"));

Run("有衝突的時間進入日期待確認並保留各欄位依據", () =>
{
    var plan = PlanBuilder.Build([Media("IMG_1.HEIC", MediaKind.Photo, null, At("EXIF", 20), At("XMP", 21, priority: 1))], output);
    Check(plan.Items.Single().Category == PlanCategory.DateNeedsReview, "conflict category");
    Check(plan.Items.Single().Evidence.Count(x => x.Conclusion.Contains("拍攝時間")) == 2, "time evidence");
    Check(plan.Items.Single().Warnings.Any(x => x.Contains("衝突")), "conflict warning");
});
Run("無拍攝時間且無 GPS 進入日期待確認", () =>
{
    var item = PlanBuilder.Build([Media("IMG_2.DNG", MediaKind.Photo)], output).Items.Single();
    Check(item.TargetPath.Contains(Path.Combine("待確認", "日期待確認")), "no date destination");
});
Run("同名計畫與已存在目標均不覆蓋", () =>
{
    Directory.CreateDirectory(Path.Combine(output, "2026", "202611"));
    var file = "20261120_120000_IMG_3.jpg";
    File.WriteAllText(Path.Combine(output, "2026", "202611", file), "existing");
    try
    {
        var plan = PlanBuilder.Build([
            Media("IMG_3.jpg", MediaKind.Photo, null, At("EXIF", 20)),
            new ScannedMedia(Path.Combine("C:\\other", "IMG_3.jpg"), MediaKind.Photo,
                new([At("EXIF", 20)], null, null, [], []))], output);
        Check(plan.Items[0].TargetPath != plan.Items[1].TargetPath, "unique plan targets");
        Check(plan.Items.All(x => x.Warnings.Any(w => w.Contains("同名"))), "conflict warnings");
        Check(File.ReadAllText(Path.Combine(output, "2026", "202611", file)) == "existing", "existing untouched");
    }
    finally { Directory.Delete(output, true); }
});
Run("一致識別資訊的 Live Photo 共用照片拍攝時間", () =>
{
    var plan = PlanBuilder.Build([
        Media("IMG_4.HEIC", MediaKind.Photo, "live-42", At("EXIF", 20)),
        Media("IMG_4.MOV", MediaKind.Video, "live-42")], output);
    Check(plan.Items.All(x => x.PairStatus == PairStatus.Confirmed && x.Category == PlanCategory.Dated), "pair status");
    Check(plan.Items.Select(x => x.CaptureTime).Distinct().Count() == 1, "inherited time");
});
Run("同檔名但缺識別資訊進入配對待確認", () =>
{
    var plan = PlanBuilder.Build([
        Media("IMG_5.HEIC", MediaKind.Photo, null, At("EXIF", 20)),
        Media("IMG_5.MOV", MediaKind.Video, null, At("Keys", 20))], output);
    Check(plan.Items.All(x => x.Category == PlanCategory.PairNeedsReview), "weak filename hint");
});
Run("重複識別資訊不做任意配對", () =>
{
    var plan = PlanBuilder.Build([
        Media("A.HEIC", MediaKind.Photo, "duplicate", At("EXIF", 20)),
        Media("B.HEIC", MediaKind.Photo, "duplicate", At("EXIF", 20)),
        Media("A.MOV", MediaKind.Video, "duplicate")], output);
    Check(plan.Items.All(x => x.Category == PlanCategory.PairNeedsReview), "ambiguous identifier");
});
Run("ExifTool JSON 解析時區、GPS 與配對識別資訊", () =>
{
    var metadata = ExifToolReader.ParseJson("""[{"ExifIFD:DateTimeOriginal":"2026:11:20 13:14:15","ExifIFD:OffsetTimeOriginal":"+09:00","GPS:GPSLatitude":35.1,"GPS:GPSLongitude":139.2,"Keys:ContentIdentifier":"id-123"}]""");
    Check(metadata.CaptureTimes.Single().Offset == TimeSpan.FromHours(9), "offset");
    Check(metadata.Gps?.Latitude == 35.1 && metadata.ContentIdentifier == "id-123", "gps/id");
});
Run("有拍攝時間而沒有 GPS 仍照日期分類", () =>
{
    var plan = PlanBuilder.Build([Media("IMG_6.PNG", MediaKind.Photo, null, At("XMP", 20))], output);
    Check(plan.Items.Single().Category == PlanCategory.Dated, "gps must not be required");
});
Run("Live Photo 兩端日期衝突進入配對待確認", () =>
{
    var plan = PlanBuilder.Build([
        Media("IMG_7.HEIC", MediaKind.Photo, "pair", At("EXIF", 20)),
        Media("IMG_7.MOV", MediaKind.Video, "pair", At("Keys", 21))], output);
    Check(plan.Items.All(x => x.Category == PlanCategory.PairNeedsReview), "pair date conflict");
});
Run("掃描預覽不建立輸出資料夾或修改輸入檔案", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-scan-" + Guid.NewGuid().ToString("N"));
    var input = Path.Combine(root, "input");
    var destination = Path.Combine(root, "preview");
    Directory.CreateDirectory(input);
    var source = Path.Combine(input, "IMG_8.HEIF");
    File.WriteAllText(source, "keep-original-bytes");
    try
    {
        var plan = new MediaScanner(new StubReader()).PreviewAsync([input], destination).GetAwaiter().GetResult();
        Check(plan.Items.Single().Category == PlanCategory.Dated, "preview item");
        Check(!Directory.Exists(destination), "no destination directory");
        Check(File.ReadAllText(source) == "keep-original-bytes", "source unchanged");
    }
    finally { Directory.Delete(root, true); }
});
Console.WriteLine($"{passed} tests passed");

sealed class StubReader : IMetadataReader
{
    public Task<MediaMetadata> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new MediaMetadata([new("ExifIFD:DateTimeOriginal", "2026:11:20 12:00:00", new DateTime(2026, 11, 20, 12, 0, 0), null, 0)], null, null, [], []));
}
