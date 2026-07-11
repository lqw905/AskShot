using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace AskShot.Client.Services;

public sealed class UpdateService : IDisposable
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/lqw905/AskShot/releases/latest";

    private readonly HttpClient _http;
    private readonly string _updateDirectory;

    public UpdateService(HttpMessageHandler? handler = null, string? updateDirectory = null)
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _updateDirectory = updateDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AskShot", "updates");
        _http.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("AskShot-Updater", CurrentVersion.ToString(3)));
        _http.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(LatestReleaseUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<GitHubRelease>(
            cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("GitHub 返回了空的版本信息。");

        var latestVersion = ParseVersionTag(release.TagName);
        var asset = release.Assets.FirstOrDefault(item =>
            string.Equals(item.State, "uploaded", StringComparison.OrdinalIgnoreCase) &&
            IsWindowsInstallerAsset(item.Name))
            ?? throw new InvalidOperationException("最新版本中没有找到 Windows 安装包。");

        if (!Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("安装包下载地址无效。");

        var update = new UpdateRelease(
            release.TagName,
            latestVersion,
            asset.Name,
            downloadUri,
            asset.Digest ?? "",
            asset.Size);
        return new UpdateCheckResult(CurrentVersion, update, latestVersion > CurrentVersion);
    }

    public async Task<string> DownloadInstallerAsync(
        UpdateRelease release,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!release.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("GitHub 未提供安装包 SHA-256，已停止下载。");

        Directory.CreateDirectory(_updateDirectory);

        var targetPath = Path.Combine(_updateDirectory, Path.GetFileName(release.AssetName));
        var partialPath = targetPath + ".download";
        File.Delete(partialPath);

        try
        {
            using var response = await _http.GetAsync(
                release.DownloadUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destination = new FileStream(
                partialPath, FileMode.Create, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    downloaded += read;
                    if (release.Size > 0)
                        progress?.Report((int)Math.Clamp(downloaded * 100 / release.Size, 0, 100));
                }
            }

            var actualSize = new FileInfo(partialPath).Length;
            if (release.Size > 0 && actualSize != release.Size)
                throw new InvalidDataException(
                    $"安装包大小不一致：应为 {release.Size} 字节，实际为 {actualSize} 字节。");

            string actualHash;
            await using (var file = File.OpenRead(partialPath))
            {
                actualHash = Convert.ToHexString(
                    await SHA256.HashDataAsync(file, cancellationToken));
            }
            var expectedHash = release.Digest["sha256:".Length..];
            if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包 SHA-256 校验失败，文件已删除。");

            File.Move(partialPath, targetPath, true);
            progress?.Report(100);
            return targetPath;
        }
        catch
        {
            File.Delete(partialPath);
            throw;
        }
    }

    public static Version ParseVersionTag(string tagName)
    {
        var normalized = (tagName ?? "").Trim().TrimStart('v', 'V');
        var suffixIndex = normalized.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
            normalized = normalized[..suffixIndex];
        if (!Version.TryParse(normalized, out var version))
            throw new InvalidDataException($"无法识别版本号：{tagName}");
        return version;
    }

    public static bool IsWindowsInstallerAsset(string fileName) =>
        fileName.StartsWith("AskShot-", StringComparison.OrdinalIgnoreCase) &&
        fileName.EndsWith("-windows-x64-installer.exe", StringComparison.OrdinalIgnoreCase);

    public void Dispose() => _http.Dispose();

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";

        [JsonPropertyName("assets")]
        public List<GitHubAsset> Assets { get; set; } = [];
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("state")]
        public string State { get; set; } = "";

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = "";

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }
}

public sealed record UpdateRelease(
    string TagName,
    Version Version,
    string AssetName,
    Uri DownloadUri,
    string Digest,
    long Size);

public sealed record UpdateCheckResult(
    Version CurrentVersion,
    UpdateRelease LatestRelease,
    bool IsUpdateAvailable);
