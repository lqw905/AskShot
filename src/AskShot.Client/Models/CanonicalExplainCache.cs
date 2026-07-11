namespace AskShot.Client.Models;

/// <summary>
/// Keeps one canonical explanation for a screenshot so every task fallback is stable.
/// </summary>
public sealed class CanonicalExplainCache
{
    private string? _answer;

    public bool TryGet(out string answer)
    {
        answer = _answer ?? "";
        return _answer != null;
    }

    public string Resolve(string answer, string effectiveTask)
    {
        if (effectiveTask != AnalysisTasks.Explain || string.IsNullOrWhiteSpace(answer))
            return answer;

        _answer ??= answer;
        return _answer;
    }
}
