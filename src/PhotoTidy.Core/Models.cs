namespace PhotoTidy.Core;

public enum MediaKind { Photo, Video }
public enum PairStatus { NotApplicable, Confirmed, NeedsReview }
public enum PlanCategory { Dated, DateNeedsReview, PairNeedsReview }

public sealed record Evidence(string Field, string? Value, string Conclusion);
public sealed record CaptureCandidate(string Tag, string RawValue, DateTime LocalTime, TimeSpan? Offset, int Priority);
public sealed record GeoPoint(double Latitude, double Longitude);
public sealed record MediaMetadata(
    IReadOnlyList<CaptureCandidate> CaptureTimes,
    GeoPoint? Gps,
    string? ContentIdentifier,
    IReadOnlyList<Evidence> Evidence,
    IReadOnlyList<string> Warnings);
public sealed record ScannedMedia(string SourcePath, MediaKind Kind, MediaMetadata Metadata, string? SourceHash = null);
public sealed record PlanItem(
    string SourcePath,
    string TargetPath,
    PlanCategory Category,
    PairStatus PairStatus,
    string? PairId,
    DateTime? CaptureTime,
    GeoPoint? Gps,
    IReadOnlyList<Evidence> Evidence,
    IReadOnlyList<string> Warnings, string? SourceHash = null);
public sealed record OrganizePlan(IReadOnlyList<PlanItem> Items, IReadOnlyList<string> ScanWarnings);
public sealed record ScanProgress(string Stage, int DiscoveredCount, int MetadataReadCount, string? CurrentPath);

public interface IMetadataReader
{
    Task<MediaMetadata> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
}
