using PhotoTidy.Core;
using System.Security.Cryptography;

var passed = 0;
var skipped = 0;
void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
void Run(string name, Action action)
{
    try { action(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (SkipTestException ex) { skipped++; Console.WriteLine($"SKIP {name}: {ex.Message}"); }
}
static CaptureCandidate At(int hour = 12, int day = 20, int priority = 0, TimeSpan? offset = null) =>
    new("Time" + priority, $"2026:11:{day} {hour}:00:00", new DateTime(2026, 11, day, hour, 0, 0), offset, priority);
static ScannedMedia Media(string name, MediaKind kind, string? id = null, params CaptureCandidate[] times) =>
    new(Path.Combine(Path.GetTempPath(), "photo-tidy-test-input", name), kind, new(times, null, id, [], []));
var output = Path.Combine(Path.GetTempPath(), "photo-tidy-test-output-" + Guid.NewGuid().ToString("N"));

Run("same instant with different offsets", () =>
{
    var decision = CaptureTimeSelector.Select(new([At(12, offset: TimeSpan.FromHours(8)), At(4, priority: 1, offset: TimeSpan.Zero)], null, null, [], []));
    Check(decision.LocalTime?.Hour == 12 && decision.Warnings.Count == 0, "same instant");
});
Run("time without comparable offset requires review", () =>
{
    var decision = CaptureTimeSelector.Select(new([At(offset: TimeSpan.FromHours(8)), At(priority: 1)], null, null, [], []));
    Check(decision.LocalTime is null && decision.Evidence.Count == 2, "missing offset");
});
Run("conflicting capture times preserve candidates", () =>
{
    var decision = CaptureTimeSelector.Select(new([At(), At(day: 21, priority: 1)], null, null, [], []));
    Check(decision.LocalTime is null && decision.Evidence.Count == 2, "time conflict");
});
Run("invalid explicit offset remains visible and requires review", () =>
{
    var metadata = ExifToolReader.ParseJson("""[{"ExifIFD:DateTimeOriginal":"2026:11:20 12:00:00","ExifIFD:OffsetTimeOriginal":"+99:00","Keys:CreationDate":"2026:11:20 12:00:00+08:00"}]""");
    Check(CaptureTimeSelector.Select(metadata).LocalTime is null && metadata.Evidence.Any(e => e.Value!.Contains("+99:00")), "invalid offset");
});
Run("invalid inline offset and bare QuickTime create date", () =>
{
    var metadata = ExifToolReader.ParseJson("""[{"Keys:CreationDate":"2026:11:20 12:00:00+15:00","QuickTime:CreateDate":"2026:11:20 12:00:00"}]""");
    Check(metadata.CaptureTimes.Count == 0 && metadata.Warnings.Count > 0, "untrusted time");
});
Run("GPS signed and missing, date independent", () =>
{
    var metadata = ExifToolReader.ParseJson("""[{"ExifIFD:DateTimeOriginal":"2026:11:20 12:00:00","Keys:GPSCoordinates":"+25.3-121.5/"}]""");
    Check(metadata.Gps?.Longitude == -121.5, "signed GPS");
    var missing = ExifToolReader.ParseJson("""[{"ExifIFD:DateTimeOriginal":"2026:11:20 12:00:00","GPS:GPSLatitude":100,"GPS:GPSLongitude":120}]""");
    Check(missing.Gps is null && CaptureTimeSelector.Select(missing).LocalTime is not null, "invalid GPS no date impact");
});
Run("repeated ExifTool JSON field requires review", () =>
{
    var metadata = ExifToolReader.ParseJson("""[{"ExifIFD:DateTimeOriginal":"2026:11:20 12:00:00","ExifIFD:DateTimeOriginal":"2026:11:21 12:00:00"}]""");
    Check(CaptureTimeSelector.Select(metadata).LocalTime is null &&
        metadata.Evidence.Any(e => e.Conclusion.Contains("Repeated")), "duplicate JSON key");
});
Run("conflicting identifier tags cannot confirm a pair", () =>
{
    var metadata = ExifToolReader.ParseJson("""[{"Keys:ContentIdentifier":"one","ItemList:ContentIdentifier":"two","ExifIFD:DateTimeOriginal":"2026:11:20 12:00:00"}]""");
    var photo = Media("P.HEIC", MediaKind.Photo, "one", At()) with { Metadata = metadata };
    var plan = PlanBuilder.Build([photo, Media("V.MOV", MediaKind.Video, "one", At())], output);
    Check(plan.Items.All(x => x.PairStatus == PairStatus.NeedsReview), "identifier conflict propagates");
});
Run("same instant Live Photo and inherited time share name", () =>
{
    var pair = PlanBuilder.Build([
        Media("PHOTO.HEIC", MediaKind.Photo, "id", At(12, offset: TimeSpan.FromHours(8))),
        Media("VIDEO.MOV", MediaKind.Video, "id", At(4, offset: TimeSpan.Zero))], output);
    Check(pair.Items.All(x => x.PairStatus == PairStatus.Confirmed && x.Category == PlanCategory.Dated), "offset pair");
    Check(Path.GetFileNameWithoutExtension(pair.Items[0].TargetPath) == Path.GetFileNameWithoutExtension(pair.Items[1].TargetPath), "shared name");
    var inherited = PlanBuilder.Build([
        Media("PHOTO.HEIC", MediaKind.Photo, "inherited", At()), Media("VIDEO.MOV", MediaKind.Video, "inherited")], output);
    Check(inherited.Items.All(x => x.Category == PlanCategory.Dated) &&
        inherited.Items.Single(x => x.SourcePath.EndsWith(".MOV")).Evidence.Any(e => e.Field == "Inherited capture time"), "inherit evidence");
});
Run("Live Photo conflicting instant and missing offset require review", () =>
{
    foreach (var (photo, video) in new[] {
        (At(12, offset: TimeSpan.FromHours(8)), At(13, offset: TimeSpan.FromHours(8))),
        (At(12), At(12, offset: TimeSpan.FromHours(8))) })
    {
        var pair = PlanBuilder.Build([Media("A.HEIC", MediaKind.Photo, "conflict", photo), Media("B.MOV", MediaKind.Video, "conflict", video)], output);
        Check(pair.Items.All(x => x.Category == PlanCategory.PairNeedsReview), "incomparable or conflicting pair");
    }
});
Run("different local dates for same instant share target folder", () =>
{
    var photo = new CaptureCandidate("EXIF", "2026:11:21 01:00:00+09:00", new DateTime(2026, 11, 21, 1, 0, 0), TimeSpan.FromHours(9), 0);
    var video = new CaptureCandidate("Keys", "2026:11:20 16:00:00Z", new DateTime(2026, 11, 20, 16, 0, 0), TimeSpan.Zero, 0);
    var plan = PlanBuilder.Build([Media("P.HEIC", MediaKind.Photo, "midnight", photo), Media("V.MOV", MediaKind.Video, "midnight", video)], output);
    Check(plan.Items.All(x => x.PairStatus == PairStatus.Confirmed) &&
        plan.Items.Select(x => Path.GetDirectoryName(x.TargetPath)).Distinct().Count() == 1 &&
        plan.Items.Select(x => Path.GetFileNameWithoutExtension(x.TargetPath)).Distinct().Count() == 1, "one target base");
});
Run("ambiguous ID and contradictory same basename", () =>
{
    var ambiguous = PlanBuilder.Build([Media("A.HEIC", MediaKind.Photo, "dup", At()),
        Media("B.HEIC", MediaKind.Photo, "dup", At()), Media("C.MOV", MediaKind.Video, "dup", At())], output);
    Check(ambiguous.Items.All(x => x.Category == PlanCategory.PairNeedsReview), "duplicate ID");
    var contradictory = PlanBuilder.Build([Media("A.HEIC", MediaKind.Photo, "one", At()),
        Media("A.MOV", MediaKind.Video, "two", At())], output);
    Check(contradictory.Items.All(x => x.Category == PlanCategory.PairNeedsReview), "contradictory IDs");
});
Run("basename hint is scoped to source directory", () =>
{
    var elsewhere = Media("A.MOV", MediaKind.Video, null, At()) with { SourcePath = Path.Combine(Path.GetTempPath(), "other-input", "A.MOV") };
    var plan = PlanBuilder.Build([Media("A.HEIC", MediaKind.Photo, null, At()), elsewhere], output);
    Check(plan.Items.All(x => x.PairStatus == PairStatus.NotApplicable), "cross-directory basename");
    var local = PlanBuilder.Build([Media("A.HEIC", MediaKind.Photo, null, At()), Media("A.MOV", MediaKind.Video, null, At())], output);
    Check(local.Items.All(x => x.PairStatus == PairStatus.NeedsReview), "local hint");
    var oneSided = PlanBuilder.Build([Media("A.HEIC", MediaKind.Photo, "known", At()), Media("A.MOV", MediaKind.Video, null, At())], output);
    Check(oneSided.Items.All(x => x.PairStatus == PairStatus.NeedsReview), "one-sided identifier");
});
Run("single-side collision suffixes complete pair", () =>
{
    var folder = Path.Combine(output, "2026", "202611");
    Directory.CreateDirectory(folder);
    var collision = Path.Combine(folder, "20261120_120000_PHOTO.HEIC");
    File.WriteAllText(collision, "preserve");
    try
    {
        var pair = PlanBuilder.Build([Media("PHOTO.HEIC", MediaKind.Photo, "pair", At()),
            Media("VIDEO.MOV", MediaKind.Video, "pair", At())], output);
        Check(pair.Items.All(x => Path.GetFileNameWithoutExtension(x.TargetPath).EndsWith("__2")), "group suffix");
        Check(pair.Items.All(x => x.Warnings.Any(w => w.Contains("Target conflict"))) && File.ReadAllText(collision) == "preserve", "collision evidence");
    }
    finally { Directory.Delete(output, true); }
});
Run("target parent and output root occupied by files", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-blocked-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        foreach (var blocked in new[] { Path.Combine(root, "2026"), Path.Combine(root, "occupied") })
        {
            File.WriteAllText(blocked, "keep");
            var destination = blocked.EndsWith("occupied") ? blocked : root;
            var failed = false;
            try { PlanBuilder.Build([Media("A.jpg", MediaKind.Photo, null, At())], destination); }
            catch (IOException ex) { failed = ex.Message.Contains(blocked); }
            Check(failed && File.ReadAllText(blocked) == "keep", "blocked folder must fail without retry");
        }
    }
    finally { Directory.Delete(root, true); }
});
Run("third same-name photo does not revoke unique ID pair", () =>
{
    var plan = PlanBuilder.Build([Media("IMG_1.HEIC", MediaKind.Photo, "one", At()),
        Media("IMG_1.MOV", MediaKind.Video, "one", At()), Media("IMG_1.JPG", MediaKind.Photo, null, At())], output);
    Check(plan.Items.Count(x => x.PairStatus == PairStatus.Confirmed) == 2 &&
        plan.Items.Single(x => x.SourcePath.EndsWith(".JPG")).PairStatus == PairStatus.NeedsReview, "third file hint");
    var contradiction = PlanBuilder.Build([Media("IMG_1.HEIC", MediaKind.Photo, "one", At()),
        Media("IMG_1.MOV", MediaKind.Video, "one", At()), Media("IMG_1.JPG", MediaKind.Photo, "two", At())], output);
    Check(contradiction.Items.All(x => x.PairStatus == PairStatus.NeedsReview), "contradiction propagates");
    var missingVideo = PlanBuilder.Build([Media("IMG_2.HEIC", MediaKind.Photo, "known", At()),
        Media("IMG_2.MOV", MediaKind.Video, null, At())], output);
    Check(missingVideo.Items.All(x => x.PairStatus == PairStatus.NeedsReview), "one-sided identifier");
});
Run("multiple overlapping inputs skip output and preserve media", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-scan-" + Guid.NewGuid().ToString("N"));
    var child = Path.Combine(root, "child");
    var destination = Path.Combine(root, "preview");
    Directory.CreateDirectory(child);
    Directory.CreateDirectory(destination);
    var source = Path.Combine(child, "A.HEIF");
    var existing = Path.Combine(destination, "existing.jpg");
    File.WriteAllText(source, "source");
    File.WriteAllText(existing, "existing");
    var before = File.GetLastWriteTimeUtc(source);
    try
    {
        var plan = new MediaScanner(new StubReader()).PreviewAsync([root, child, root], destination).GetAwaiter().GetResult();
        Check(plan.Items.Count == 1 && File.ReadAllText(source) == "source" && File.GetLastWriteTimeUtc(source) == before, "read only and deduplicated");
        Check(File.ReadAllText(existing) == "existing", "existing output unchanged");
        Check(!Directory.Exists(Path.Combine(root, "new-preview")), "no new output");
        var newPreview = Path.Combine(root, "new-preview");
        new MediaScanner(new StubReader()).PreviewAsync([child], newPreview).GetAwaiter().GetResult();
        Check(!Directory.Exists(newPreview), "new output not created");
        var rejected = false;
        try { new MediaScanner(new StubReader()).PreviewAsync([root], root).GetAwaiter().GetResult(); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "same root rejected");
    }
    finally { Directory.Delete(root, true); }
});
Run("linked entry is skipped when symlink creation is supported", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-link-" + Guid.NewGuid().ToString("N"));
    var external = Path.Combine(Path.GetTempPath(), "PhotoTidy-linked-target-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    Directory.CreateDirectory(external);
    File.WriteAllText(Path.Combine(external, "outside.jpg"), "x");
    try
    {
        var link = Path.Combine(root, "link");
        try { Directory.CreateSymbolicLink(link, external); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        { throw new SkipTestException("Symlink creation unavailable", ex); }
        var plan = new MediaScanner(new StubReader()).PreviewAsync([root], root + "-output").GetAwaiter().GetResult();
        Check(plan.Items.Count == 0 && plan.ScanWarnings.Any(w => w.Contains("linked")), "link skipped");
    }
    finally { Directory.Delete(root, true); Directory.Delete(external, true); }
});
Run("ExifTool unavailable aborts whole preview", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-missing-tool-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    File.WriteAllText(Path.Combine(root, "A.jpg"), "x");
    try
    {
        var failed = false;
        try { new MediaScanner(new ExifToolReader("missing-exiftool-" + Guid.NewGuid().ToString("N"))).PreviewAsync([root], root + "-output").GetAwaiter().GetResult(); }
        catch (ExifToolUnavailableException) { failed = true; }
        Check(failed, "global tool failure");
    }
    finally { Directory.Delete(root, true); }
});
Run("empty input rejects occupied output root", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-empty-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var occupied = Path.Combine(root, "output");
    File.WriteAllText(occupied, "keep");
    try
    {
        var failed = false;
        try { new MediaScanner(new StubReader()).PreviewAsync([root], occupied).GetAwaiter().GetResult(); }
        catch (IOException) { failed = true; }
        Check(failed && File.ReadAllText(occupied) == "keep", "occupied root");
        var plan = new MediaScanner(new StubReader()).PreviewAsync([root], Path.Combine(root, "new-output")).GetAwaiter().GetResult();
        Check(plan.Items.Count == 0 && !Directory.Exists(Path.Combine(root, "new-output")), "empty preview");
    }
    finally { Directory.Delete(root, true); }
});
Run("optional progress reports and cancellation discard preview", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-progress-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    File.WriteAllText(Path.Combine(root, "A.jpg"), "a");
    try
    {
        var reports = new List<ScanProgress>();
        var progress = new InlineProgress(reports.Add);
        var scanner = new MediaScanner(new StubReader());
        var output = root + "-output";
        var plan = scanner.PreviewAsync([root], output, progress: progress).GetAwaiter().GetResult();
        Check(plan.Items.Count == 1 && reports.Any(x => x.MetadataReadCount == 1) && !Directory.Exists(output), "progress and read-only");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var cancelled = false;
        try { scanner.PreviewAsync([root], output, cancel.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "cancelled scan must not produce a plan");
    }
    finally { Directory.Delete(root, true); }
});
Run("cancel during metadata read and rescan yields a fresh complete plan", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-midcancel-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    for (var i = 0; i < 3; i++) File.WriteAllText(Path.Combine(root, $"{i}.jpg"), $"sample{i}");
    var output = root + "-output";
    var existing = Path.Combine(root, "existing-output");
    Directory.CreateDirectory(existing);
    File.WriteAllText(Path.Combine(existing, "keep.mp4"), "existing-media");
    var protectedPaths = Directory.GetFiles(root).Concat(Directory.GetFiles(existing)).ToArray();
    var before = protectedPaths.ToDictionary(p => p, p => (Hash: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))),
        Written: File.GetLastWriteTimeUtc(p)), StringComparer.OrdinalIgnoreCase);
    try
    {
        using var cancel = new CancellationTokenSource();
        var read = 0;
        var reader = new CallbackReader((path, token) =>
        {
            if (Interlocked.Increment(ref read) == 2) cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return new StubReader().ReadAsync(path, token);
        });
        var cancelled = false;
        try { new MediaScanner(reader).PreviewAsync([root], output, cancel.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && read == 2 && !Directory.Exists(output), "midscan cancellation discards partial result");
        var fresh = new MediaScanner(new StubReader()).PreviewAsync([root], output).GetAwaiter().GetResult();
        Check(fresh.Items.Count == 4 && !Directory.Exists(output), "rescan contains all files without creating output");
        foreach (var path in protectedPaths)
            Check(before[path] == (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), File.GetLastWriteTimeUtc(path)),
                "source and existing destination media hashes and timestamps remain unchanged");
    }
    finally { Directory.Delete(root, true); }
});
Run("invalid input, occupied output parent and per-file metadata failure", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-errors-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var media = Path.Combine(root, "A.jpg");
    File.WriteAllText(media, "unchanged");
    var blocked = Path.Combine(root, "blocked");
    File.WriteAllText(blocked, "occupied");
    try
    {
        var scanner = new MediaScanner(new StubReader());
        var missing = false;
        try { scanner.PreviewAsync([Path.Combine(root, "missing")], root + "-output").GetAwaiter().GetResult(); }
        catch (DirectoryNotFoundException) { missing = true; }
        Check(missing, "nonexistent input rejected");
        var occupied = false;
        try { scanner.PreviewAsync([root], Path.Combine(blocked, "child")).GetAwaiter().GetResult(); }
        catch (IOException) { occupied = true; }
        Check(occupied && File.ReadAllText(blocked) == "occupied", "output parent file rejected and preserved");
        var output = root + "-output";
        var failing = new CallbackReader((_, _) => throw new InvalidDataException("bad metadata"));
        var plan = new MediaScanner(failing).PreviewAsync([root], output).GetAwaiter().GetResult();
        Check(plan.Items.Count == 1 && plan.Items[0].Category == PlanCategory.DateNeedsReview &&
            plan.Items[0].Warnings.Any(w => w.Contains("Metadata read failed")) &&
            plan.ScanWarnings.Any(w => w.Contains("Metadata read failed")) && !Directory.Exists(output) &&
            File.ReadAllText(media) == "unchanged", "single file failure stays visible and read only");
    }
    finally { Directory.Delete(root, true); }
});
Run("copy workflow preserves source, refuses overwrite and verifies retry", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-copy-" + Guid.NewGuid().ToString("N"));
    var source = Path.Combine(root, "input");
    var output = Path.Combine(root, "output");
    Directory.CreateDirectory(source);
    var file = Path.Combine(source, "A.jpg");
    File.WriteAllText(file, "original content");
    var stamp = File.GetLastWriteTimeUtc(file);
    var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
    try
    {
        var scanner = new MediaScanner(new StubReader());
        var copy = new CopyOrganizer(new StubReader());
        var plan = scanner.PreviewAsync([source], output).GetAwaiter().GetResult();
        var check = copy.PreflightAsync(plan, [source], output).GetAwaiter().GetResult();
        Check(check.Items.Single().Disposition == CopyDisposition.Ready && !Directory.Exists(output), "preflight read-only destination");
        var results = copy.CopyAsync(plan, [source], output).GetAwaiter().GetResult();
        var target = plan.Items.Single().TargetPath;
        Check(results.Single().Outcome == CopyOutcome.Copied &&
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))) == digest, "copy hash");
        var retry = copy.CopyAsync(plan, [source], output).GetAwaiter().GetResult();
        Check(retry.Single().Outcome == CopyOutcome.AlreadyVerified, "verified retry");
        File.WriteAllText(target, "other content");
        var conflict = copy.CopyAsync(plan, [source], output).GetAwaiter().GetResult();
        Check(conflict.Single().Outcome == CopyOutcome.Conflict && File.ReadAllText(target) == "other content", "never overwrite");
        Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) == digest && File.GetLastWriteTimeUtc(file) == stamp,
            "source unchanged");
    }
    finally { Directory.Delete(root, true); }
});
Run("stale source content and cancellation prevent copies", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-stale-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var source = Path.Combine(root, "A.jpg");
    var output = root + "-out";
    File.WriteAllText(source, "before");
    try
    {
        var scanner = new MediaScanner(new StubReader());
        var copy = new CopyOrganizer(new StubReader());
        var plan = scanner.PreviewAsync([root], output).GetAwaiter().GetResult();
        var stamp = File.GetLastWriteTimeUtc(source);
        File.WriteAllText(source, "after!");
        File.SetLastWriteTimeUtc(source, stamp);
        var preflight = copy.PreflightAsync(plan, [root], output).GetAwaiter().GetResult();
        Check(preflight.Items.Single().Disposition == CopyDisposition.Conflict && !Directory.Exists(output), "hash detects same-timestamp edit");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = false;
        try { copy.CopyAsync(plan, [root], output, cts.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled && !Directory.Exists(output), "cancelled before copy");
    }
    finally { Directory.Delete(root, true); }
});
Run("manual step copies only the chosen file", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-manual-" + Guid.NewGuid().ToString("N"));
    var input = Path.Combine(root, "input");
    var output = Path.Combine(root, "output");
    Directory.CreateDirectory(input);
    File.WriteAllText(Path.Combine(input, "A.jpg"), "first");
    File.WriteAllText(Path.Combine(input, "B.jpg"), "second");
    try
    {
        var reader = new StubReader();
        var plan = new MediaScanner(reader).PreviewAsync([input], output).GetAwaiter().GetResult();
        var copy = new CopyOrganizer(reader);
        var first = plan.Items[0];
        var second = plan.Items[1];
        var step = copy.CopyAsync(plan, [input], output, selectedSources: [first.SourcePath]).GetAwaiter().GetResult();
        Check(step.Count == 1 && step[0].Outcome == CopyOutcome.Copied &&
            File.Exists(first.TargetPath) && !File.Exists(second.TargetPath), "one click only one file");
        var next = copy.CopyAsync(plan, [input], output, selectedSources: [second.SourcePath]).GetAwaiter().GetResult();
        Check(next.Count == 1 && next[0].Outcome == CopyOutcome.Copied && File.Exists(second.TargetPath), "next click resumes");
    }
    finally { Directory.Delete(root, true); }
});
Run("resolved target collision remains eligible for copying", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-collision-copy-" + Guid.NewGuid().ToString("N"));
    var input = Path.Combine(root, "input");
    var output = Path.Combine(root, "output");
    Directory.CreateDirectory(input);
    var source = Path.Combine(input, "A.jpg");
    File.WriteAllText(source, "original");
    try
    {
        var reader = new StubReader();
        var initial = new MediaScanner(reader).PreviewAsync([input], output).GetAwaiter().GetResult();
        var occupied = initial.Items.Single().TargetPath;
        Directory.CreateDirectory(Path.GetDirectoryName(occupied)!);
        File.WriteAllText(occupied, "foreign");
        var plan = new MediaScanner(reader).PreviewAsync([input], output).GetAwaiter().GetResult();
        Check(plan.Items.Single().Warnings.Any(w => w.StartsWith("Target conflict:")), "collision documented");
        var copy = new CopyOrganizer(reader);
        var check = copy.PreflightAsync(plan, [input], output).GetAwaiter().GetResult();
        Check(check.Items.Single().Disposition == CopyDisposition.Ready && check.Errors.Count == 0, "resolved name eligible");
        var result = copy.CopyAsync(plan, [input], output).GetAwaiter().GetResult();
        Check(result.Single().Outcome == CopyOutcome.Copied && File.ReadAllText(occupied) == "foreign", "existing file untouched");
    }
    finally { Directory.Delete(root, true); }
});
Run("Live Photo partial target is reported and safely resumed", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-pair-copy-" + Guid.NewGuid().ToString("N"));
    var source = Path.Combine(root, "input");
    var output = Path.Combine(root, "output");
    Directory.CreateDirectory(source);
    File.WriteAllText(Path.Combine(source, "P.HEIC"), "photo");
    File.WriteAllText(Path.Combine(source, "V.MOV"), "video");
    var reader = new CallbackReader((path, _) => Task.FromResult(new MediaMetadata(
        [new("ExifIFD:DateTimeOriginal", "2026:11:20 12:00:00", new DateTime(2026, 11, 20, 12, 0, 0), null, 0)],
        null, "pair-id", [], [])));
    try
    {
        var plan = new MediaScanner(reader).PreviewAsync([source], output).GetAwaiter().GetResult();
        Check(plan.Items.All(i => i.PairStatus == PairStatus.Confirmed && i.Category == PlanCategory.Dated), "pair planned");
        var first = plan.Items[0];
        Directory.CreateDirectory(Path.GetDirectoryName(first.TargetPath)!);
        File.Copy(first.SourcePath, first.TargetPath);
        var service = new CopyOrganizer(reader);
        var check = service.PreflightAsync(plan, [source], output).GetAwaiter().GetResult();
        Check(check.Items.Count(i => i.Disposition == CopyDisposition.AlreadyVerified) == 1 &&
            check.Items.Count(i => i.Disposition == CopyDisposition.Ready) == 1, "partial target verified");
        var results = service.CopyAsync(plan, [source], output).GetAwaiter().GetResult();
        Check(results.Count(i => i.Outcome == CopyOutcome.AlreadyVerified) == 1 &&
            results.Count(i => i.Outcome == CopyOutcome.Copied) == 1, "counterpart resumed");
        Check(plan.Items.All(i => File.ReadAllBytes(i.SourcePath).SequenceEqual(File.ReadAllBytes(i.TargetPath))), "both hashes equal");
    }
    finally { Directory.Delete(root, true); }
});
Run("destination drift and source collection invalidate preview", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-drift-" + Guid.NewGuid().ToString("N"));
    var input = Path.Combine(root, "input"); var output = Path.Combine(root, "output");
    Directory.CreateDirectory(input);
    var source = Path.Combine(input, "A.jpg"); File.WriteAllText(source, "original");
    try
    {
        var reader = new StubReader(); var scanner = new MediaScanner(reader); var copy = new CopyOrganizer(reader);
        var plan = scanner.PreviewAsync([input], output).GetAwaiter().GetResult();
        var target = plan.Items[0].TargetPath;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "foreign");
        Check(copy.PreflightAsync(plan, [input], output).GetAwaiter().GetResult().Items[0].Disposition == CopyDisposition.Conflict, "new occupant invalidates path");
        File.Delete(target);
        File.WriteAllText(Path.Combine(input, "B.jpg"), "new source");
        Check(copy.PreflightAsync(plan, [input], output).GetAwaiter().GetResult().Errors.Any(e => e.Contains("collection changed")), "source collection changed");
        File.Delete(Path.Combine(input, "B.jpg"));
        File.Copy(source, target);
        Check(copy.PreflightAsync(plan, [input], output).GetAwaiter().GetResult().Items[0].Disposition == CopyDisposition.AlreadyVerified, "matching completed target accepted");
        File.WriteAllText(target, "altered");
        Check(copy.PreflightAsync(plan, [input], output).GetAwaiter().GetResult().Items[0].Disposition == CopyDisposition.Conflict, "changed target rejected");
    }
    finally { Directory.Delete(root, true); }
});
Run("space accounts only missing pair side and blocks insufficient copy", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "PhotoTidy-space-" + Guid.NewGuid().ToString("N"));
    var input = Path.Combine(root, "input"); var output = Path.Combine(root, "output");
    Directory.CreateDirectory(input);
    File.WriteAllText(Path.Combine(input, "P.HEIC"), "photo");
    File.WriteAllText(Path.Combine(input, "V.MOV"), "video-more-bytes");
    var reader = new CallbackReader((_, _) => Task.FromResult(new MediaMetadata(
        [new("ExifIFD:DateTimeOriginal", "2026:11:20 12:00:00", new DateTime(2026, 11, 20, 12, 0, 0), null, 0)], null, "pair", [], [])));
    try
    {
        var plan = new MediaScanner(reader).PreviewAsync([input], output).GetAwaiter().GetResult();
        var first = plan.Items[0]; Directory.CreateDirectory(Path.GetDirectoryName(first.TargetPath)!);
        File.Copy(first.SourcePath, first.TargetPath);
        var missing = plan.Items[1]; var needed = new FileInfo(missing.SourcePath).Length;
        var enough = new CopyOrganizer(reader, new FixedSpace(needed));
        var check = enough.PreflightAsync(plan, [input], output).GetAwaiter().GetResult();
        Check(check.RequiredBytes == needed && check.Errors.Count == 0, "only missing side requires space");
        var shortSpace = new CopyOrganizer(reader, new FixedSpace(needed - 1));
        var blocked = shortSpace.CopyAsync(plan, [input], output).GetAwaiter().GetResult();
        Check(blocked.All(x => x.Outcome == CopyOutcome.Conflict) && !File.Exists(missing.TargetPath) && File.Exists(first.TargetPath), "no writes when insufficient");
        using var cancel = new CancellationTokenSource();
        var controlled = new CopyOrganizer(reader, new FixedSpace(needed, () => cancel.Cancel()));
        var cancelled = controlled.CopyAsync(plan, [input], output, cancel.Token).GetAwaiter().GetResult();
        Check(cancelled.Any(x => x.Outcome == CopyOutcome.Cancelled) && !File.Exists(missing.TargetPath) &&
            !Directory.EnumerateFiles(output, "*.partial", SearchOption.AllDirectories).Any(), "stream cancellation cleans own partial");
    }
    finally { Directory.Delete(root, true); }
});
Console.WriteLine($"{passed} passed, {skipped} skipped");

sealed class CallbackReader(Func<string, CancellationToken, Task<MediaMetadata>> read) : IMetadataReader
{
    public Task<MediaMetadata> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) => read(sourcePath, cancellationToken);
}

sealed class InlineProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
{
    public void Report(ScanProgress value) => report(value);
}

sealed class SkipTestException(string message, Exception inner) : Exception(message, inner);

sealed class FixedSpace(long available, Action? beforeChunk = null) : ICopyEnvironment
{
    public long AvailableBytes(string destination) => available;
    public Task BeforeCopyChunkAsync(string source, CancellationToken token)
    { beforeChunk?.Invoke(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
}

sealed class StubReader : IMetadataReader
{
    public Task<MediaMetadata> ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new MediaMetadata([new("ExifIFD:DateTimeOriginal", "2026:11:20 12:00:00",
            new DateTime(2026, 11, 20, 12, 0, 0), null, 0)], null, null, [], []));
}
