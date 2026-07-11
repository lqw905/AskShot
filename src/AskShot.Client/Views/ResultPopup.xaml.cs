using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Text.RegularExpressions;
using AskShot.Client.Models;

namespace AskShot.Client.Views;

public partial class ResultPopup : Window
{
    private bool _pinned;
    private int _requestVersion;
    private CancellationTokenSource? _analysisCancellation;
    private string _textBeforePendingFollowUp = "";
    private Button[] _taskButtons = [];
    private readonly CanonicalExplainCache _explainCache = new();

    public bool IsPinned => _pinned;

    public string CurrentAnswer { get; private set; } = "";
    public string CurrentTaskType { get; private set; } = AnalysisTasks.Explain;

    /// <summary>Popup 持有的截图 base64，追问题时使用，不受全局字段覆盖影响。</summary>
    public string? ImageBase64 { get; set; }
    public string ImageHash { get; set; } = "";
    public BitmapSource? CapturedImage { get; set; }
    public string? ScreenshotPath { get; set; }

    public ResultPopup()
    {
        InitializeComponent();
        _taskButtons =
        [
            ExplainButton, TranslateButton, SummarizeButton,
            CodeButton, ErrorButton, StepsButton,
        ];
        UpdateTaskVisuals(AnalysisTasks.Explain);
        QuestionBox.TextChanged += (_, _) =>
        {
            PlaceholderText.Visibility = string.IsNullOrEmpty(QuestionBox.Text)
                ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    public (int Version, CancellationToken Token) BeginTask(
        string taskType, Point? cursorPos = null)
    {
        if (!AnalysisTasks.IsValid(taskType))
            taskType = AnalysisTasks.Explain;

        var request = StartRequest();
        CurrentTaskType = taskType;
        CurrentAnswer = "";
        UpdateTaskVisuals(taskType);
        LoadingPanel.Visibility = Visibility.Visible;
        ResultPanel.Visibility = Visibility.Collapsed;
        TaskNoticeBar.Visibility = Visibility.Collapsed;
        ResultText.Clear();
        QuestionBox.IsEnabled = false;
        AskButton.IsEnabled = false;

        if (!IsVisible)
            ShowPopup(cursorPos);

        return request;
    }

    public bool TryShowTaskResult(
        int version, string text, string? effectiveTask = null, string? notice = null)
    {
        if (version != _requestVersion || !IsLoaded) return false;

        if (effectiveTask != null && AnalysisTasks.IsValid(effectiveTask))
        {
            CurrentTaskType = effectiveTask;
            UpdateTaskVisuals(effectiveTask);
        }

        var cleaned = CleanDisplayText(text);
        cleaned = _explainCache.Resolve(cleaned, effectiveTask ?? CurrentTaskType);
        CurrentAnswer = cleaned;
        ResultText.Text = cleaned;
        TaskNoticeText.Text = notice ?? "";
        TaskNoticeBar.Visibility = string.IsNullOrWhiteSpace(notice)
            ? Visibility.Collapsed
            : Visibility.Visible;

        LoadingPanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
        QuestionBox.IsEnabled = true;
        AskButton.IsEnabled = true;
        return true;
    }

    public bool TryShowCachedExplain(int version)
    {
        return _explainCache.TryGet(out var answer) &&
            TryShowTaskResult(version, answer, AnalysisTasks.Explain);
    }

    private void ShowPopup(Point? cursorPos)
    {
        double w = double.IsNaN(Width) ? 430 : Width;
        double h = double.IsNaN(Height) ? 368 : Height;
        double workRight = SystemParameters.WorkArea.Right;
        double workBottom = SystemParameters.WorkArea.Bottom;

        Left = workRight - w - 16;
        Top = workBottom - h - 16;

        Opacity = 0;
        Show();
        Activate();

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new QuadraticEase(),
        };
        BeginAnimation(OpacityProperty, fade);
    }

    public (int Version, CancellationToken Token) BeginFollowUp(string question)
    {
        var request = StartRequest();
        _textBeforePendingFollowUp = ResultText.Text.TrimEnd();
        ResultText.Text = $"{_textBeforePendingFollowUp}\n\n{question}\n分析中...";
        ResultText.ScrollToEnd();
        QuestionBox.IsEnabled = false;
        AskButton.IsEnabled = false;
        return request;
    }

    public event EventHandler<string>? FollowUpAsked;
    public event EventHandler<string>? TaskRequested;

    public bool TryAppendFollowUp(int version, string text, string question)
    {
        if (version != _requestVersion || !IsLoaded) return false;

        var cleaned = CleanDisplayText(text, question);
        CurrentAnswer = cleaned;
        ResultText.Text = $"{_textBeforePendingFollowUp}\n\n{question}\n{cleaned}";
        ResultText.ScrollToEnd();
        QuestionBox.IsEnabled = true;
        AskButton.IsEnabled = true;
        QuestionBox.Focus();
        return true;
    }

    private (int Version, CancellationToken Token) StartRequest()
    {
        _analysisCancellation?.Cancel();
        _analysisCancellation?.Dispose();
        _analysisCancellation = new CancellationTokenSource();
        return (++_requestVersion, _analysisCancellation.Token);
    }

    private void UpdateTaskVisuals(string taskType)
    {
        TaskTitleText.Text = AnalysisTasks.Label(taskType);
        LoadingText.Text = AnalysisTasks.LoadingText(taskType);

        foreach (var button in _taskButtons)
        {
            var isActive = string.Equals(button.Tag?.ToString(), taskType,
                StringComparison.Ordinal);
            if (isActive)
            {
                button.SetResourceReference(BackgroundProperty, "BrandBrush");
                button.Foreground = Brushes.White;
                button.SetResourceReference(BorderBrushProperty, "BrandBrush");
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.SetResourceReference(ForegroundProperty, "MutedForegroundBrush");
                button.BorderBrush = Brushes.Transparent;
            }
        }
    }

    private void Task_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string taskType })
            TaskRequested?.Invoke(this, taskType);
    }

    private void AskFollowUp_Click(object sender, RoutedEventArgs e)
    {
        var question = QuestionBox.Text.Trim();
        if (!string.IsNullOrEmpty(question))
        {
            FollowUpAsked?.Invoke(this, question);
            QuestionBox.Clear();
        }
    }

    private void QuestionBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AskFollowUp_Click(sender, e);
            e.Handled = true;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1) DragMove();
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        _pinned = !_pinned;
        Topmost = _pinned;
        PinButton.Content = _pinned ? "已固定" : "固定";
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _analysisCancellation?.Cancel();
        _analysisCancellation?.Dispose();
        _analysisCancellation = null;
        CapturedImage = null;
        base.OnClosed(e);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(ResultText.Text);
    }

    private static string CleanDisplayText(string text, string? stripQuestion = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var cleaned = text.Replace("\r\n", "\n").Replace("\r", "\n");
        cleaned = Regex.Replace(cleaned, @"```[a-zA-Z0-9_-]*\n?", "");
        cleaned = cleaned.Replace("```", "");
        cleaned = Regex.Replace(cleaned, @"(?m)^\s{0,3}#{1,6}\s*", "");
        cleaned = Regex.Replace(cleaned, @"\*\*([^*\n]+)\*\*", "$1");
        cleaned = Regex.Replace(cleaned, @"__([^_\n]+)__", "$1");
        cleaned = Regex.Replace(cleaned, @"(?<!\*)\*([^*\n]+)\*(?!\*)", "$1");
        cleaned = Regex.Replace(cleaned, @"(?m)^\s*[*+-]\s+", "• ");
        cleaned = Regex.Replace(cleaned, @"(?m)^\s*[-*_]{3,}\s*$", "");
        cleaned = Regex.Replace(cleaned, @"[ \t]+\n", "\n");
        cleaned = Regex.Replace(cleaned, @"\n{3,}", "\n\n");

        // Strip leading repetition of the user's question from the explanation body.
        if (!string.IsNullOrWhiteSpace(stripQuestion))
        {
            var lines = cleaned.Split('\n');
            var q = stripQuestion.Trim();
            for (int i = 0; i < Math.Min(3, lines.Length); i++)
            {
                var line = lines[i].Trim();
                if (line.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith(q, StringComparison.OrdinalIgnoreCase) ||
                    line.Replace(" ", "").Contains(q.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = "";
                }
            }
            cleaned = string.Join("\n", lines);
            // Re-collapse multiple blank lines after stripping
            cleaned = Regex.Replace(cleaned, @"\n{3,}", "\n\n");
        }

        return cleaned.Trim();
    }
}
