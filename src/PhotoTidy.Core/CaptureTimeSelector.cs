namespace PhotoTidy.Core;

public sealed record TimeDecision(DateTime? LocalTime, TimeSpan? Offset, IReadOnlyList<Evidence> Evidence, IReadOnlyList<string> Warnings);

public static class CaptureTimeSelector
{
    public static bool Conflicts(DateTime first, TimeSpan? firstOffset, DateTime second, TimeSpan? secondOffset)
    {
        if (firstOffset.HasValue != secondOffset.HasValue) return true;
        var delta = firstOffset.HasValue
            ? (first - firstOffset.Value) - (second - secondOffset!.Value)
            : first - second;
        return Math.Abs(delta.TotalMinutes) > 2;
    }

    public static TimeDecision Select(MediaMetadata metadata)
    {
        var candidates = metadata.CaptureTimes.OrderBy(c => c.Priority).ThenBy(c => c.Tag, StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            return new(null, null, [new("CaptureTime", null, "No reliable capture time; file timestamps and names are not used")], ["Capture time needs review"]);
        var chosen = candidates[0];
        var evidence = candidates.Select(c => new Evidence(c.Tag, c.RawValue,
            c == chosen ? "Selected capture time" : "Other capture time candidate")).ToList();
        var warnings = new List<string>();
        foreach (var other in candidates.Skip(1))
            if (Conflicts(chosen.LocalTime, chosen.Offset, other.LocalTime, other.Offset))
                warnings.Add($"Capture time conflict or incomparable offset: {chosen.Tag} and {other.Tag}");
        if (metadata.Warnings.Any(w => w.StartsWith("Invalid time or offset:", StringComparison.Ordinal)))
            warnings.Add("Capture time has invalid explicit metadata");
        return new(warnings.Count == 0 ? chosen.LocalTime : null, warnings.Count == 0 ? chosen.Offset : null, evidence, warnings);
    }
}
