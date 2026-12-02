using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoTidy.Core;

public sealed class ExifToolUnavailableException(string message, Exception inner) : Exception(message, inner);

/// <summary>Reads one local file with ExifTool; never passes write arguments.</summary>
public sealed class ExifToolReader(string executable = "exiftool") : IMetadataReader
{
    public async Task<MediaMetadata> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in new[] { "-json", "-G1", "-a", "-s", "-n", "-api", "LargeFileSupport=1", "--", sourcePath })
            process.StartInfo.ArgumentList.Add(argument);
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        { throw new ExifToolUnavailableException($"ExifTool cannot start: {ex.Message}", ex); }
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = await stdout;
            var error = await stderr;
            if (process.ExitCode != 0) throw new InvalidDataException($"ExifTool read failed: {error.Trim()}");
            var metadata = ParseJson(output);
            return string.IsNullOrWhiteSpace(error) ? metadata : metadata with
            { Warnings = metadata.Warnings.Concat(["ExifTool: " + error.Trim()]).ToArray() };
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw;
        }
    }

    public static MediaMetadata ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var files = document.RootElement;
        if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != 1 || files[0].ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a one-file ExifTool JSON array.");
        var fields = files[0];
        var evidence = new List<Evidence>();
        var warnings = new List<string>();
        var candidates = new List<CaptureCandidate>();
        foreach (var duplicate in fields.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            evidence.Add(new(duplicate.Key, string.Join(" | ", duplicate.Select(p => p.Value.ToString())), "Repeated JSON field; manual review required"));
            warnings.Add($"Invalid time or offset: repeated field {duplicate.Key}");
        }
        void AddTime(string tag, int priority, string? offsetTag = null)
        {
            var offsetPresent = offsetTag is not null && fields.TryGetProperty(offsetTag, out _);
            var offset = offsetPresent ? fields.GetProperty(offsetTag!).ToString().Trim() : null;
            if (!TryString(fields, tag, out var raw))
            {
                if (offsetPresent)
                {
                    evidence.Add(new(offsetTag!, offset, "Offset without capture time; manual review required"));
                    warnings.Add($"Invalid time or offset: {offsetTag}");
                }
                return;
            }
            if ((!offsetPresent || !string.IsNullOrWhiteSpace(offset)) && TryTime(raw, offset, out var time, out var zone))
                candidates.Add(new(tag, raw + (offset is null ? "" : $" | offset={offset}"), time, zone, priority));
            else
            {
                evidence.Add(new(tag, raw + (offset is null ? "" : $" | offset={offset}"), "Invalid time or offset"));
                warnings.Add($"Invalid time or offset: {tag}");
            }
        }
        AddTime("ExifIFD:DateTimeOriginal", 0, "ExifIFD:OffsetTimeOriginal");
        AddTime("IFD0:DateTimeOriginal", 1, "IFD0:OffsetTimeOriginal");
        AddTime("Keys:CreationDate", 2);
        AddTime("UserData:DateTimeOriginal", 3);
        AddTime("XMP-exif:DateTimeOriginal", 4);
        AddTime("XMP-photoshop:DateCreated", 5);
        if (TryString(fields, "QuickTime:CreateDate", out var quickTime))
            evidence.Add(new("QuickTime:CreateDate", quickTime, "Timezone not established; not used"));

        string? id = null;
        foreach (var tag in new[] { "Keys:ContentIdentifier", "ItemList:ContentIdentifier", "QuickTime:ContentIdentifier", "MakerNotes:ContentIdentifier", "Apple:ContentIdentifier", "XMP:ContentIdentifier" })
        {
            if (!TryString(fields, tag, out var value)) continue;
            evidence.Add(new(tag, value, "Live Photo identifier candidate"));
            if (id is not null && !StringComparer.Ordinal.Equals(id, value))
                warnings.Add("Conflicting ContentIdentifier tags");
            id ??= value;
        }

        GeoPoint? gps = null;
        foreach (var prefix in new[] { "GPS", "Composite", "Keys", "ItemList", "UserData", "QuickTime" })
        {
            if (TryNumber(fields, prefix + ":GPSLatitude", out var lat) &&
                TryNumber(fields, prefix + ":GPSLongitude", out var lon) &&
                lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
            {
                if (prefix == "GPS")
                {
                    if (TryString(fields, "GPS:GPSLatitudeRef", out var latRef) && latRef.Equals("S", StringComparison.OrdinalIgnoreCase)) lat = -Math.Abs(lat);
                    if (TryString(fields, "GPS:GPSLongitudeRef", out var lonRef) && lonRef.Equals("W", StringComparison.OrdinalIgnoreCase)) lon = -Math.Abs(lon);
                }
                gps = new(lat, lon);
                evidence.Add(new(prefix + ":GPSLatitude/GPSLongitude", $"{lat}, {lon}", "Usable GPS"));
                break;
            }
        }
        foreach (var coordinateTag in new[] { "Keys:GPSCoordinates", "ItemList:GPSCoordinates", "UserData:GPSCoordinates" })
        {
            if (gps is not null || !TryString(fields, coordinateTag, out var coordinates)) continue;
            var numbers = Regex.Matches(coordinates, @"[-+]?\d+(?:\.\d+)?", RegexOptions.CultureInvariant);
            if (numbers.Count >= 2 && double.TryParse(numbers[0].Value, CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(numbers[1].Value, CultureInfo.InvariantCulture, out var lon) &&
                lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
            {
                gps = new(lat, lon);
                evidence.Add(new(coordinateTag, coordinates, "Usable GPS"));
            }
            else evidence.Add(new(coordinateTag, coordinates, "GPS cannot be parsed or is out of range"));
        }
        if (gps is null)
        {
            foreach (var prefix in new[] { "GPS", "Composite", "Keys", "ItemList", "UserData", "QuickTime" })
                foreach (var tag in new[] { "GPSLatitude", "GPSLongitude" })
                    if (TryString(fields, prefix + ":" + tag, out var raw))
                        evidence.Add(new(prefix + ":" + tag, raw, "GPS cannot be parsed or paired, or is out of range"));
            evidence.Add(new("GPS", null, "No usable GPS; date classification is unaffected"));
        }
        return new(candidates, gps, id, evidence, warnings);
    }

    private static bool TryString(JsonElement obj, string key, out string value)
    {
        value = "";
        if (!obj.TryGetProperty(key, out var element) || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;
        value = element.ToString().Trim();
        return value.Length > 0;
    }
    private static bool TryNumber(JsonElement obj, string key, out double value)
    {
        value = 0;
        return TryString(obj, key, out var raw) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
    private static bool TryTime(string raw, string? rawOffset, out DateTime time, out TimeSpan? offset)
    {
        time = default;
        offset = null;
        var value = Regex.Replace(raw.Trim(), @"^(\d{4}):(\d{2}):(\d{2})", "$1-$2-$3");
        if (value.StartsWith("0000") || value.StartsWith("0001")) return false;
        var match = Regex.Match(value, @"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            if (!TryOffset(match.Value, out var inline)) return false;
            offset = inline;
            value = value[..match.Index];
            if (!string.IsNullOrWhiteSpace(rawOffset) && (!TryOffset(rawOffset, out var companion) || companion != inline)) return false;
        }
        else if (!string.IsNullOrWhiteSpace(rawOffset))
        {
            if (!TryOffset(rawOffset, out var companion)) return false;
            offset = companion;
        }
        // A malformed explicit suffix is never silently parsed as a timezone-free value.
        else if (Regex.IsMatch(value, @"[+-]\d{2}(?::?\d{2})?$")) return false;
        return DateTime.TryParseExact(value.Trim(), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out time) && time.Year is >= 1900 and <= 9999;
    }
    private static bool TryOffset(string value, out TimeSpan offset)
    {
        offset = default;
        if (value.Equals("Z", StringComparison.OrdinalIgnoreCase)) return true;
        var match = Regex.Match(value, @"^([+-])(\d{2}):?(\d{2})$");
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out var hour) ||
            !int.TryParse(match.Groups[3].Value, out var minute) || hour > 14 || minute > 59 ||
            (hour == 14 && minute != 0)) return false;
        offset = new TimeSpan(hour, minute, 0) * (match.Groups[1].Value == "-" ? -1 : 1);
        return true;
    }
}
