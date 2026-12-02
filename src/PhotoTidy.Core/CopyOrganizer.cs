using System.Security.Cryptography;

namespace PhotoTidy.Core;

public enum CopyDisposition { Ready, AlreadyVerified, Skipped, Conflict }
public enum CopyOutcome { Copied, AlreadyVerified, Skipped, Conflict, Failed, Cancelled }
public sealed record CopyCheck(PlanItem Item, CopyDisposition Disposition, string Reason, long Bytes,
    string? SourceHash, DateTime? SourceWriteUtc);
public sealed record CopyPreflight(IReadOnlyList<CopyCheck> Items, long RequiredBytes, IReadOnlyList<string> Errors);
public sealed record CopyResult(PlanItem Item, CopyOutcome Outcome, string Reason, long Bytes);
public sealed record CopyProgress(string Stage, int Completed, int Total, long CompletedBytes, string? Path);

/// <summary>Opt-in copy workflow; preview and CLI never invoke this service.</summary>
public interface ICopyEnvironment
{
    long AvailableBytes(string destination);
    Task BeforeCopyChunkAsync(string source, CancellationToken token) => Task.CompletedTask;
}

public sealed class LocalCopyEnvironment : ICopyEnvironment
{
    public long AvailableBytes(string destination) => new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace;
}

