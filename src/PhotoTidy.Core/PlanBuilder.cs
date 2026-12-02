namespace PhotoTidy.Core;

public static class PlanBuilder
{
    public static OrganizePlan Build(IEnumerable<ScannedMedia> media, string outputDirectory, IReadOnlyList<string>? scanWarnings = null,
        CancellationToken cancellationToken = default, IReadOnlySet<string>? verifiedTargets = null)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("Output directory is required.");
        var root = Path.GetFullPath(outputDirectory);
        var contexts = media.OrderBy(x => x.SourcePath, StringComparer.OrdinalIgnoreCase)
            .Select(x => new Context(x, CaptureTimeSelector.Select(x.Metadata))).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var confirmedById = new Dictionary<string, Context[]>(StringComparer.Ordinal);
        var sources = contexts.Select(x => Path.GetFullPath(x.Media.SourcePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var context in contexts.Where(x => x.Media.Metadata.Warnings.Contains("Conflicting ContentIdentifier tags")))
            Review(context, "Conflicting ContentIdentifier tags in one file");

        foreach (var group in contexts.Where(x => !string.IsNullOrWhiteSpace(x.Media.Metadata.ContentIdentifier))
                     .GroupBy(x => x.Media.Metadata.ContentIdentifier!, StringComparer.Ordinal))
        {
            var members = group.ToArray();
            if (members.Length != 2 || members.Count(x => x.Media.Kind == MediaKind.Photo) != 1)
            {
                foreach (var member in members) Review(member, $"ContentIdentifier {group.Key} does not identify exactly one photo and one video");
                continue;
            }
            var photo = members.Single(x => x.Media.Kind == MediaKind.Photo);
            var video = members.Single(x => x.Media.Kind == MediaKind.Video);
            if (members.Any(x => x.PairStatus == PairStatus.NeedsReview || x.Time.Warnings.Any(w => w != "Capture time needs review")))
            {
                foreach (var member in members) Review(member, "Pair has ambiguous time or identifier metadata");
                continue;
            }
            if (photo.Time.LocalTime is { } pt && video.Time.LocalTime is { } vt &&
                CaptureTimeSelector.Conflicts(pt, photo.Time.Offset, vt, video.Time.Offset))
            {
                foreach (var member in members) Review(member, "Live Photo capture times conflict or have incomparable offsets");
                continue;
            }
            foreach (var member in members)
            {
                member.PairStatus = PairStatus.Confirmed;
                member.PairId = group.Key;
                member.Evidence.Add(new("ContentIdentifier", group.Key, "Unique photo/video match"));
                var counterpart = member == photo ? video : photo;
                if (member.Time.LocalTime is null && member.Time.Warnings.SequenceEqual(["Capture time needs review"]) &&
                    counterpart.Time.LocalTime is { } inherited)
                {
                    member.InheritedTime = inherited;
                    member.Evidence.Add(new("Inherited capture time", counterpart.Media.SourcePath, "Taken from confirmed pair with reliable capture time"));
                    member.Warnings.Remove("Capture time needs review");
                }
            }
            confirmedById[group.Key] = members;
        }
        // Names are hints only within a single source directory. A mismatched ID or
        // a missing ID makes both sides of the apparent pair require review.
        foreach (var group in contexts.GroupBy(x => (Directory: Path.GetDirectoryName(x.Media.SourcePath) ?? "",
                     Name: Path.GetFileNameWithoutExtension(x.Media.SourcePath)), new DirectoryNameComparer()))
        {
            var members = group.ToArray();
            if (!members.Any(x => x.Media.Kind == MediaKind.Photo) || !members.Any(x => x.Media.Kind == MediaKind.Video)) continue;
            var confirmed = members.Where(x => x.PairStatus == PairStatus.Confirmed).ToArray();
            var contradictory = confirmed.Any(x => members.Any(y => y != x &&
                y.Media.Kind != x.Media.Kind && y.Media.Metadata.ContentIdentifier is { } id && id != x.PairId));
            if (contradictory)
            {
                foreach (var id in confirmed.Select(x => x.PairId).Where(x => x is not null).Distinct(StringComparer.Ordinal))
                    if (confirmedById.TryGetValue(id!, out var pair))
                        foreach (var member in pair.Where(x => x.PairStatus == PairStatus.Confirmed))
                            Review(member, $"Contradictory identifier for basename: {group.Key.Name}");
            }
            foreach (var member in members.Where(x => x.PairStatus != PairStatus.Confirmed))
                Review(member, $"Same basename in source directory: {group.Key.Name}; identifier missing, ambiguous or contradictory");
        }
        foreach (var group in contexts.Where(x => x.Media.Metadata.ContentIdentifier is not null)
                     .GroupBy(x => x.Media.Metadata.ContentIdentifier!, StringComparer.Ordinal))
            if (group.Any(x => x.PairStatus == PairStatus.NeedsReview) && group.Any(x => x.PairStatus == PairStatus.Confirmed))
                foreach (var member in group) Review(member, "Confirmed counterpart requires pair review");

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<PlanItem>();
        foreach (var context in contexts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (context.Target is not null) continue;
            var pair = context.PairStatus == PairStatus.Confirmed
                ? confirmedById[context.PairId!]
                : new[] { context };
            var namingSource = pair.Length == 2 ? pair.Single(x => x.Media.Kind == MediaKind.Photo) : context;
            var stem = Path.GetFileNameWithoutExtension(namingSource.Media.SourcePath);
            var namingTime = namingSource.Time.LocalTime ?? namingSource.InheritedTime;
            foreach (var member in pair)
                member.Evidence.Add(new("Target name", namingSource.Media.SourcePath,
                    pair.Length == 2 ? "Photo basename and photo local time shared by confirmed pair" : "Original basename"));
            var candidates = pair.Select(member =>
            {
                var time = member.Time.LocalTime ?? member.InheritedTime;
                var category = member.PairStatus == PairStatus.NeedsReview ? PlanCategory.PairNeedsReview :
                    time is null ? PlanCategory.DateNeedsReview : PlanCategory.Dated;
                var targetTime = pair.Length == 2 ? namingTime : time;
                var folder = category switch
                {
                    PlanCategory.PairNeedsReview => Path.Combine(root, "待確認", "配對待確認"),
                    PlanCategory.DateNeedsReview => Path.Combine(root, "待確認", "日期待確認"),
                    _ => Path.Combine(root, targetTime!.Value.ToString("yyyy"), targetTime.Value.ToString("yyyyMM"))
                };
                var basename = category == PlanCategory.Dated ? $"{targetTime:yyyyMMdd_HHmmss}_{stem}" : stem;
                return (member, time, category, folder, basename, extension: Path.GetExtension(member.Media.SourcePath));
            }).ToArray();
            foreach (var folder in candidates.Select(c => c.folder).Distinct(StringComparer.OrdinalIgnoreCase))
                for (var ancestor = folder; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
                    if (File.Exists(ancestor) || sources.Contains(ancestor))
                        throw new IOException($"Target directory path is occupied by a file: {ancestor}");
            var n = 1;
            while (true)
            {
                var suffix = n == 1 ? "" : $"__{n}";
                var targets = candidates.Select(c => Path.Combine(c.folder, c.basename + suffix + c.extension)).ToArray();
                var collisions = targets.Where(t => sources.Contains(t) || reserved.Contains(t) ||
                    (File.Exists(t) && verifiedTargets?.Contains(t) != true) || Directory.Exists(t)).ToArray();
                if (collisions.Length == 0 && targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() == targets.Length)
                {
                    for (var i = 0; i < candidates.Length; i++)
                    {
                        var c = candidates[i];
                        c.member.Target = targets[i];
                        reserved.Add(targets[i]);
                        c.member.Evidence.Add(new("Target suffix", suffix, n == 1 ? "No conflict" : "Shared group suffix after target conflict"));
                        items.Add(new(c.member.Media.SourcePath, targets[i], c.category, c.member.PairStatus, c.member.PairId,
                            c.time, c.member.Media.Metadata.Gps, c.member.Evidence, c.member.Warnings.Distinct().ToArray(), c.member.Media.SourceHash));
                    }
                    break;
                }
                foreach (var member in pair)
                    foreach (var collision in collisions) member.Warnings.Add($"Target conflict: {collision}");
                n++;
            }
        }
        return new(items.OrderBy(x => x.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray(), scanWarnings ?? []);
    }

    private static void Review(Context context, string reason)
    {
        context.PairStatus = PairStatus.NeedsReview;
        context.PairId = null;
        context.InheritedTime = null;
        context.Warnings.Add(reason);
        context.Evidence.Add(new("Pair", context.Media.Metadata.ContentIdentifier, reason));
    }
    private sealed class DirectoryNameComparer : IEqualityComparer<(string Directory, string Name)>
    {
        public bool Equals((string Directory, string Name) x, (string Directory, string Name) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Directory, y.Directory) && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);
        public int GetHashCode((string Directory, string Name) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Directory), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
    private sealed class Context(ScannedMedia media, TimeDecision time)
    {
        public ScannedMedia Media { get; } = media;
        public TimeDecision Time { get; } = time;
        public DateTime? InheritedTime { get; set; }
        public PairStatus PairStatus { get; set; }
        public string? PairId { get; set; }
        public string? Target { get; set; }
        public List<Evidence> Evidence { get; } = media.Metadata.Evidence.Concat(time.Evidence).ToList();
        public List<string> Warnings { get; } = media.Metadata.Warnings.Concat(time.Warnings).ToList();
    }
}
