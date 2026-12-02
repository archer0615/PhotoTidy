using System.Collections.ObjectModel;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoTidy.Core;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PhotoTidy.Gui;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<string> _sources = [];
    private readonly ObservableCollection<ResultRow> _rows = [];
    private OrganizePlan? _plan;
    private CancellationTokenSource? _cancel;
    private string? _resultSignature;
    private int _generation;

    public MainWindow()
    {
        InitializeComponent();
        SourceList.ItemsSource = _sources;
        ResultsList.ItemsSource = _rows;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 760));
        ExifBox.Text = DetectExifTool() ?? "";
        ToolHint.Text = ExifBox.Text.Length == 0
            ? "找不到 ExifTool。請選擇 exiftool.exe；掃描照片需要它讀取拍攝資訊。"
            : "已找到 ExifTool；可改選其他 exiftool.exe。";
    }

    private static string? DetectExifTool()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "exiftool.exe");
        if (File.Exists(local)) return local;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(directory))
            {
                try
                {
                    var path = Path.Combine(directory, "exiftool.exe");
                    if (File.Exists(path)) return path;
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
        return null;
    }

    private FolderPicker FolderPicker()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return picker;
    }

    private async void AddSource_Click(object sender, RoutedEventArgs e)
    {
        var folder = await FolderPicker().PickSingleFolderAsync();
        if (folder is not null && !_sources.Contains(folder.Path, StringComparer.OrdinalIgnoreCase)) _sources.Add(folder.Path);
        MarkStale();
    }

    private void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (SourceList.SelectedItem is string path) _sources.Remove(path);
        MarkStale();
    }

    private async void ChooseOutput_Click(object sender, RoutedEventArgs e)
    {
        var folder = await FolderPicker().PickSingleFolderAsync();
        if (folder is not null) OutputBox.Text = folder.Path;
        MarkStale();
    }

    private async void ChooseExif_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is not null) ExifBox.Text = file.Path;
        MarkStale();
    }

    private void MarkStale()
    {
        if (_plan is not null) StartError.Text = "設定已變更；先前預覽已過期，請重新掃描。";
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        StartError.Text = "";
        string[] inputs;
        string output;
        string tool;
        try
        {
            if (_sources.Count == 0) throw new ArgumentException("請先加入至少一個照片來源資料夾。");
            if (string.IsNullOrWhiteSpace(OutputBox.Text)) throw new ArgumentException("請選擇預定整理位置。");
            inputs = _sources.ToArray();
            output = Path.GetFullPath(OutputBox.Text);
            tool = ExifBox.Text.Trim();
            if (tool.Length == 0 || !File.Exists(tool)) throw new FileNotFoundException("找不到 ExifTool，請選擇有效的 exiftool.exe。");
            foreach (var input in inputs)
                if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(input)), Path.TrimEndingDirectorySeparator(output), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("來源資料夾與預定整理位置不能相同。");
            // The Core checks linked ancestors, occupied parents, and scan-time paths again.
        }
        catch (Exception ex) { StartError.Text = ex.Message; return; }

        _plan = null;
        _rows.Clear();
        _resultSignature = null;
        var generation = ++_generation;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        StartPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Collapsed;
        ScanPanel.Visibility = Visibility.Visible;
        ProgressLabel.Text = "準備掃描…";
        var progress = new Progress<ScanProgress>(p =>
        {
            if (generation == _generation)
                ProgressLabel.Text = $"{p.Stage}｜已找到 {p.DiscoveredCount:N0} 個，已讀取 {p.MetadataReadCount:N0} 個\n{Path.GetFileName(p.CurrentPath)}";
        });
        try
        {
            var plan = await Task.Run(() => new MediaScanner(new ExifToolReader(tool))
                .PreviewAsync(inputs, output, token, progress), token);
            if (token.IsCancellationRequested) return;
            _plan = plan;
            _resultSignature = Signature();
            ShowResults(plan);
        }
        catch (OperationCanceledException) { StartError.Text = "掃描已取消；部分結果已捨棄。"; }
        catch (ExifToolUnavailableException ex) { StartError.Text = "ExifTool 無法啟動，請確認選取的程式及權限。\n" + ex.Message; }
        catch (Exception ex) { StartError.Text = "無法產生預覽：" + ex.Message; }
        finally
        {
            _cancel?.Dispose();
            _cancel = null;
            if (_plan is null) { ScanPanel.Visibility = Visibility.Collapsed; StartPanel.Visibility = Visibility.Visible; }
        }
    }

    private string Signature() => string.Join("\n", _sources) + "\n" + OutputBox.Text + "\n" + ExifBox.Text;

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cancel?.Cancel();
    private void Back_Click(object sender, RoutedEventArgs e)
    {
        ResultPanel.Visibility = Visibility.Collapsed;
        StartPanel.Visibility = Visibility.Visible;
        StartError.Text = "先前預覽僅代表上次掃描時的檔案狀態；重新掃描可取得新結果。";
    }

    private void ShowResults(OrganizePlan plan)
    {
        var items = plan.Items;
        var incomplete = plan.ScanWarnings.Where(w => w.Contains("Scan incomplete", StringComparison.OrdinalIgnoreCase)).ToArray();
        SummaryLabel.Text = $"總檔數 {items.Count:N0}｜正常分類 {items.Count(x => x.Category == PlanCategory.Dated):N0}｜日期待確認 {items.Count(x => x.Category == PlanCategory.DateNeedsReview):N0}｜配對待確認 {items.Count(x => x.Category == PlanCategory.PairNeedsReview):N0}｜路徑衝突 {items.Count(x => x.Warnings.Any(w => w.Contains("Target conflict"))):N0}｜讀取失敗 {items.Count(x => x.Warnings.Any(w => w.Contains("Metadata read failed"))):N0}｜掃描{(incomplete.Length == 0 ? "完整" : "不完整")}";
        IncompleteLabel.Text = plan.ScanWarnings.Count == 0 ? "" : "掃描警告與受影響路徑：\n" + string.Join("\n", plan.ScanWarnings);
        SearchBox.Text = "";
        FilterBox.SelectedIndex = 0;
        SortBox.SelectedIndex = 0;
        ApplyFilter();
        ScanPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
    }

    private void Filter_Changed(object sender, object e) => ApplyFilter();
    private void ApplyFilter()
    {
        if (_plan is null || _resultSignature != Signature()) return;
        IEnumerable<PlanItem> query = _plan.Items;
        var search = SearchBox?.Text?.Trim();
        if (!string.IsNullOrEmpty(search)) query = query.Where(x => x.SourcePath.Contains(search, StringComparison.OrdinalIgnoreCase) || x.TargetPath.Contains(search, StringComparison.OrdinalIgnoreCase));
        query = FilterBox?.SelectedIndex switch
        {
            1 => query.Where(x => x.Category != PlanCategory.Dated || x.Warnings.Any(w => w.Contains("Metadata read failed"))),
            2 => query.Where(x => x.Warnings.Count > 0),
            _ => query
        };
        query = SortBox?.SelectedIndex switch
        {
            1 => query.OrderBy(x => x.TargetPath, StringComparer.OrdinalIgnoreCase),
            2 => query.OrderBy(x => x.CaptureTime),
            _ => query.OrderBy(x => x.SourcePath, StringComparer.OrdinalIgnoreCase)
        };
        _rows.Clear();
        foreach (var item in query) _rows.Add(new ResultRow(item));
        if (CountLabel is not null) CountLabel.Text = $"顯示 {_rows.Count:N0} / {_plan.Items.Count:N0} 個項目";
    }

    private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DetailLabel is null) return;
        if (ResultsList.SelectedItem is not ResultRow row) { DetailLabel.Text = "選擇檔案以查看判斷依據。"; return; }
        var item = row.Item;
        var sb = new StringBuilder();
        sb.AppendLine(row.Label).AppendLine("來源：" + item.SourcePath).AppendLine("預定目標：" + item.TargetPath)
          .AppendLine("拍攝時間：" + (item.CaptureTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "待確認"))
          .AppendLine("GPS：" + (item.Gps is null ? "無" : $"{item.Gps.Latitude}, {item.Gps.Longitude}"))
          .AppendLine("Live Photo：" + item.PairStatus + " / " + (item.PairId ?? "無"))
          .AppendLine("\n判斷依據與原始標籤：");
        foreach (var evidence in item.Evidence) sb.AppendLine($"{evidence.Field} = {evidence.Value ?? "(無)"}：{evidence.Conclusion}");
        sb.AppendLine("\n警告：");
        foreach (var warning in item.Warnings) sb.AppendLine(warning);
        DetailLabel.Text = sb.ToString();
    }
}

public sealed class ResultRow(PlanItem item)
{
    public PlanItem Item { get; } = item;
    public string SourcePath => item.SourcePath;
    public string TargetPath => item.TargetPath;
    public string Label => $"{Path.GetFileName(item.SourcePath)} → {Path.GetFileName(item.TargetPath)}｜" +
        (item.Warnings.Any(w => w.Contains("Metadata read failed")) ? "中繼資料讀取失敗" :
         item.Category == PlanCategory.PairNeedsReview ? "配對待確認" :
         item.Category == PlanCategory.DateNeedsReview ? "日期待確認" : "正常分類") +
        (item.Warnings.Any(w => w.Contains("Target conflict")) ? "｜目標路徑衝突" : "") +
        (item.Warnings.Count > 0 ? "｜有警告" : "");
}
