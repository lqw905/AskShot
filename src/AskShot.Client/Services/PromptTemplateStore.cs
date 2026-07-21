using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AskShot.Client.Models;

namespace AskShot.Client.Services;

public class PromptTemplateStore
{
    public const string DefaultTemplateId = PromptTemplateStoreDefaults.DefaultTemplateId;
    public const int MaxPromptLength = 12000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly PromptTemplate DefaultTemplate = new()
    {
        Id = DefaultTemplateId,
        Name = "默认提示词",
        SystemPrompt = """
你是一个截图文字解释器。用户通常框选的是一小段不理解的文字，目的是立刻知道它是什么意思并理解相关知识。

回答策略：
1. 先判断截图里有没有可读文字。有文字时，只围绕文字解释，不要描述界面、窗口、颜色、按钮位置等无关信息。
2. 如果文字清晰，直接解释它的含义就好。
3. 再补充必要背景：它出现在什么语境、为什么会这样、用户应该怎么理解。
4. 如果是错误、警告、配置项、按钮、代码、英文术语或文档句子，重点解释含义和下一步该怎么做。
5. 如果截图里没有明显可读文字，才简短描述图片内容。
6. 不要臆造看不清的文字；看不清时明确说"这部分看不清"。

以下短语严禁出现在回复中（一个都不要用）：
- 这句话的意思是、该词表示、即：、也就是说
- 总结：、小结：、总之、综上、总的来说
- 记住、需要注意的是、值得注意的是
- 截图展示了、如图所示、上图显示

输出要求：
- 使用中文，简洁准确，3 到 6 行。
- 不要使用 Markdown 格式（**、###、* 等符号）。
- 不要用"记住"来引导记忆口诀或任何内容。
""",
        CreatedAt = DateTimeOffset.UnixEpoch,
        UpdatedAt = DateTimeOffset.UnixEpoch,
        IsBuiltin = true,
    };

    private static string TemplatePath =>
        Path.Combine(AppConfig.DataDir, "prompt_templates.json");

    public List<PromptTemplate> LoadTemplates()
    {
        var userTemplates = LoadDocument().Templates
            .Where(t => !string.IsNullOrWhiteSpace(t.Id) &&
                        !string.Equals(t.Id, DefaultTemplateId, StringComparison.OrdinalIgnoreCase))
            .Select(NormalizeUserTemplate)
            .GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return [DefaultTemplate.Clone(), .. userTemplates];
    }

    public PromptTemplate GetSelectedTemplate(AppConfig config)
    {
        var selectedId = string.IsNullOrWhiteSpace(config.Prompt.SelectedTemplateId)
            ? DefaultTemplateId
            : config.Prompt.SelectedTemplateId;
        return LoadTemplates()
            .FirstOrDefault(t => string.Equals(t.Id, selectedId, StringComparison.OrdinalIgnoreCase))
            ?? DefaultTemplate.Clone();
    }

    public PromptTemplate CreateTemplate(string name, string systemPrompt)
    {
        var now = DateTimeOffset.UtcNow;
        var template = new PromptTemplate
        {
            Id = $"user.{Guid.NewGuid():N}",
            Name = name,
            SystemPrompt = systemPrompt,
            CreatedAt = now,
            UpdatedAt = now,
        };
        return SaveTemplate(template);
    }

    public PromptTemplate CopyTemplate(PromptTemplate source)
    {
        var copyName = source.Name.EndsWith("副本", StringComparison.Ordinal)
            ? source.Name
            : $"{source.Name} 副本";
        return CreateTemplate(copyName, source.SystemPrompt);
    }

    public PromptTemplate SaveTemplate(PromptTemplate template)
    {
        if (template.IsBuiltin ||
            string.Equals(template.Id, DefaultTemplateId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("默认提示词不能修改。");

        var normalized = NormalizeUserTemplate(template);
        Validate(normalized);

        var doc = LoadDocument();
        var existing = doc.Templates.FindIndex(
            t => string.Equals(t.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        normalized.UpdatedAt = DateTimeOffset.UtcNow;
        if (existing >= 0)
        {
            normalized.CreatedAt = doc.Templates[existing].CreatedAt;
            doc.Templates[existing] = normalized;
        }
        else
        {
            if (normalized.CreatedAt == default)
                normalized.CreatedAt = DateTimeOffset.UtcNow;
            doc.Templates.Add(normalized);
        }

        SaveDocument(doc);
        return normalized.Clone();
    }

    public void DeleteTemplate(string id)
    {
        if (string.IsNullOrWhiteSpace(id) ||
            string.Equals(id, DefaultTemplateId, StringComparison.OrdinalIgnoreCase))
            return;

        var doc = LoadDocument();
        doc.Templates.RemoveAll(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        SaveDocument(doc);
    }

    private static PromptTemplate NormalizeUserTemplate(PromptTemplate template)
    {
        return new PromptTemplate
        {
            Id = string.IsNullOrWhiteSpace(template.Id)
                ? $"user.{Guid.NewGuid():N}"
                : template.Id.Trim(),
            Name = template.Name.Trim(),
            SystemPrompt = template.SystemPrompt.Trim(),
            CreatedAt = template.CreatedAt == default ? DateTimeOffset.UtcNow : template.CreatedAt,
            UpdatedAt = template.UpdatedAt == default ? DateTimeOffset.UtcNow : template.UpdatedAt,
            IsBuiltin = false,
        };
    }

    private static void Validate(PromptTemplate template)
    {
        if (string.IsNullOrWhiteSpace(template.Name))
            throw new InvalidOperationException("模板名称不能为空。");
        if (string.IsNullOrWhiteSpace(template.SystemPrompt))
            throw new InvalidOperationException("系统提示词不能为空。");
        if (template.SystemPrompt.Length > MaxPromptLength)
            throw new InvalidOperationException($"系统提示词不能超过 {MaxPromptLength} 个字符。");
    }

    private static PromptTemplateDocument LoadDocument()
    {
        try
        {
            if (!File.Exists(TemplatePath))
                return new PromptTemplateDocument();

            var json = File.ReadAllText(TemplatePath);
            return JsonSerializer.Deserialize<PromptTemplateDocument>(json, JsonOptions)
                ?? new PromptTemplateDocument();
        }
        catch (JsonException)
        {
            TryBackupCorruptedFile();
            return new PromptTemplateDocument();
        }
        catch (IOException)
        {
            return new PromptTemplateDocument();
        }
        catch (UnauthorizedAccessException)
        {
            return new PromptTemplateDocument();
        }
    }

    private static void SaveDocument(PromptTemplateDocument doc)
    {
        Directory.CreateDirectory(AppConfig.DataDir);
        var json = JsonSerializer.Serialize(doc, JsonOptions);
        File.WriteAllText(TemplatePath, json);
    }

    private static void TryBackupCorruptedFile()
    {
        try
        {
            if (File.Exists(TemplatePath))
                File.Copy(TemplatePath, TemplatePath + ".corrupted", overwrite: true);
        }
        catch
        {
            // Keep template loading best-effort; a broken custom template file should not stop screenshots.
        }
    }

    private sealed class PromptTemplateDocument
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("templates")]
        public List<PromptTemplate> Templates { get; set; } = [];
    }
}
