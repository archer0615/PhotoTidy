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
        case "--input" when i + 1 < args.Length: inputs.Add(args[++i]); break;
        case "--output" when i + 1 < args.Length: output = args[++i]; break;
        case "--exiftool" when i + 1 < args.Length: exiftool = args[++i]; break;
        case "--json": json = true; break;
        default:
            Console.Error.WriteLine("用法：PhotoTidy.Cli --input <資料夾> [--input <資料夾> ...] --output <預定輸出資料夾> [--exiftool <本機執行檔>] [--json]");
            return 2;
    }
}
if (inputs.Count == 0 || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("請指定至少一個 --input 和一個 --output；此命令僅預覽，不建立輸出資料夾。");
    return 2;
}
try
{
    var plan = await new MediaScanner(new ExifToolReader(exiftool ?? "exiftool")).PreviewAsync(inputs, output);
    if (json)
        Console.WriteLine(JsonSerializer.Serialize(plan, new JsonSerializerOptions { WriteIndented = true }));
    else
    {
        Console.WriteLine($"只讀整理計畫：{plan.Items.Count} 個媒體檔案");
        foreach (var item in plan.Items)
        {
            Console.WriteLine($"\n來源：{item.SourcePath}\n目標：{item.TargetPath}\n分類：{item.Category}；配對：{item.PairStatus}");
            foreach (var e in item.Evidence) Console.WriteLine($"依據：{e.Field} = {e.Value ?? "(無)"} → {e.Conclusion}");
            foreach (var warning in item.Warnings) Console.WriteLine($"警告：{warning}");
        }
        foreach (var warning in plan.ScanWarnings) Console.WriteLine($"掃描警告：{warning}");
    }
    return plan.ScanWarnings.Count == 0 && plan.Items.All(x => x.Warnings.Count == 0) ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"無法建立預覽：{ex.Message}");
    return 2;
}
