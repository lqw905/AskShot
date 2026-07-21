using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AskShot.Client.Models;
using AskShot.Client.Services;

namespace AskShot.Client;

public partial class MainWindow : Window
{
    private readonly InferenceClient _client;
    private readonly AppConfig _config;
    private readonly PromptTemplateStore _promptTemplateStore = new();
    private readonly UpdateService _updateService = new();
    private CancellationTokenSource? _updateCancellation;
    private List<PromptTemplate> _promptTemplates = [];
    private PromptTemplate? _selectedPromptTemplate;
    private bool _loadingPromptUi;

    public event Action? ConfigSaved;
    public event Func<Task>? RestartRequested;

    public MainWindow(InferenceClient client)
    {
        InitializeComponent();
        _client = client;
        _config = AppConfig.Load();
        LoadConfigToUi();
        LblCurrentVersion.Text = $"当前版本 v{UpdateService.CurrentVersion.ToString(3)}";
        Loaded += async (_, _) => await RefreshServiceStatusAsync();
    }

    private void LoadConfigToUi()
    {
        TxtHotkey.Text = _config.Hotkeys.CaptureAndAnalyze;
        TxtEndpoint.Text = _config.Llm.Endpoint;
        TxtApiKey.Text = _config.Llm.ApiKey;
        TxtModel.Text = _config.Llm.Model;
        SldTemperature.Value = _config.Llm.Temperature;
        LblTemperature.Text = _config.Llm.Temperature.ToString("F1");
        TxtMaxTokens.Text = _config.Llm.MaxTokens.ToString();

        // 先设置所有输入字段，再设置 checkbox（避免 Checked/Unchecked 事件触发 SaveConfigFromUi
        // 时读到未初始化的 TextBox 值，导致覆盖已保存的配置）
        TxtScreenshotPath.Text = string.IsNullOrEmpty(_config.Data.ScreenshotPath)
            ? Path.Combine(AppConfig.DataDir, "screenshots")
            : _config.Data.ScreenshotPath;
        TxtScreenshotPath.IsEnabled = _config.Data.SaveScreenshots;
        TxtRetentionDays.Text = _config.Data.HistoryRetentionDays.ToString();

        ChkSaveScreenshots.IsChecked = _config.Data.SaveScreenshots;
        LoadPromptTemplatesToUi();
    }

