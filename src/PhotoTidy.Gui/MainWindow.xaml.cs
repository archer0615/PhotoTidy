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
    private CopyPreflight? _copyCheck;
    private IReadOnlyList<CopyResult>? _copyResults;
    private List<PlanItem[]> _copySteps = [];
    private int _copyStep;
    private CancellationTokenSource? _cancel;
    private string? _resultSignature;
    private int _generation;
    private PlanItem[] _filtered = [];
    private int _page;
    private const int PageSize = 200;
    private CancellationTokenSource? _filterDelay;

    public MainWindow()
    {
        InitializeComponent();
        SourceList.ItemsSource = _sources;
        ResultsList.ItemsSource = _rows;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 760));
        ExifBox.Text = DetectExifTool() ?? "";
        ToolHint.Text = ExifBox.Text.Length == 0
            ? "找不到 ExifTool。請選擇 exiftool.exe；掃描照片需要讀取中繼資料。"
            : "已找到 ExifTool；也可以選擇其他 exiftool.exe。";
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
        _copyCheck = null;
        if (CopyButton is not null) CopyButton.IsEnabled = false;
        if (_plan is not null) StartError.Text = "設定已變更；請重新掃描以取得新結果。";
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
                    throw new ArgumentException("來源資料夾與預定整理位置不可相同。");
        }
        catch (Exception ex) { StartError.Text = ex.Message; return; }

        _filterDelay?.Cancel();
        _plan = null;
        _copyCheck = null;
        _copyResults = null;
        _copySteps = [];
        _copyStep = 0;
        _rows.Clear();
        _filtered = [];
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
                ProgressLabel.Text = $"{p.Stage}：發現 {p.DiscoveredCount:N0} 個，已讀取 {p.MetadataReadCount:N0} 個\n{Path.GetFileName(p.CurrentPath)}";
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
        catch (OperationCanceledException) { StartError.Text = "掃描已取消，部分結果已捨棄。"; }
        catch (ExifToolUnavailableException ex) { StartError.Text = "ExifTool 無法啟動，請確認路徑與檔案完整。\n" + ex.Message; }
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
        StartError.Text = "目前預覽代表上次掃描時的檔案狀態；重新掃描可取得新結果。";
    }

    private void ShowResults(OrganizePlan plan)
    {
        CopyButton.IsEnabled = false;
        _copySteps = [];
        _copyStep = 0;
        _copyResults = null;
        CopyStatus.Text = "請先執行複製預檢。";
        var items = plan.Items;
        var incomplete = plan.ScanWarnings.Where(w => w.Contains("Scan incomplete", StringComparison.OrdinalIgnoreCase)).ToArray();
        SummaryLabel.Text = $"總檔案 {items.Count:N0}；正常 {items.Count(x => x.Category == PlanCategory.Dated):N0}；日期待確認 {items.Count(x => x.Category == PlanCategory.DateNeedsReview):N0}；配對待確認 {items.Count(x => x.Category == PlanCategory.PairNeedsReview):N0}；目標衝突 {items.Count(x => x.Warnings.Any(w => w.Contains("Target conflict"))):N0}；讀取失敗 {items.Count(x => x.Warnings.Any(w => w.Contains("Metadata read failed"))):N0}；掃描{(incomplete.Length == 0 ? "完成" : "不完整")}";
        IncompleteLabel.Text = plan.ScanWarnings.Count == 0 ? "" : "掃描警告（可能影響結果）：\n" + string.Join("\n", plan.ScanWarnings);
        SearchBox.Text = "";
        FilterBox.SelectedIndex = 0;
        SortBox.SelectedIndex = 0;
        ApplyFilter();
        ScanPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
    }

    private async void Filter_Changed(object sender, object e)
    {
        _filterDelay?.Cancel();
        var delay = new CancellationTokenSource();
        _filterDelay = delay;
        try
        {
            await Task.Delay(250, delay.Token);
            if (_plan is null || _resultSignature != Signature()) return;
            var plan = _plan;
            var search = SearchBox.Text.Trim();
            var filter = FilterBox.SelectedIndex;
            var sort = SortBox.SelectedIndex;
            var filtered = await Task.Run(() => FilterItems(plan.Items, search, filter, sort, delay.Token), delay.Token);
            if (_filterDelay != delay || _plan != plan || _resultSignature != Signature()) return;
            _filtered = filtered;
            _page = 0;
            ShowPage();
        }
        catch (OperationCanceledException) { return; }
    }
    private void ApplyFilter()
    {
        if (_plan is null || _resultSignature != Signature()) return;
        // Plans are already sorted by source path; showing the initial page needs no full sort.
        _filtered = SearchBox.Text.Length == 0 && FilterBox.SelectedIndex == 0 && SortBox.SelectedIndex == 0
            ? _plan.Items as PlanItem[] ?? _plan.Items.ToArray()
            : FilterItems(_plan.Items, SearchBox.Text.Trim(), FilterBox.SelectedIndex, SortBox.SelectedIndex, CancellationToken.None);
        _page = 0;
        ShowPage();
    }

    private static PlanItem[] FilterItems(IReadOnlyList<PlanItem> items, string search, int filter, int sort, CancellationToken token)
    {
        IEnumerable<PlanItem> query = items;
        if (!string.IsNullOrEmpty(search)) query = query.Where(x => x.SourcePath.Contains(search, StringComparison.OrdinalIgnoreCase) || x.TargetPath.Contains(search, StringComparison.OrdinalIgnoreCase));
        query = filter switch
        {
            1 => query.Where(x => x.Category != PlanCategory.Dated || x.Warnings.Any(w => w.Contains("Metadata read failed"))),
            2 => query.Where(x => x.Warnings.Count > 0),
            _ => query
        };
        query = sort switch
        {
            1 => query.OrderBy(x => x.TargetPath, StringComparer.OrdinalIgnoreCase),
            2 => query.OrderBy(x => x.CaptureTime),
            _ => query.OrderBy(x => x.SourcePath, StringComparer.OrdinalIgnoreCase)
        };
        return query.Select(x => { token.ThrowIfCancellationRequested(); return x; }).ToArray();
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        if (_page > 0) { _page--; ShowPage(); }
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if ((_page + 1) * PageSize < _filtered.Length) { _page++; ShowPage(); }
    }

    private void ShowPage()
    {
        _rows.Clear();
        foreach (var item in _filtered.Skip(_page * PageSize).Take(PageSize)) _rows.Add(new ResultRow(item));
        if (CountLabel is not null && _plan is not null)
            CountLabel.Text = $"第 {_page + 1:N0} 頁，共 {Math.Max(1, (_filtered.Length + PageSize - 1) / PageSize):N0} 頁；符合 {_filtered.Length:N0} / {_plan.Items.Count:N0} 個項目";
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
          .AppendLine("\n判斷依據與原始證據：");
        foreach (var evidence in item.Evidence) sb.AppendLine($"{evidence.Field} = {evidence.Value ?? "(無)"}：{evidence.Conclusion}");
        sb.AppendLine("\n警告：");
        foreach (var warning in item.Warnings) sb.AppendLine(warning);
        if (_copyCheck?.Items.FirstOrDefault(c => c.Item.SourcePath == item.SourcePath) is { } check)
            sb.AppendLine($"\n預檢：{check.Disposition}；{check.Reason}");
        if (_copyResults?.FirstOrDefault(c => c.Item.SourcePath == item.SourcePath) is { } result)
            sb.AppendLine($"複製結果：{result.Outcome}；{result.Reason}");
        DetailLabel.Text = sb.ToString();
    }

    private async void Preflight_Click(object sender, RoutedEventArgs e)
    {
        if (_plan is null || _resultSignature != Signature())
        { CopyStatus.Text = "設定已變更，請重新掃描。"; CopyButton.IsEnabled = false; return; }
        PreflightButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        _cancel = new CancellationTokenSource();
        var plan = _plan;
        var progress = new Progress<CopyProgress>(p => CopyStatus.Text = $"{p.Stage} {p.Completed:N0}/{p.Total:N0}：{Path.GetFileName(p.Path)}");
        try
        {
            _copyCheck = await Task.Run(() => new CopyOrganizer(new ExifToolReader(ExifBox.Text.Trim()))
                .PreflightAsync(plan, _sources.ToArray(), OutputBox.Text, _cancel.Token, progress));
            var c = _copyCheck;
            var blocked = c.Items.Where(x => x.Disposition is CopyDisposition.Skipped or CopyDisposition.Conflict).ToArray();
            IncompleteLabel.Text = (plan.ScanWarnings.Count == 0 ? "" : "掃描警告：\n" + string.Join("\n", plan.ScanWarnings) + "\n") +
                (c.Errors.Count == 0 ? "" : "預檢錯誤：\n" + string.Join("\n", c.Errors) + "\n") +
                (blocked.Length == 0 ? "" : $"預檢略過／衝突 {blocked.Length} 筆：\n" +
                    string.Join("\n", blocked.Take(30).Select(x => $"{Path.GetFileName(x.Item.SourcePath)}：{x.Reason}")) +
                    (blocked.Length > 30 ? "\n其餘請點選檔案查看原因。" : ""));
            CopyStatus.Text = $"目的地 {OutputBox.Text}；可複製 {c.Items.Count(x => x.Disposition == CopyDisposition.Ready):N0}；已驗證 {c.Items.Count(x => x.Disposition == CopyDisposition.AlreadyVerified):N0}；略過 {c.Items.Count(x => x.Disposition == CopyDisposition.Skipped):N0}；衝突 {c.Items.Count(x => x.Disposition == CopyDisposition.Conflict):N0}；預估新增 {c.RequiredBytes:N0} 位元組。{string.Join("；", c.Errors)}";
            _copySteps = c.Items.GroupBy(x => x.Item.PairStatus == PairStatus.Confirmed
                    ? "pair:" + x.Item.PairId : "file:" + x.Item.SourcePath)
                .Where(g => g.Any(x => x.Disposition == CopyDisposition.Ready))
                .Select(g => g.Select(x => x.Item).ToArray()).ToList();
            _copyStep = 0;
            _copyResults = null;
            CopyButton.IsEnabled = _copySteps.Count > 0 && c.Errors.Count == 0;
            CopyButton.Content = "處理下一筆";
            if (CopyButton.IsEnabled) CopyStatus.Text += $" 下一筆：{string.Join(" + ", _copySteps[0].Select(x => Path.GetFileName(x.SourcePath)))}。";
        }
        catch (OperationCanceledException) { CopyStatus.Text = "預檢已取消。"; }
        catch (Exception ex) { CopyStatus.Text = "預檢失敗：" + ex.Message; }
        finally { _cancel?.Dispose(); _cancel = null; PreflightButton.IsEnabled = true; }
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_plan is null || _copyCheck is null || _resultSignature != Signature())
        { CopyStatus.Text = "請重新掃描與預檢。"; CopyButton.IsEnabled = false; return; }
        CopyButton.IsEnabled = false;
        PreflightButton.IsEnabled = false;
        _cancel = new CancellationTokenSource();
        var plan = _plan;
        var step = _copySteps[_copyStep];
        var progress = new Progress<CopyProgress>(p => CopyStatus.Text = $"第 {_copyStep + 1}/{_copySteps.Count} 筆：{p.Stage}；{Path.GetFileName(p.Path)}");
        try
        {
            var batch = await Task.Run(() => new CopyOrganizer(new ExifToolReader(ExifBox.Text.Trim()))
                .CopyAsync(plan, _sources.ToArray(), OutputBox.Text, _cancel.Token, progress,
                    step.Select(x => x.SourcePath).ToArray()));
            _copyResults = (_copyResults ?? []).Concat(batch).ToArray();
            _copyStep++;
            CopyStatus.Text = $"第 {_copyStep}/{_copySteps.Count} 筆：" +
                string.Join("；", batch.Select(x => $"{Path.GetFileName(x.Item.SourcePath)} {x.Outcome}：{x.Reason}"));
            if (batch.Any(x => x.Outcome is CopyOutcome.Conflict or CopyOutcome.Failed or CopyOutcome.Cancelled))
            {
                _copyCheck = null;
                CopyStatus.Text += " 請檢查原因並重新預檢後再繼續。";
            }
            else if (_copyStep < _copySteps.Count)
                CopyStatus.Text += $" 下一筆：{string.Join(" + ", _copySteps[_copyStep].Select(x => Path.GetFileName(x.SourcePath)))}。";
            else CopyStatus.Text += " 全部處理完畢。";
            CopyButton.IsEnabled = _copyCheck is not null && _copyStep < _copySteps.Count;
            ResultsList_SelectionChanged(ResultsList, null!);
        }
        catch (OperationCanceledException) { _copyCheck = null; CopyStatus.Text = "已取消；可重新預檢後重試。"; }
        catch (Exception ex) { _copyCheck = null; CopyStatus.Text = "複製失敗：" + ex.Message; }
        finally { _cancel?.Dispose(); _cancel = null; PreflightButton.IsEnabled = true; }
    }
}

public sealed class ResultRow
{
    public ResultRow(PlanItem item) => Item = item;
    public PlanItem Item { get; }
    public string SourcePath => Item.SourcePath;
    public string TargetPath => Item.TargetPath;
    public string Label => $"{Path.GetFileName(Item.SourcePath)} → {Path.GetFileName(Item.TargetPath)}；" +
        (Item.Warnings.Any(w => w.Contains("Metadata read failed")) ? "讀取失敗" :
         Item.Category == PlanCategory.PairNeedsReview ? "配對待確認" :
         Item.Category == PlanCategory.DateNeedsReview ? "日期待確認" : "正常") +
        (Item.Warnings.Any(w => w.Contains("Target conflict")) ? "；目標路徑衝突" : "") +
        (Item.Warnings.Count > 0 ? "；有警告" : "");
}
