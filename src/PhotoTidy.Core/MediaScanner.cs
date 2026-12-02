using System.Security.Cryptography;

namespace PhotoTidy.Core;

public sealed class MediaScanner(IMetadataReader reader)
{
    private static readonly HashSet<string> Photos = new([".heic", ".heif", ".jpg", ".jpeg", ".png", ".dng"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Videos = new([".mov", ".mp4"], StringComparer.OrdinalIgnoreCase);
    private static readonly StringComparison PathComparison = StringComparison.OrdinalIgnoreCase;

    public async Task<OrganizePlan> PreviewAsync(IEnumerable<string> inputDirectories, string outputDirectory,
        CancellationToken cancellationToken = default, IProgress<ScanProgress>? progress = null,
        IReadOnlySet<string>? verifiedTargets = null)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("Output directory is required.");
        var inputs = inputDirectories.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (inputs.Length == 0) throw new ArgumentException("At least one input directory is required.");
        foreach (var input in inputs)
        {
            if (!Directory.Exists(input)) throw new DirectoryNotFoundException(input);
            CheckAncestorsForLinks(input);
        }
        var outputRoot = Path.GetFullPath(outputDirectory);
        CheckAncestorsForLinks(outputRoot);
        for (var parent = outputRoot; parent is not null; parent = Path.GetDirectoryName(parent))
            if (File.Exists(parent)) throw new IOException($"Output directory path is occupied by a file: {parent}");
        if (inputs.Any(input => Same(input, outputRoot)))
            throw new ArgumentException("Output directory must differ from input directory.");
        var warnings = new List<string>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs) Enumerate(input, outputRoot, paths, warnings, cancellationToken, progress);
        var scanned = new List<ScannedMedia>();
        foreach (var path in paths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scanned.Count % 25 == 0) progress?.Report(new ScanProgress("讀取中繼資料", paths.Count, scanned.Count, path));
            try
            {
                var kind = Photos.Contains(Path.GetExtension(path)) ? MediaKind.Photo : MediaKind.Video;
                var metadata = await reader.ReadAsync(path, cancellationToken);
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
                scanned.Add(new(path, kind, metadata, hash));
            }
            catch (OperationCanceledException) { throw; }
            catch (ExifToolUnavailableException) { throw; }
            catch (Exception ex)
            {
                warnings.Add($"Metadata read failed: {path}: {ex.Message}");
                scanned.Add(new(path, Photos.Contains(Path.GetExtension(path)) ? MediaKind.Photo : MediaKind.Video,
                    new([], null, null, [new("Metadata", null, "Read failed; manual review required")], ["Metadata read failed"])));
            }
        }
        progress?.Report(new ScanProgress("讀取中繼資料", paths.Count, scanned.Count, null));
        progress?.Report(new ScanProgress("產生整理計畫", paths.Count, scanned.Count, null));
        cancellationToken.ThrowIfCancellationRequested();
        return PlanBuilder.Build(scanned, outputRoot, warnings, cancellationToken, verifiedTargets);
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), PathComparison);
    private static bool IsUnder(string root, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, PathComparison);

    private static void CheckAncestorsForLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException($"Linked input/output path is not supported: {current}");
        }
    }

    private static void Enumerate(string root, string outputRoot, HashSet<string> paths, List<string> warnings, CancellationToken token, IProgress<ScanProgress>? progress)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (Same(entry, outputRoot) || IsUnder(outputRoot, entry)) continue;
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            warnings.Add($"Skipped linked entry: {entry}");
                            continue;
                        }
                        if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                        else if (Photos.Contains(Path.GetExtension(entry)) || Videos.Contains(Path.GetExtension(entry)))
                        {
                            paths.Add(Path.GetFullPath(entry));
                            if (paths.Count % 100 == 0) progress?.Report(new ScanProgress("掃描資料夾", paths.Count, 0, entry));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { warnings.Add($"Scan incomplete: {entry}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { warnings.Add($"Scan incomplete: {folder}: {ex.Message}"); }
        }
        progress?.Report(new ScanProgress("掃描資料夾", paths.Count, 0, null));
    }
}
