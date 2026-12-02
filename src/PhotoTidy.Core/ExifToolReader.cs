using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoTidy.Core;

/// <summary>Runs a local ExifTool process with read-only arguments. Never asks it to write tags.</summary>
public sealed class ExifToolReader(string executable = "exiftool") : IMetadataReader
{
    public async Task<MediaMetadata> ReadAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-json", "-G1", "-a", "-s", "-n", "-api", "LargeFileSupport=1", "--", sourcePath })
            process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = await stdout;
            var error = await stderr;
            if (process.ExitCode != 0) throw new InvalidDataException($"ExifTool 讀取失敗：{error.Trim()}");
            var metadata = ParseJson(output);
            return string.IsNullOrWhiteSpace(error) ? metadata : metadata with
            {
                Warnings = metadata.Warnings.Concat(["ExifTool: " + error.Trim()]).ToArray()
            };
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
        if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != 1)
            throw new InvalidDataException("ExifTool 必須回傳單一檔案的 JSON 陣列。");
        var fields = files[0];
        var evidence = new List<Evidence>();
        var warnings = new List<string>();
        var candidates = new List<CaptureCandidate>();
        void AddTime(string tag, int priority, string? offsetTag = null)
        {
            if (!TryString(fields, tag, out var raw)) return;
            var offset = offsetTag is not null && TryString(fields, offsetTag, out var offsetRaw) ? offsetRaw : null;
            if (TryTime(raw, offset, out var time, out var zone))
                candidates.Add(new(tag, raw, time, zone, priority));
            else
            {
                evidence.Add(new(tag, raw, "無法解析拍攝時間"));
                warnings.Add($"無法解析 {tag}");
            }
        }

        AddTime("ExifIFD:DateTimeOriginal", 0, "ExifIFD:OffsetTimeOriginal");
        AddTime("IFD0:DateTimeOriginal", 1, "IFD0:OffsetTimeOriginal");
        AddTime("Keys:CreationDate", 2);
        AddTime("UserData:DateTimeOriginal", 3);
        AddTime("XMP-exif:DateTimeOriginal", 4);
        // QuickTime:CreateDate lacks the location's wall-clock offset. Do not assume the
        // computer's timezone is where the media was taken.
        if (TryString(fields, "QuickTime:CreateDate", out var quickTime))
            evidence.Add(new("QuickTime:CreateDate", quickTime, "缺少拍攝地時區，不用來自動分類"));

        string? id = null;
        foreach (var tag in new[] { "Keys:ContentIdentifier", "QuickTime:ContentIdentifier", "MakerNotes:ContentIdentifier", "Apple:ContentIdentifier", "XMP:ContentIdentifier" })
        {
            if (!TryString(fields, tag, out var value) || string.IsNullOrWhiteSpace(value)) continue;
            evidence.Add(new(tag, value, "Live Photo 配對識別資訊"));
            if (id is not null && !StringComparer.Ordinal.Equals(id, value)) warnings.Add("配對識別資訊彼此衝突");
            id ??= value;
        }

        GeoPoint? gps = null;
        foreach (var prefix in new[] { "GPS", "Composite", "Keys", "UserData", "QuickTime" })
        {
            if (TryNumber(fields, prefix + ":GPSLatitude", out var lat) &&
                TryNumber(fields, prefix + ":GPSLongitude", out var lon) &&
                lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
            {
                gps = new(lat, lon);
                evidence.Add(new(prefix + ":GPSLatitude/GPSLongitude", $"{lat}, {lon}", "可用 GPS"));
                break;
            }
        }
        if (gps is null && TryString(fields, "Keys:GPSCoordinates", out var coordinates))
        {
            var numbers = Regex.Matches(coordinates, @"[-+]?\d+(?:\.\d+)?", RegexOptions.CultureInvariant);
            if (numbers.Count >= 2 && double.TryParse(numbers[0].Value, CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(numbers[1].Value, CultureInfo.InvariantCulture, out var lon) &&
                lat is >= -90 and <= 90 && lon is >= -180 and <= 180)
            {
                gps = new(lat, lon);
                evidence.Add(new("Keys:GPSCoordinates", coordinates, "可用 GPS"));
            }
        }
        if (gps is null) evidence.Add(new("GPS", null, "無 GPS；不影響日期分類"));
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
            var suffix = match.Value;
            if (suffix.Equals("Z", StringComparison.OrdinalIgnoreCase)) offset = TimeSpan.Zero;
            else
            {
                var digits = suffix.Replace(":", "");
                var hours = int.Parse(digits.Substring(1, 2), CultureInfo.InvariantCulture);
                var minutes = int.Parse(digits.Substring(3, 2), CultureInfo.InvariantCulture);
                if (hours > 14 || minutes > 59) return false;
                offset = new TimeSpan(hours, minutes, 0) * (suffix[0] == '-' ? -1 : 1);
            }
            value = value[..match.Index];
        }
        else if (!string.IsNullOrWhiteSpace(rawOffset))
        {
            var matchOffset = Regex.Match(rawOffset, @"^([+-])(\d{2}):?(\d{2})$");
            if (matchOffset.Success && int.TryParse(matchOffset.Groups[2].Value, out var hours) &&
                int.TryParse(matchOffset.Groups[3].Value, out var minutes) && hours <= 14 && minutes < 60)
                offset = new TimeSpan(hours, minutes, 0) * (matchOffset.Groups[1].Value == "-" ? -1 : 1);
        }
        return DateTime.TryParseExact(value.Trim(), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out time) && time.Year is >= 1900 and <= 9999;
    }
}
