namespace PhotoTidy.Core;

public sealed class MediaScanner(IMetadataReader reader)
{
    private static readonly HashSet<string> Photos = new([".heic", ".heif", ".jpg", ".jpeg", ".png", ".dng"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Videos = new([".mov", ".mp4"], StringComparer.OrdinalIgnoreCase);

    public async Task<OrganizePlan> PreviewAsync(IEnumerable<string> inputDirectories, string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        var inputs = inputDirectories.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (inputs.Length == 0) throw new ArgumentException("至少需要一個輸入資料夾");
        foreach (var input in inputs)
            if (!Directory.Exists(input)) throw new DirectoryNotFoundException(input);
        var outputRoot = Path.GetFullPath(outputDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (inputs.Any(input => string.Equals(input.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), outputRoot, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("輸出資料夾不得與輸入資料夾相同");

        var warnings = new List<string>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs) Enumerate(input, outputRoot, paths, warnings, cancellationToken);
        var scanned = new List<ScannedMedia>();
        foreach (var path in paths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var kind = Photos.Contains(Path.GetExtension(path)) ? MediaKind.Photo : MediaKind.Video;
                scanned.Add(new(path, kind, await reader.ReadAsync(path, cancellationToken)));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                warnings.Add($"無法讀取中繼資料：{path}：{ex.Message}");
                scanned.Add(new(path, Photos.Contains(Path.GetExtension(path)) ? MediaKind.Photo : MediaKind.Video,
                    new([], null, null, [new("中繼資料", null, "擷取失敗，需人工確認")], ["中繼資料讀取失敗"])));
            }
        }
        return PlanBuilder.Build(scanned, outputDirectory, warnings);
    }

    private static void Enumerate(string root, string outputRoot, HashSet<string> paths, List<string> warnings, CancellationToken token)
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
                    try
                    {
                        if (string.Equals(entry, outputRoot, StringComparison.OrdinalIgnoreCase))
                        { warnings.Add($"略過預定輸出資料夾：{entry}"); continue; }
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) { warnings.Add($"略過連結：{entry}"); continue; }
                        if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                        else if (Photos.Contains(Path.GetExtension(entry)) || Videos.Contains(Path.GetExtension(entry)))
                            paths.Add(Path.GetFullPath(entry));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { warnings.Add($"略過項目：{entry}：{ex.Message}"); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { warnings.Add($"無法掃描資料夾：{folder}：{ex.Message}"); }
        }
    }
}
