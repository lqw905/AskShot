using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AskShot.Client.Models;

/// <summary>
/// Application configuration, persisted to appsettings.json.
/// </summary>
public class AppConfig
{
    public LlmConfig Llm { get; set; } = new();
    public HotkeyConfig Hotkeys { get; set; } = new();
    public DataConfig Data { get; set; } = new();
    public PromptConfig Prompt { get; set; } = new();

    public static string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AskShot");

    public static string DataDir { get; } = Path.Combine(AppDataDir, "data");
    public static string LogsDir { get; } = Path.Combine(AppDataDir, "logs");

    /// <summary>Python 服务端口。</summary>
    public const int ServicePort = 8900;

    private static readonly string ConfigPath = Path.Combine(AppDataDir, "appsettings.json");
    private static readonly string LegacyConfigPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public static AppConfig Load()
    {
        try { Directory.CreateDirectory(AppDataDir); } catch { }
        try { Directory.CreateDirectory(DataDir); } catch { }
        try { Directory.CreateDirectory(LogsDir); } catch { }

        var path = File.Exists(ConfigPath) ? ConfigPath : LegacyConfigPath;
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                var config = JsonSerializer.Deserialize<AppConfig>(
                    json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AppConfig();

                ApplyLegacyLlmFields(config, json);
                config.Llm.LoadProtectedApiKey();
                if (ContainsPlaintextApiKey(json))
                    config.Save();
                if (path == LegacyConfigPath)
                    config.Save();
                return config;
            }
            catch (Exception ex)
            {
                // 配置文件损坏：备份坏文件，返回默认配置
                var backupPath = path + ".corrupted";
                try { File.Copy(path, backupPath, overwrite: true); } catch { }
                try { File.Delete(path); } catch { }
                System.Diagnostics.Trace.WriteLine(
                    $"[AskShot] 配置文件损坏，已备份至 {backupPath}: {ex.Message}");
                return new AppConfig();
            }
        }
        return new AppConfig();
    }

    public void Save()
    {
        Llm.ProtectApiKey();
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

        // 优先写 AppData。若被拒绝，回退到可执行目录
        try
        {
            Directory.CreateDirectory(AppDataDir);
            File.WriteAllText(ConfigPath, json);
            return;
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        // 回退：写到可执行目录下的 appsettings.json
        try
        {
            File.WriteAllText(LegacyConfigPath, json);
        }
        catch
        {
            // 最终回退：写到临时目录
            var fallback = Path.Combine(Path.GetTempPath(), "AskShot", "appsettings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            File.WriteAllText(fallback, json);
        }
    }

    private static void ApplyLegacyLlmFields(AppConfig config, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Llm", out var llm)) return;

            config.Llm.Endpoint = GetString(llm, "Endpoint", "endpoint") ?? config.Llm.Endpoint;
            config.Llm.ApiKey = GetString(llm, "ApiKey", "api_key") ?? config.Llm.ApiKey;
            config.Llm.Model = GetString(llm, "Model", "model") ?? config.Llm.Model;
            config.Llm.Temperature = GetSingle(llm, "Temperature", "temperature") ?? config.Llm.Temperature;
            config.Llm.MaxTokens = GetInt32(llm, "MaxTokens", "max_tokens") ?? config.Llm.MaxTokens;
        }
        catch
        {
            // If migration parsing fails, keep the normally deserialized config.
        }
    }

    private static bool ContainsPlaintextApiKey(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Llm", out var llm)) return false;
            return GetString(llm, "ApiKey", "api_key") is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string? GetString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
        return null;
    }

    private static float? GetSingle(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var value) && value.TryGetSingle(out var result))
                return result;
        return null;
    }

    private static int? GetInt32(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var value) && value.TryGetInt32(out var result))
                return result;
        return null;
    }
}

public class LlmConfig
{
    public string Endpoint { get; set; } = "";  // 空 = Mock 模式
    [JsonIgnore]
    public string ApiKey { get; set; } = "";
    public string ApiKeyProtected { get; set; } = "";
    public string Model { get; set; } = "qwen3-vl-flash";
    public float Temperature { get; set; } = 0.7f;
    public int MaxTokens { get; set; } = 2048;

    internal void LoadProtectedApiKey()
    {
        if (string.IsNullOrWhiteSpace(ApiKeyProtected)) return;
        if (SecretProtector.TryUnprotect(ApiKeyProtected, out var value))
            ApiKey = value;
        else
            ApiKey = "";
    }

    internal void ProtectApiKey()
    {
        ApiKeyProtected = string.IsNullOrEmpty(ApiKey)
            ? ""
            : SecretProtector.Protect(ApiKey);
    }
}

internal static class SecretProtector
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob input, string? description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref DataBlob input, IntPtr description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    public static string Protect(string value) => Transform(value, protect: true);

    public static bool TryUnprotect(string protectedValue, out string value)
    {
        try
        {
            value = Transform(protectedValue, protect: false);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            value = "";
            return false;
        }
    }

    private static string Transform(string value, bool protect)
    {
        var bytes = protect ? Encoding.UTF8.GetBytes(value) : Convert.FromBase64String(value);
        var input = new DataBlob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        DataBlob output = default;
        try
        {
            Marshal.Copy(bytes, 0, input.Data, bytes.Length);
            var ok = protect
                ? CryptProtectData(ref input, "AskShot API Key", IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, 0, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, 0, out output);
            if (!ok)
                throw new CryptographicException(Marshal.GetLastWin32Error());

            var transformed = new byte[output.Size];
            Marshal.Copy(output.Data, transformed, 0, transformed.Length);
            return protect
                ? Convert.ToBase64String(transformed)
                : Encoding.UTF8.GetString(transformed);
        }
        finally
        {
            Marshal.FreeHGlobal(input.Data);
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }
}

public class HotkeyConfig
{
    public string CaptureAndAnalyze { get; set; } = "Ctrl+Shift+A";
}

public class DataConfig
{
    public bool SaveScreenshots { get; set; } = false;
    public string ScreenshotPath { get; set; } = "";
    public int HistoryRetentionDays { get; set; } = 30;
}

public class PromptConfig
{
    public string SelectedTemplateId { get; set; } = PromptTemplateStoreDefaults.DefaultTemplateId;
}

internal static class PromptTemplateStoreDefaults
{
    public const string DefaultTemplateId = "builtin.default";
}
