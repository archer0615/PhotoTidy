namespace PhotoTidy.Core;

public sealed record TimeDecision(DateTime? LocalTime, IReadOnlyList<Evidence> Evidence, IReadOnlyList<string> Warnings);

public static class CaptureTimeSelector
{
    public static TimeDecision Select(MediaMetadata metadata)
    {
        var candidates = metadata.CaptureTimes.OrderBy(c => c.Priority).ThenBy(c => c.Tag, StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            return new(null, [new("拍攝時間", null, "沒有可靠的內嵌拍攝時間；不使用檔案系統時間或檔名推測")], ["拍攝時間待確認"]);

        var chosen = candidates[0];
        var evidence = candidates.Select(c => new Evidence(c.Tag, c.RawValue,
            c == chosen ? "選為拍攝時間" : "其他拍攝時間候選")).ToList();
        var warnings = new List<string>();
        // Some containers store UTC and local wall time in different tags. Compare instants only
        // when both candidates include an offset; otherwise a large difference needs review.
        foreach (var other in candidates.Skip(1))
        {
            if (chosen.Offset is { } firstOffset && other.Offset is { } secondOffset)
            {
                if (Math.Abs(((chosen.LocalTime - firstOffset) - (other.LocalTime - secondOffset)).TotalMinutes) > 2)
                    warnings.Add($"拍攝時間衝突：{chosen.Tag} 與 {other.Tag}");
            }
            else if (Math.Abs((chosen.LocalTime - other.LocalTime).TotalMinutes) > 2)
                warnings.Add($"拍攝時間衝突：{chosen.Tag} 與 {other.Tag}");
        }
        return new(warnings.Count == 0 ? chosen.LocalTime : null, evidence, warnings);
    }
}
