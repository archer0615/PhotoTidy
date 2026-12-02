using System.Text;
using System.Text.Json;
using PhotoTidy.Core;

Console.OutputEncoding = Encoding.UTF8;
var inputs = new List<string>();
string? output = null, exiftool = null;
var json = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--input" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): inputs.Add(args[++i]); break;
        case "--output" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): output = args[++i]; break;
        case "--exiftool" when i + 1 < args.Length && !args[i + 1].StartsWith("--"): exiftool = args[++i]; break;
        case "--json": json = true; break;
        default:
            Console.Error.WriteLine("Usage: PhotoTidy.Cli --input <directory> [--input <directory> ...] --output <preview-root> [--exiftool <executable>] [--json]");
            return 2;
    }
}
if (inputs.Count == 0 || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Specify one or more --input directories and an --output preview root.");
    return 2;
}
try
{
    var plan = await new MediaScanner(new ExifToolReader(exiftool ?? "exiftool")).PreviewAsync(inputs, output);
    if (json)
        Console.WriteLine(JsonSerializer.Serialize(plan, new JsonSerializerOptions { WriteIndented = true }));
    else
    {
        Console.WriteLine($"Read-only preview: {plan.Items.Count} media files");
        foreach (var item in plan.Items)
        {
            Console.WriteLine($"\nSource: {item.SourcePath}\nTarget: {item.TargetPath}\nCategory: {item.Category}; Pair: {item.PairStatus}; Pair ID: {item.PairId ?? "(none)"}");
            Console.WriteLine($"Capture time: {item.CaptureTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "(review)"}");
            Console.WriteLine($"GPS: {(item.Gps is null ? "(none)" : $"{item.Gps.Latitude}, {item.Gps.Longitude}")}");
            foreach (var e in item.Evidence) Console.WriteLine($"Evidence: {e.Field} = {e.Value ?? "(none)"} => {e.Conclusion}");
            foreach (var warning in item.Warnings) Console.WriteLine($"Warning: {warning}");
        }
        foreach (var warning in plan.ScanWarnings) Console.WriteLine($"Scan warning: {warning}");
    }
    return plan.ScanWarnings.Count == 0 && plan.Items.All(x =>
        x.Category == PlanCategory.Dated && x.Warnings.Count == 0) ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Preview failed: {ex.Message}");
    return 2;
}
