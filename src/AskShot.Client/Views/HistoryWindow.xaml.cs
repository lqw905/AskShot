using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AskShot.Client.Services;

namespace AskShot.Client.Views;

public partial class HistoryWindow : Window
{
    private readonly InferenceClient _client;
    private List<HistoryEntry> _records = [];

    public HistoryWindow(InferenceClient client)
    {
        InitializeComponent();
        _client = client;
        Loaded += async (_, _) => await LoadRecentAsync();
    }

    // ═══════════════════════════════════════════════════════════
    //  Title Bar
    // ═══════════════════════════════════════════════════════════

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement fe &&
            (fe == BtnMinimize || fe == BtnClose)) return;
        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async Task LoadRecentAsync()
    {
        try
        {
            StatusText.Text = "加载中...";
            var records = await _client.GetRecentAsync(limit: 50, hours: 0);
            SetRecords(records ?? []);
            StatusText.Text = $"共 {_records.Count} 条记录";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"加载失败: {ex.Message}";
        }
    }

    private async Task SearchAsync()
    {
        try
        {
            var query = SearchBox.Text.Trim();
            StatusText.Text = "搜索中...";
            var records = string.IsNullOrEmpty(query)
                ? await _client.GetRecentAsync(limit: 50, hours: 0)
                : await _client.SearchHistoryAsync(query, limit: 50);
            SetRecords(records ?? []);
            StatusText.Text = $"共 {_records.Count} 条记录";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"搜索失败: {ex.Message}";
        }
    }

    private void SetRecords(List<HistoryEntry> records)
    {
        _records = records;
        HistoryList.Items.Clear();
        foreach (var record in _records)
        {
            var firstLine = (record.Analysis ?? "")
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "(空记录)";
            if (firstLine.Length > 80)
                firstLine = firstLine[..80] + "...";

            HistoryList.Items.Add(new ListBoxItem
            {
                Content = $"{(record.IsFavorite ? "★" : " ")} {record.Id}  {firstLine}",
                Tag = record,
            });
        }

        if (HistoryList.Items.Count > 0)
            HistoryList.SelectedIndex = 0;
        else
            DetailsBox.Text = "";
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is not ListBoxItem { Tag: HistoryEntry record })
            return;

        var sb = new System.Text.StringBuilder();
        if (!string.IsNullOrEmpty(record.Timestamp))
        {
            sb.AppendLine($"时间：{record.Timestamp.Replace("T", " ")}");
        }
        else if (!string.IsNullOrEmpty(record.Id))
        {
            // 从 ID 中解析时间 (格式: YYYY-MM-DD_HHmmss_hash)
            var timePart = record.Id.Length >= 19 ? record.Id[..19] : record.Id;
            sb.AppendLine($"ID：{timePart}");
        }

        if (!string.IsNullOrEmpty(record.UserQuestion))
            sb.AppendLine($"问题：{record.UserQuestion}");
        if (!string.IsNullOrEmpty(record.PromptTemplateName))
            sb.AppendLine($"模板：{record.PromptTemplateName}");

        sb.AppendLine();
        if (!string.IsNullOrEmpty(record.Analysis))
        {
            sb.AppendLine(record.Analysis);
        }
        else if (!string.IsNullOrEmpty(record.OcrText))
        {
            sb.AppendLine(record.OcrText);
        }
        else
        {
            sb.AppendLine("(无内容)");
        }

        if (!string.IsNullOrEmpty(record.ScreenshotPath))
            sb.AppendLine($"\n截图：{record.ScreenshotPath}");

        DetailsBox.Text = sb.ToString();
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async void Recent_Click(object sender, RoutedEventArgs e) => await LoadRecentAsync();

    private async void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not ListBoxItem { Tag: HistoryEntry record })
            return;

        try
        {
            record.IsFavorite = await _client.ToggleFavoriteAsync(record.Id);
            var index = HistoryList.SelectedIndex;
            SetRecords(_records);
            HistoryList.SelectedIndex = index;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"收藏失败: {ex.Message}";
        }
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync();
    }
}
