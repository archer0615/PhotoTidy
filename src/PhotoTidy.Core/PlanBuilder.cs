namespace PhotoTidy.Core;

public static class PlanBuilder
{
    public static OrganizePlan Build(IEnumerable<ScannedMedia> media, string outputDirectory, IReadOnlyList<string>? scanWarnings = null)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException("輸出資料夾不可空白", nameof(outputDirectory));
        var root = Path.GetFullPath(outputDirectory);
        var files = media.OrderBy(x => x.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray();
        var contexts = files.Select(x => new Context(x, CaptureTimeSelector.Select(x.Metadata))).ToArray();
        foreach (var context in contexts.Where(x => x.Media.Metadata.Warnings.Any(w => w.Contains("配對識別資訊彼此衝突"))))
        {
            context.PairStatus = PairStatus.NeedsReview;
            context.Evidence.Add(new("ContentIdentifier", context.Media.Metadata.ContentIdentifier, "同一檔案有不一致識別資訊，需人工確認"));
        }
        foreach (var group in contexts.Where(x => !string.IsNullOrWhiteSpace(x.Media.Metadata.ContentIdentifier))
                     .GroupBy(x => x.Media.Metadata.ContentIdentifier!, StringComparer.Ordinal))
        {
            var members = group.ToArray();
            if (members.Length == 2 && members.All(x => x.PairStatus != PairStatus.NeedsReview &&
                    !x.Time.Warnings.Any(w => w.Contains("拍攝時間衝突"))) && members.Count(x => x.Media.Kind == MediaKind.Photo) == 1)
            {
                var photo = members.Single(x => x.Media.Kind == MediaKind.Photo);
                var video = members.Single(x => x.Media.Kind == MediaKind.Video);
                if (photo.Time.LocalTime is { } photoTime && video.Time.LocalTime is { } videoTime &&
                    Math.Abs((photoTime - videoTime).TotalMinutes) > 2)
                {
                    foreach (var member in members) member.Warnings.Add("Live Photo 兩端拍攝時間衝突");
                    foreach (var member in members)
                    {
                        member.PairStatus = PairStatus.NeedsReview;
                        member.Evidence.Add(new("ContentIdentifier", group.Key, "識別資訊一致，但照片與影片拍攝時間衝突"));
                    }
                }
                else
                {
                    foreach (var member in members)
                    {
                        member.PairStatus = PairStatus.Confirmed;
                        member.PairId = group.Key;
                        member.Evidence.Add(new("ContentIdentifier", group.Key, "照片與影片識別資訊一致，確認配對"));
                        if (member.Time.LocalTime is null && (photo.Time.LocalTime ?? video.Time.LocalTime) is { } inherited && member.Time.Warnings.Count == 1 && member.Time.Warnings[0] == "拍攝時間待確認")
                        {
                            member.InheritedTime = inherited;
                            member.Evidence.Add(new("已確認配對媒體拍攝時間", inherited.ToString("yyyy-MM-dd HH:mm:ss"), "由有可靠時間的配對媒體繼承"));
                            member.Warnings.Remove("拍攝時間待確認");
                        }
                    }
                }
            }
            else
            {
                foreach (var member in members)
                {
                    member.PairStatus = PairStatus.NeedsReview;
                    member.Warnings.Add("Live Photo 識別資訊或拍攝時間無法確認唯一配對");
                    member.Evidence.Add(new("ContentIdentifier", group.Key, "無法確認唯一照片與影片配對"));
                }
            }
        }
        // A matching basename is a hint, never proof of a Live Photo relationship.
        foreach (var group in contexts.GroupBy(x => Path.GetFileNameWithoutExtension(x.Media.SourcePath), StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToArray();
            if (members.Any(x => x.Media.Kind == MediaKind.Photo) && members.Any(x => x.Media.Kind == MediaKind.Video))
            {
                foreach (var member in members.Where(x => x.PairStatus != PairStatus.Confirmed))
                {
                    member.PairStatus = PairStatus.NeedsReview;
                    member.Warnings.Add("照片與影片同檔名但缺少唯一且一致的配對識別資訊");
                    member.Evidence.Add(new("檔名", group.Key, "只能提示可能配對，需人工確認"));
                }
            }
        }

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<PlanItem>();
        foreach (var context in contexts)
        {
            var mediaFile = context.Media;
            var time = context.Time.LocalTime ?? context.InheritedTime;
            var category = context.PairStatus == PairStatus.NeedsReview ? PlanCategory.PairNeedsReview :
                time is null ? PlanCategory.DateNeedsReview : PlanCategory.Dated;
            var folder = category switch
            {
                PlanCategory.PairNeedsReview => Path.Combine(root, "待確認", "配對待確認"),
                PlanCategory.DateNeedsReview => Path.Combine(root, "待確認", "日期待確認"),
                _ => Path.Combine(root, time!.Value.ToString("yyyy"), time.Value.ToString("yyyyMM"))
            };
            var original = Path.GetFileName(mediaFile.SourcePath);
            var name = category == PlanCategory.Dated ? $"{time:yyyyMMdd_HHmmss}_{original}" : original;
            var target = Path.Combine(folder, name);
            var n = 2;
            while (reserved.Contains(target) || File.Exists(target) || Directory.Exists(target))
            {
                context.Warnings.Add($"目標同名衝突：{target}");
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}__{n++}{Path.GetExtension(name)}");
            }
            reserved.Add(target);
            items.Add(new(mediaFile.SourcePath, target, category, context.PairStatus, context.PairId,
                time, mediaFile.Metadata.Gps, context.Evidence, context.Warnings.Distinct().ToArray()));
        }
        return new(items, scanWarnings ?? []);
    }

    private sealed class Context
    {
        public ScannedMedia Media { get; }
        public TimeDecision Time { get; }
        public DateTime? InheritedTime { get; set; }
        public PairStatus PairStatus { get; set; }
        public string? PairId { get; set; }
        public List<Evidence> Evidence { get; }
        public List<string> Warnings { get; }
        public Context(ScannedMedia media, TimeDecision time)
        {
            Media = media;
            Time = time;
            PairStatus = PairStatus.NotApplicable;
            Evidence = media.Metadata.Evidence.Concat(time.Evidence).ToList();
            Warnings = media.Metadata.Warnings.Concat(time.Warnings).ToList();
        }
    }
}