public sealed class CopyOrganizer(IMetadataReader reader, ICopyEnvironment? environment = null)
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private readonly ICopyEnvironment _environment = environment ?? new LocalCopyEnvironment();

    public async Task<CopyPreflight> PreflightAsync(OrganizePlan plan, IEnumerable<string> inputs, string output,
        CancellationToken token = default, IProgress<CopyProgress>? progress = null)
    {
        var roots = inputs.Select(Path.GetFullPath).Distinct(Paths).ToArray();
        var destination = Path.GetFullPath(output);
        if (roots.Length == 0) throw new ArgumentException("Source folder is required.");
        if (roots.Any(r => Same(r, destination) || Under(destination, r)))
            throw new ArgumentException("Output cannot contain a source folder.");
        foreach (var path in roots.Append(destination)) CheckPath(path);
        // A completed target may be ignored by the planner only after its bytes match
        // the original preview fingerprint. Any other new occupant changes the plan.
        var verifiedTargets = new HashSet<string>(Paths);
        foreach (var item in plan.Items)
        {
            token.ThrowIfCancellationRequested();
            if (item.SourceHash is not null && File.Exists(item.SourcePath) && File.Exists(item.TargetPath) &&
                new FileInfo(item.TargetPath).Length == new FileInfo(item.SourcePath).Length &&
                await HashAsync(item.TargetPath, token) == item.SourceHash)
                verifiedTargets.Add(item.TargetPath);
        }
        var fresh = await new MediaScanner(reader).PreviewAsync(roots, destination, token, verifiedTargets: verifiedTargets);
        var errors = fresh.ScanWarnings.Concat(plan.ScanWarnings)
            .Where(w => w.Contains("Scan incomplete", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        var oldPaths = plan.Items.Select(x => x.SourcePath).ToHashSet(Paths);
        var freshPaths = fresh.Items.Select(x => x.SourcePath).ToHashSet(Paths);
        if (!oldPaths.SetEquals(freshPaths)) errors.Add("Source file collection changed; scan again.");
        var freshByPath = fresh.Items.ToDictionary(x => x.SourcePath, Paths);
        var checks = new List<CopyCheck>();
        var used = new HashSet<string>(Paths);
        // Probe the closest existing directory without creating the requested output root.
        try
        {
            var existing = destination;
            while (!Directory.Exists(existing)) existing = Path.GetDirectoryName(existing)
                ?? throw new IOException("No existing destination ancestor.");
            var probe = Path.Combine(existing, ".phototidy-probe-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { errors.Add("Destination is not writable: " + ex.Message); }
        foreach (var item in plan.Items)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new("Preflight", checks.Count, plan.Items.Count, 0, item.SourcePath));
            var reason = "";
            var disposition = CopyDisposition.Ready;
            long length = 0;
            string? hash = null;
            DateTime? written = null;
            try
            {
                if (!freshByPath.TryGetValue(item.SourcePath, out var current) ||
                    current.Category != item.Category || current.PairStatus != item.PairStatus || current.PairId != item.PairId ||
                    current.CaptureTime != item.CaptureTime || current.SourceHash != item.SourceHash ||
                    !Paths.Equals(current.TargetPath, item.TargetPath) ||
                    !current.Warnings.SequenceEqual(item.Warnings))
                    throw new IOException("Source metadata or preview changed; scan again.");
                if (item.SourceHash is null) throw new IOException("Preview has no content fingerprint; scan again.");
                var blockingWarnings = item.Warnings.Where(w => !w.StartsWith("Target conflict:", StringComparison.Ordinal)).ToArray();
                if (item.Category != PlanCategory.Dated || blockingWarnings.Length != 0 || errors.Count != 0)
                { disposition = CopyDisposition.Skipped; reason = blockingWarnings.FirstOrDefault() ??
                    (errors.Count != 0 ? string.Join("; ", errors) : "Date or pair requires review"); }
                CheckPath(item.SourcePath);
                CheckPath(item.TargetPath);
                if (!roots.Any(r => Under(item.SourcePath, r)) || !Under(item.TargetPath, destination) ||
                    roots.Any(r => Under(item.TargetPath, r)) || oldPaths.Contains(item.TargetPath))
                    throw new IOException("Source/output relationship is unsafe.");
                if (!used.Add(item.TargetPath)) throw new IOException("Duplicate target (case insensitive).");
                if (item.SourcePath.Length >= 260 || item.TargetPath.Length >= 260)
                    throw new IOException("Path length exceeds conservative Windows limit.");
                var info = new FileInfo(item.SourcePath);
                length = info.Length;
                written = info.LastWriteTimeUtc;
                hash = await HashAsync(item.SourcePath, token);
                if (new FileInfo(item.SourcePath).Length != length || File.GetLastWriteTimeUtc(item.SourcePath) != written ||
                    await HashAsync(item.SourcePath, token) != hash)
                    throw new IOException("Source changed during preflight.");
                if (Directory.Exists(item.TargetPath)) throw new IOException("Target occupied by a directory.");
                if (File.Exists(item.TargetPath))
                {
                    CheckPath(item.TargetPath);
                    if (new FileInfo(item.TargetPath).Length == length && await HashAsync(item.TargetPath, token) == hash)
                    { disposition = CopyDisposition.AlreadyVerified; reason = "Existing target content verified."; }
                    else throw new IOException("Existing target has different content.");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                disposition = CopyDisposition.Conflict; reason = ex.Message;
                if (reason.Contains("scan again", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"{item.SourcePath}: {reason}");
            }
            checks.Add(new(item, disposition, reason, length, hash, written));
        }
        // A confirmed pair is one decision: one unsafe side blocks both sides.
        foreach (var group in checks.Where(c => c.Item.PairStatus == PairStatus.Confirmed)
                     .GroupBy(c => c.Item.PairId!, StringComparer.Ordinal))
        {
            if (group.Count() == 2 && group.All(c => c.Disposition is CopyDisposition.Ready or CopyDisposition.AlreadyVerified)) continue;
            foreach (var check in group)
            {
                var index = checks.IndexOf(check);
                if (check.Disposition == CopyDisposition.Ready)
                    checks[index] = check with { Disposition = CopyDisposition.Skipped, Reason = "Live Photo counterpart is not eligible." };
            }
        }
        var required = checks.Where(c => c.Disposition == CopyDisposition.Ready).Sum(c => c.Bytes);
        try
        {
            var available = _environment.AvailableBytes(destination);
            if (available < required)
                errors.Add($"Insufficient free space: need {required:N0} bytes, available {available:N0} bytes; affected: " +
                    string.Join(", ", checks.Where(c => c.Disposition == CopyDisposition.Ready).Select(c => c.Item.SourcePath)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { errors.Add("Cannot determine free space: " + ex.Message); }
        return new(checks, required, errors);
    }

    public async Task<IReadOnlyList<CopyResult>> CopyAsync(OrganizePlan plan, IEnumerable<string> inputs, string output,
        CancellationToken token = default, IProgress<CopyProgress>? progress = null,
        IReadOnlyCollection<string>? selectedSources = null)
    {
        var preflight = await PreflightAsync(plan, inputs, output, token, progress);
        var selected = selectedSources is null ? preflight.Items :
            preflight.Items.Where(c => selectedSources.Contains(c.Item.SourcePath, Paths)).ToArray();
        if (selectedSources is not null && (selected.Count != selectedSources.Count ||
            selected.Any(c => c.Item.PairStatus == PairStatus.Confirmed &&
                preflight.Items.Count(p => p.Item.PairStatus == PairStatus.Confirmed && p.Item.PairId == c.Item.PairId) !=
                selected.Count(p => p.Item.PairStatus == PairStatus.Confirmed && p.Item.PairId == c.Item.PairId))))
            throw new ArgumentException("Selection must contain complete Live Photo pairs and known source files.");
        if (preflight.Errors.Count != 0)
            return selected.Select(c => new CopyResult(c.Item, CopyOutcome.Conflict,
                string.Join("; ", preflight.Errors), 0)).ToArray();
        var results = new List<CopyResult>();
        long completedBytes = 0;
        foreach (var check in selected)
        {
            if (token.IsCancellationRequested)
            { results.Add(new(check.Item, CopyOutcome.Cancelled, "Cancelled before copy.", 0)); continue; }
            if (check.Disposition != CopyDisposition.Ready)
            {
                results.Add(new(check.Item, check.Disposition switch
                {
                    CopyDisposition.AlreadyVerified => CopyOutcome.AlreadyVerified,
                    CopyDisposition.Conflict => CopyOutcome.Conflict,
                    _ => CopyOutcome.Skipped
                }, check.Reason, 0));
                continue;
            }
            string? temporary = null;
            try
            {
                // Recheck just before writing; preflight snapshots alone do not authorize a write.
                CheckPath(check.Item.SourcePath);
                CheckPath(check.Item.TargetPath);
                if (File.Exists(check.Item.TargetPath) || Directory.Exists(check.Item.TargetPath))
                    throw new IOException("Target appeared after preflight.");
                if (File.GetLastWriteTimeUtc(check.Item.SourcePath) != check.SourceWriteUtc ||
                    new FileInfo(check.Item.SourcePath).Length != check.Bytes ||
                    await HashAsync(check.Item.SourcePath, token) != check.SourceHash)
                    throw new IOException("Source changed after preflight.");
                var parent = Path.GetDirectoryName(check.Item.TargetPath)!;
                CheckPath(parent);
                Directory.CreateDirectory(parent);
                CheckPath(parent);
                // Exclusive creation on the target volume; only our own temporary name is cleaned.
                temporary = Path.Combine(parent, ".phototidy-" + Guid.NewGuid().ToString("N") + ".partial");
                await using (var source = new FileStream(check.Item.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
                {
                    var buffer = new byte[1024 * 1024];
                    int count;
                    while ((count = await source.ReadAsync(buffer, token)) != 0)
                    {
                        await _environment.BeforeCopyChunkAsync(check.Item.SourcePath, token);
                        await target.WriteAsync(buffer.AsMemory(0, count), token);
                    }
                    await target.FlushAsync(token);
                }
                progress?.Report(new("Verifying", results.Count, selected.Count, completedBytes, check.Item.SourcePath));
                if (new FileInfo(temporary).Length != check.Bytes || await HashAsync(temporary, token) != check.SourceHash ||
                    File.GetLastWriteTimeUtc(check.Item.SourcePath) != check.SourceWriteUtc ||
                    await HashAsync(check.Item.SourcePath, token) != check.SourceHash)
                    throw new IOException("Copy verification failed or source changed.");
                CheckPath(check.Item.TargetPath);
                CheckPath(parent);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, check.Item.TargetPath, overwrite: false);
                temporary = null;
                var sourceStable = File.GetLastWriteTimeUtc(check.Item.SourcePath) == check.SourceWriteUtc &&
                    await HashAsync(check.Item.SourcePath, token) == check.SourceHash;
                results.Add(new(check.Item, sourceStable ? CopyOutcome.Copied : CopyOutcome.Failed,
                    sourceStable ? "SHA-256 verified." : "Source changed after completion; verified target retained for review.", check.Bytes));
                completedBytes += check.Bytes;
            }
            catch (OperationCanceledException)
            { results.Add(new(check.Item, CopyOutcome.Cancelled, "Cancelled; incomplete temporary file removed.", 0)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { results.Add(new(check.Item, CopyOutcome.Failed, ex.Message, 0)); }
            finally
            {
                if (temporary is not null)
                {
                    try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                progress?.Report(new("Copying", results.Count, selected.Count, completedBytes, check.Item.SourcePath));
            }
        }
        // Report pair completion explicitly, even if the first side was committed.
        foreach (var group in results.Where(r => r.Item.PairStatus == PairStatus.Confirmed).GroupBy(r => r.Item.PairId))
            if (group.Any(r => r.Outcome is not (CopyOutcome.Copied or CopyOutcome.AlreadyVerified)))
                foreach (var result in group.Where(r => r.Outcome is CopyOutcome.Copied or CopyOutcome.AlreadyVerified))
                    results[results.IndexOf(result)] = result with { Reason = result.Reason + " Live Photo pair incomplete; retry safely." };
        return results;
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }
    private static bool Same(string a, string b) => Paths.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b));
    private static bool Under(string path, string root) => Same(path, root) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static void CheckPath(string path)
    {
        for (var p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
        {
            if (File.Exists(p) && !Same(p, path)) throw new IOException("Target parent is a file: " + p);
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse point is not allowed: " + p);
        }
    }
}
