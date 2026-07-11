namespace AskShot.Client.Models;

public static class AnalysisTasks
{
    public const string Explain = "explain";
    public const string Translate = "translate";
    public const string Summarize = "summarize";
    public const string Code = "code";
    public const string Error = "error";
    public const string Steps = "steps";

    public static IReadOnlyList<string> All { get; } =
        [Explain, Translate, Summarize, Code, Error, Steps];

    public static string Label(string taskType) => taskType switch
    {
        Translate => "翻译",
        Summarize => "总结",
        Code => "代码",
        Error => "报错",
        Steps => "步骤",
        _ => "解释",
    };

    public static string LoadingText(string taskType) => taskType switch
    {
        Translate => "正在翻译...",
        Summarize => "正在提炼重点...",
        Code => "正在提取代码...",
        Error => "正在分析报错...",
        Steps => "正在整理步骤...",
        _ => "正在解释...",
    };

    public static bool IsValid(string taskType) => All.Contains(taskType);
}
