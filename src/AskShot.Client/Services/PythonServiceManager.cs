using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using AskShot.Client.Models;

namespace AskShot.Client.Services;

/// <summary>
/// Manages the Python inference service as a child process.
/// Starts, monitors, and auto-restarts the Python FastAPI service.
/// </summary>
public class PythonServiceManager : IDisposable
{
    private Process? _process;
    private readonly string _pythonExe;
    private readonly string _serviceDir;
    private readonly string _dataDir;
    private readonly string _logDir;
    private readonly string _serviceToken;
    private readonly string _instanceId;
    private readonly string? _serviceExe;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private const int Port = AppConfig.ServicePort;
    private const int MaxRestartAttempts = 3;
    private int _restartCount;
    private int _resourcesDisposed;
    private bool _disposed;

    public PythonServiceManager(
        string pythonExe,
        string serviceDir,
        string dataDir,
        string logDir,
        string serviceToken,
        string instanceId,
        string? serviceExe = null)
    {
        _pythonExe = pythonExe;
        _serviceDir = serviceDir;
        _dataDir = dataDir;
        _logDir = logDir;
        _serviceToken = serviceToken;
        _instanceId = instanceId;
        _serviceExe = serviceExe;
        _http = new HttpClient
        {
            BaseAddress = new Uri($"http://127.0.0.1:{Port}"),
            Timeout = TimeSpan.FromSeconds(2),
        };
        _http.DefaultRequestHeaders.Add("X-AskShot-Token", serviceToken);
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _startGate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (await IsHealthy(ct))
            {
                Console.WriteLine("[AskShot] Python service already running.");
                return;
            }

            Directory.CreateDirectory(_dataDir);
            Directory.CreateDirectory(_logDir);

            var useBundledService = !string.IsNullOrWhiteSpace(_serviceExe);
            ObjectDisposedException.ThrowIf(_disposed, this);
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = useBundledService ? _serviceExe! : _pythonExe,
                    Arguments = useBundledService ? "" : "main.py",
                    WorkingDirectory = useBundledService
                        ? Path.GetDirectoryName(_serviceExe!)!
                        : _serviceDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
                EnableRaisingEvents = false,
            };
            process.StartInfo.Environment["ASKSHOT_DATA_DIR"] = _dataDir;
            process.StartInfo.Environment["ASKSHOT_PORT"] = Port.ToString();
            process.StartInfo.Environment["ASKSHOT_SERVICE_TOKEN"] = _serviceToken;
            process.StartInfo.Environment["ASKSHOT_INSTANCE_ID"] = _instanceId;
            // 从用户配置读取历史保留天数，默认 30 天
            var config = AppConfig.Load();
            process.StartInfo.Environment["ASKSHOT_RETENTION_DAYS"] =
                config.Data.HistoryRetentionDays.ToString();

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) Console.WriteLine($"[Python] {e.Data}");
                if (e.Data != null) WriteServiceLog("python-service.log", e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) Console.WriteLine($"[Python:err] {e.Data}");
                if (e.Data != null) WriteServiceLog("python-service.err.log", e.Data);
            };

            _process = process;
            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                Console.WriteLine($"[AskShot] Started Python service (PID: {process.Id})");

                // Wait for health check before enabling automatic restarts. Startup
                // failures belong to this StartAsync call and must not race it.
                await WaitForReady(process, TimeSpan.FromSeconds(30), ct);
                process.Exited += OnProcessExited;
                process.EnableRaisingEvents = true;
                Console.WriteLine("[AskShot] Python service is healthy.");
                _ = ResetRestartCountAfterStableRun(process, _lifetimeCts.Token);
            }
            catch
            {
                try
                {
                    process.Exited -= OnProcessExited;
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) { }
                process.Dispose();
                if (ReferenceEquals(_process, process)) _process = null;
                throw;
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task<bool> IsHealthy(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync("/health", ct);
            if (!resp.IsSuccessStatusCode) return false;
            var health = await resp.Content.ReadFromJsonAsync<ServiceHealth>(cancellationToken: ct);
            return health?.Status == "ok"
                && health.Service == "askshot"
                && health.InstanceId == _instanceId;
        }
        catch
        {
            return false;
        }
    }

    private async Task WaitForReady(Process process, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException();
            if (process.HasExited)
                throw new InvalidOperationException(
                    $"Python service exited during startup with code {process.ExitCode}.");
            if (await IsHealthy(ct)) return;
            await Task.Delay(500, ct);
        }
        throw new TimeoutException("Python service failed to start within timeout.");
    }

    private async void OnProcessExited(object? sender, EventArgs e)
    {
        var exitedProcess = sender as Process;
        if (exitedProcess != null)
        {
            exitedProcess.Exited -= OnProcessExited;
            if (ReferenceEquals(_process, exitedProcess)) _process = null;
            exitedProcess.Dispose();
        }
        if (_disposed) return;

        try
        {
            _restartCount++;
            Console.WriteLine($"[AskShot] Python process exited (attempt {_restartCount}/{MaxRestartAttempts})");

            if (_restartCount <= MaxRestartAttempts)
            {
                // Exponential backoff: 2s, 4s, 8s
                var delay = TimeSpan.FromSeconds(Math.Pow(2, _restartCount));
                Console.WriteLine($"[AskShot] Restarting in {delay.TotalSeconds}s...");
                await Task.Delay(delay, _lifetimeCts.Token);
                await StartAsync(_lifetimeCts.Token);
            }
            else
            {
                Console.WriteLine("[AskShot] Max restart attempts reached. Service stopped.");
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
        }
        catch (Exception ex)
        {
            WriteServiceLog("python-service.err.log",
                $"[FATAL] OnProcessExited crash: {ex}");
            Console.WriteLine($"[AskShot] Python restart failed: {ex.Message}");
        }
    }

    private async Task ResetRestartCountAfterStableRun(Process process, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
            if (ReferenceEquals(_process, process) && !process.HasExited)
                _restartCount = 0;
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Stop()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetimeCts.Cancel();
        var process = _process;
        _process = null;
        if (process != null)
        {
            process.Exited -= OnProcessExited;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException) { }
            finally
            {
                process.Dispose();
            }
            Console.WriteLine("[AskShot] Python service stopped.");
        }
        _ = DisposeResourcesWhenIdle();
    }

    private async Task DisposeResourcesWhenIdle()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0) return;
        try
        {
            await _startGate.WaitAsync();
            _http.Dispose();
            _lifetimeCts.Dispose();
        }
        finally
        {
            _startGate.Release();
            _startGate.Dispose();
        }
    }

    public void Dispose() => Stop();

    private void WriteServiceLog(string fileName, string line)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(_logDir, fileName),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch
        {
            // Logging must not affect service lifetime.
        }
    }
}
