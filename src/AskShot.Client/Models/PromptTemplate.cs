using System.Text.Json.Serialization;

namespace AskShot.Client.Models;

public class PromptTemplate
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("system_prompt")]
    public string SystemPrompt { get; set; } = "";

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public bool IsBuiltin { get; set; }

    public PromptTemplate Clone() => new()
    {
        Id = Id,
        Name = Name,
        SystemPrompt = SystemPrompt,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        IsBuiltin = IsBuiltin,
    };
}
