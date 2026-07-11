using AskShot.Client.Services;
using AskShot.Client.Models;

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

Console.WriteLine("AskShot.Client smoke tests passed.");
