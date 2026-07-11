using AskShot.Client.Services;
using AskShot.Client.Models;
using System.Net;
using System.Security.Cryptography;
using System.Text;

static void AssertEqual(int expected, int actual, string name)
{
    if (expected != actual)
        throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
}

// 150% horizontal scaling and 125% vertical scaling.
AssertEqual(1920, DpiCoordinateMapper.Map(1280, 2560, 3840), "mixed-DPI X");
AssertEqual(900, DpiCoordinateMapper.Map(720, 1440, 1800), "mixed-DPI Y");
AssertEqual(0, DpiCoordinateMapper.Map(0, 2560, 3840), "origin");

var protectedSecret = SecretProtector.Protect("test-api-key");
if (protectedSecret.Contains("test-api-key", StringComparison.Ordinal))
    throw new InvalidOperationException("DPAPI output contains plaintext");
if (!SecretProtector.TryUnprotect(protectedSecret, out var unprotectedSecret)
    || unprotectedSecret != "test-api-key")
    throw new InvalidOperationException("DPAPI round-trip failed");

if (UpdateService.ParseVersionTag("v0.3.1") != new Version(0, 3, 1) ||
    UpdateService.ParseVersionTag("V1.2.3-beta+5") != new Version(1, 2, 3) ||
    !UpdateService.IsWindowsInstallerAsset("AskShot-0.3.1-windows-x64-installer.exe") ||
    UpdateService.IsWindowsInstallerAsset("AskShot-0.3.1-windows-x64.zip"))
    throw new InvalidOperationException("Update version or asset parsing failed");

var installerBytes = Encoding.UTF8.GetBytes("verified installer payload");
var installerHash = Convert.ToHexString(SHA256.HashData(installerBytes)).ToLowerInvariant();
var releaseJson = $$"""
{
  "tag_name": "v9.9.9",
  "assets": [{
    "name": "AskShot-9.9.9-windows-x64-installer.exe",
    "state": "uploaded",
    "browser_download_url": "https://github.com/lqw905/AskShot/releases/download/v9.9.9/AskShot-9.9.9-windows-x64-installer.exe",
    "digest": "sha256:{{installerHash}}",
    "size": {{installerBytes.Length}}
  }]
}
""";
var updateTestDir = Path.Combine(Path.GetTempPath(), $"AskShot-update-test-{Guid.NewGuid():N}");
try
{
    using var updateService = new UpdateService(
        new StubUpdateHandler(releaseJson, installerBytes), updateTestDir);
    var check = await updateService.CheckForUpdateAsync();
    if (!check.IsUpdateAvailable || check.LatestRelease.Version != new Version(9, 9, 9))
        throw new InvalidOperationException("Update availability check failed");
    var downloaded = await updateService.DownloadInstallerAsync(check.LatestRelease);
    if (!File.ReadAllBytes(downloaded).SequenceEqual(installerBytes))
        throw new InvalidOperationException("Verified update download failed");
}
finally
{
    if (Directory.Exists(updateTestDir))
        Directory.Delete(updateTestDir, true);
}

Console.WriteLine("AskShot.Client smoke tests passed.");

sealed class StubUpdateHandler(string releaseJson, byte[] installerBytes) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpContent content = request.RequestUri?.Host == "api.github.com"
            ? new StringContent(releaseJson, Encoding.UTF8, "application/json")
            : new ByteArrayContent(installerBytes);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content,
            RequestMessage = request,
        });
    }
}