    private void SaveConfigFromUi()
    {
        _config.Llm.Endpoint = TxtEndpoint.Text.Trim();
        _config.Llm.ApiKey = TxtApiKey.Text.Trim();
        _config.Llm.Model = TxtModel.Text.Trim();
        _config.Llm.Temperature = (float)SldTemperature.Value;
        _config.Llm.MaxTokens = int.TryParse(TxtMaxTokens.Text, out var mt) ? mt : 2048;

        _config.Data.SaveScreenshots = ChkSaveScreenshots.IsChecked == true;
        _config.Data.ScreenshotPath = TxtScreenshotPath.Text;
        _config.Data.HistoryRetentionDays = int.TryParse(TxtRetentionDays.Text, out var rd) ? rd : 30;
        _config.Hotkeys.CaptureAndAnalyze = string.IsNullOrWhiteSpace(TxtHotkey.Text)
            ? "Ctrl+Shift+A"
            : TxtHotkey.Text.Trim();
        if (CmbPromptTemplates?.SelectedItem is PromptTemplate selectedPrompt)
            _config.Prompt.SelectedTemplateId = selectedPrompt.Id;

        _config.Save();
        ConfigSaved?.Invoke();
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

    // ═══════════════════════════════════════════════════════════
    //  Toast Notification
    // ═══════════════════════════════════════════════════════════

    private async void ShowToast(string message, int durationMs = 2000)
    {
        ToastText.Text = message;
        ToastBar.Visibility = Visibility.Visible;
        await Task.Delay(durationMs);
        ToastBar.Visibility = Visibility.Collapsed;
    }

    // ═══════════════════════════════════════════════════════════
    //  Tab Actions
    // ═══════════════════════════════════════════════════════════

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        SaveConfigFromUi();

        var healthy = await _client.IsHealthy();
        if (!healthy)
        {
            MessageBox.Show("Python 服务未响应", "连接测试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var result = await _client.TestLlmConnectionAsync(_config.Llm);
            if (result == null)
            {
                MessageBox.Show("API 测试无响应", "连接测试", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBox.Show(result.Message, "连接测试", MessageBoxButton.OK,
                result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"API 测试失败: {ex.Message}", "连接测试", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SldTemperature_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblTemperature == null || _config == null) return;
        LblTemperature.Text = e.NewValue.ToString("F1");
    }

    private void SaveConfig(object sender, RoutedEventArgs e) => SaveConfigFromUi();

    private void SaveConfig_Click(object sender, RoutedEventArgs e)
    {
        SaveConfigFromUi();
        ShowToast("设置已保存");
    }

    private void LoadPromptTemplatesToUi(string? selectedId = null)
    {
        _loadingPromptUi = true;
        try
        {
            _promptTemplates = _promptTemplateStore.LoadTemplates();
            CmbPromptTemplates.ItemsSource = null;
            CmbPromptTemplates.ItemsSource = _promptTemplates;

            selectedId ??= _config.Prompt.SelectedTemplateId;
            var selected = _promptTemplates.FirstOrDefault(
                    t => string.Equals(t.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                ?? _promptTemplates.First(t => t.Id == PromptTemplateStore.DefaultTemplateId);

            CmbPromptTemplates.SelectedItem = selected;
            ApplyPromptTemplateToEditor(selected);
        }
        finally
        {
            _loadingPromptUi = false;
        }
    }

    private void ApplyPromptTemplateToEditor(PromptTemplate template)
    {
        _selectedPromptTemplate = template;
        TxtPromptName.Text = template.Name;
        TxtSystemPrompt.Text = template.SystemPrompt;

        var editable = !template.IsBuiltin;
        TxtPromptName.IsReadOnly = !editable;
        TxtSystemPrompt.IsReadOnly = !editable;
        BtnSavePrompt.IsEnabled = editable;
        BtnDeletePrompt.IsEnabled = editable;
        BtnRestoreDefaultPrompt.IsEnabled = template.Id != PromptTemplateStore.DefaultTemplateId;
        LblPromptTemplateState.Text = editable ? "自定义模板" : "默认模板只读";
    }

    private void PromptTemplate_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CmbPromptTemplates.SelectedItem is not PromptTemplate template)
            return;

        ApplyPromptTemplateToEditor(template);
        if (_loadingPromptUi)
            return;

        _config.Prompt.SelectedTemplateId = template.Id;
        _config.Save();
        ConfigSaved?.Invoke();
    }

    private void NewPrompt_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var template = _promptTemplateStore.CreateTemplate(
                "未命名模板",
                "请根据截图内容完成分析，使用中文，直接给出结论和必要依据。");
            SelectPromptTemplate(template.Id);
            ShowToast("已新建模板");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"新建模板失败：{ex.Message}", "AskShot",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPromptTemplate == null) return;

        try
        {
            var template = _promptTemplateStore.CopyTemplate(_selectedPromptTemplate);
            SelectPromptTemplate(template.Id);
            ShowToast("已复制模板");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"复制模板失败：{ex.Message}", "AskShot",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SavePrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPromptTemplate == null || _selectedPromptTemplate.IsBuiltin)
            return;

        try
        {
            var template = _selectedPromptTemplate.Clone();
            template.Name = TxtPromptName.Text;
            template.SystemPrompt = TxtSystemPrompt.Text;
            var saved = _promptTemplateStore.SaveTemplate(template);
            SelectPromptTemplate(saved.Id);
            ShowToast("模板已保存");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "保存模板失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeletePrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPromptTemplate == null || _selectedPromptTemplate.IsBuiltin)
            return;

        var result = MessageBox.Show(
            $"删除模板“{_selectedPromptTemplate.Name}”？",
            "AskShot",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
            return;

        try
        {
            _promptTemplateStore.DeleteTemplate(_selectedPromptTemplate.Id);
            SelectPromptTemplate(PromptTemplateStore.DefaultTemplateId);
            ShowToast("模板已删除");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除模板失败：{ex.Message}", "AskShot",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RestoreDefaultPrompt_Click(object sender, RoutedEventArgs e)
    {
        SelectPromptTemplate(PromptTemplateStore.DefaultTemplateId);
        ShowToast("已恢复默认提示词");
    }

    private void SelectPromptTemplate(string templateId)
    {
        _config.Prompt.SelectedTemplateId = templateId;
        _config.Save();
        LoadPromptTemplatesToUi(templateId);
        ConfigSaved?.Invoke();
    }

    private void BrowseScreenshotPath_Click(object sender, RoutedEventArgs e)
    {
        var initial = TxtScreenshotPath.Text;
        if (string.IsNullOrEmpty(initial) || !Directory.Exists(initial))
            initial = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择截图保存目录",
            InitialDirectory = initial,
        };
        if (dialog.ShowDialog() == true)
        {
            TxtScreenshotPath.Text = dialog.FolderName;
            SaveConfigFromUi();
        }
    }

    private async void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        var btn = (System.Windows.Controls.Button)sender;
        if (btn.Content?.ToString() == "清空历史记录")
        {
            // First click: ask for confirmation
            btn.Content = "确认清空？";
            btn.Style = (Style)FindResource("PrimaryButton");
            // Reset after 3 seconds if not confirmed
            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (btn.Content?.ToString() == "确认清空？")
                {
                    btn.Content = "清空历史记录";
                    btn.Style = (Style)FindResource("DangerGhostButton");
                }
            };
            timer.Start();
            return;
        }

        // Confirmed: clear history
        btn.Content = "清空历史记录";
        btn.Style = (Style)FindResource("DangerGhostButton");

        try
        {
            var deleted = await _client.ClearHistoryAsync();
            ShowToast($"已清空 {deleted} 条历史记录");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"清空历史失败: {ex.Message}", "AskShot",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        // 优先打开用户设置的截图保存目录（开启截图保存且设置了路径时）
        var targetDir = (_config.Data.SaveScreenshots && !string.IsNullOrEmpty(_config.Data.ScreenshotPath))
            ? _config.Data.ScreenshotPath
            : AppConfig.DataDir;
        Directory.CreateDirectory(targetDir);
        Process.Start(new ProcessStartInfo("explorer.exe", targetDir) { UseShellExecute = true });
    }

    private async void RestartService_Click(object sender, RoutedEventArgs e)
    {
        LblServiceStatus.Text = "Python 服务: 重启中...";
        ServiceDot.Fill = (Brush)FindResource("MutedForegroundBrush");
        if (RestartRequested != null)
            await RestartRequested.Invoke();
        await RefreshServiceStatusAsync();
    }

    private async void RefreshService_Click(object sender, RoutedEventArgs e)
    {
        await RefreshServiceStatusAsync();
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        _updateCancellation?.Cancel();
        _updateCancellation?.Dispose();
        _updateCancellation = new CancellationTokenSource();
        var token = _updateCancellation.Token;

        BtnCheckUpdate.IsEnabled = false;
        BtnCheckUpdate.Content = "检查中...";
        LblUpdateStatus.Text = "正在连接 GitHub...";
        UpdateProgress.Visibility = Visibility.Collapsed;

        try
        {
            var result = await _updateService.CheckForUpdateAsync(token);
            if (!result.IsUpdateAvailable)
            {
                LblUpdateStatus.Text = $"已是最新版本（v{result.CurrentVersion.ToString(3)}）";
                ShowToast("当前已是最新版本");
                return;
            }

            var release = result.LatestRelease;
            LblUpdateStatus.Text = $"发现新版本 {release.TagName}";
            var shouldDownload = MessageBox.Show(
                $"发现新版本 {release.TagName}。\n\n" +
                $"安装包大小：{FormatBytes(release.Size)}\n" +
                "是否现在下载？",
                "AskShot 更新",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (shouldDownload != MessageBoxResult.Yes)
                return;

            UpdateProgress.Value = 0;
            UpdateProgress.Visibility = Visibility.Visible;
            BtnCheckUpdate.Content = "下载中 0%";
            var progress = new Progress<int>(value =>
            {
                UpdateProgress.Value = value;
                BtnCheckUpdate.Content = $"下载中 {value}%";
                LblUpdateStatus.Text = $"正在下载 {release.AssetName}：{value}%";
            });
            var installerPath = await _updateService.DownloadInstallerAsync(
                release, progress, token);

            LblUpdateStatus.Text = "下载完成，SHA-256 校验通过";
            var shouldInstall = MessageBox.Show(
                "安装包已下载并校验通过。\n\n" +
                "是否立即安装？AskShot 将退出，安装程序随后启动。",
                "AskShot 更新",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (shouldInstall != MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{installerPath}\"")
                {
                    UseShellExecute = true,
                });
                return;
            }

            Process.Start(new ProcessStartInfo(installerPath)
            {
                UseShellExecute = true,
            });
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            // Window closed or a newer update request replaced this one.
        }
        catch (Exception ex)
        {
            LblUpdateStatus.Text = "检查或下载更新失败";
            MessageBox.Show(
                $"更新失败：{ex.Message}",
                "AskShot 更新",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (IsLoaded)
            {
                BtnCheckUpdate.IsEnabled = true;
                BtnCheckUpdate.Content = "检查更新";
                UpdateProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task RefreshServiceStatusAsync()
    {
        LblServiceStatus.Text = "Python 服务: 检测中...";
        ServiceDot.Fill = (Brush)FindResource("MutedForegroundBrush");
        var healthy = await _client.IsHealthy();
        if (healthy)
        {
            LblServiceStatus.Text = "Python 服务: 运行中";
            ServiceDot.Fill = (Brush)FindResource("SuccessBrush");
        }
        else
        {
            LblServiceStatus.Text = "Python 服务: 未运行";
            ServiceDot.Fill = (Brush)FindResource("ErrorBrush");
        }
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / 1024d / 1024d:F1} MB"
            : $"{bytes / 1024d:F1} KB";

    protected override void OnClosed(EventArgs e)
    {
        _updateCancellation?.Cancel();
        _updateCancellation?.Dispose();
        _updateService.Dispose();
        base.OnClosed(e);
    }
}
