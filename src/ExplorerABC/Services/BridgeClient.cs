using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExplorerABC;

public sealed class BridgeItem
{
    [JsonPropertyName("n")] public string N { get; set; } = string.Empty;
    [JsonPropertyName("f")] public bool F { get; set; }
}

public sealed class BridgeRect
{
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("w")] public double W { get; set; }
    [JsonPropertyName("h")] public double H { get; set; }
}

public sealed class BridgeRow
{
    [JsonPropertyName("n")] public string N { get; set; } = string.Empty;
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("w")] public double W { get; set; }
    [JsonPropertyName("h")] public double H { get; set; }
}

public sealed class BridgeScrollInfo
{
    [JsonPropertyName("pct")] public double Pct { get; set; }
    [JsonPropertyName("view")] public double View { get; set; }
    [JsonPropertyName("scrollable")] public bool Scrollable { get; set; }
}

/// <summary>One Details-view column header as reported by UIA (<c>UIColumnHeader</c>).</summary>
public sealed class BridgeColumn
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    /// <summary>Property key, e.g. <c>System.ItemNameDisplay</c>; stable across UI languages.</summary>
    [JsonPropertyName("aid")] public string Aid { get; set; } = string.Empty;
    /// <summary>Empty unless this is the sorted column; then "已排序(升序)" / "已排序(降序)".</summary>
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
}

public sealed class BridgeState
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("hwnd")] public long Hwnd { get; set; }
    [JsonPropertyName("tab")] public int Tab { get; set; }
    [JsonPropertyName("tabCount")] public int TabCount { get; set; }
    [JsonPropertyName("tabNames")] public List<string> TabNames { get; set; } = new();
    [JsonPropertyName("loc")] public string Loc { get; set; } = string.Empty;
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("isFs")] public bool IsFs { get; set; }
    [JsonPropertyName("comItems")] public List<BridgeItem> ComItems { get; set; } = new();
    [JsonPropertyName("uiaOk")] public bool UiaOk { get; set; }
    /// <summary>Shell <c>Document.CurrentViewMode</c>: 4 = Details, 6 = Tiles, 8 = Content, 1 = icons, 2 = small icons, 3 = List; -1 unknown.</summary>
    [JsonPropertyName("viewMode")] public int ViewMode { get; set; } = -1;
    /// <summary>True only when the active view is Details with column headers (4 <c>UIColumnHeader</c> children).</summary>
    [JsonPropertyName("details")] public bool Details { get; set; }
    /// <summary>Column headers scoped to the active list; empty for non-Details views.</summary>
    [JsonPropertyName("columns")] public List<BridgeColumn> Columns { get; set; } = new();
    /// <summary>AutomationId of the sorted column (empty when no header reports a sort status).</summary>
    [JsonPropertyName("sortColumn")] public string SortColumn { get; set; } = string.Empty;
    [JsonPropertyName("sortStatus")] public string SortStatus { get; set; } = string.Empty;
    /// <summary>"asc" / "desc" parsed from <see cref="SortStatus"/>; empty when unknown.</summary>
    [JsonPropertyName("sortDir")] public string SortDir { get; set; } = string.Empty;
    [JsonPropertyName("pane")] public string Pane { get; set; } = string.Empty;
    [JsonPropertyName("list")] public BridgeRect? List { get; set; }
    [JsonPropertyName("header")] public BridgeRect? Header { get; set; }
    [JsonPropertyName("rows")] public List<BridgeRow> Rows { get; set; } = new();
    [JsonPropertyName("scroll")] public BridgeScrollInfo? Scroll { get; set; }
    [JsonPropertyName("selection")] public List<string> Selection { get; set; } = new();
}

public sealed class BridgeViewResult
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("viewNames")] public List<string> ViewNames { get; set; } = new();
    [JsonPropertyName("truncated")] public bool Truncated { get; set; }
    [JsonPropertyName("fallback")] public bool Fallback { get; set; }
    [JsonPropertyName("pane")] public string Pane { get; set; } = string.Empty;
    /// <summary>Tab index / folder path the view was actually read from (context echo for state↔view pairing).</summary>
    [JsonPropertyName("tab")] public int Tab { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("tabName")] public string? TabName { get; set; }
}

public sealed class BridgeScrollResult
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("pct")] public double? Pct { get; set; }
    [JsonPropertyName("selection")] public List<string>? Selection { get; set; }
    /// <summary>True/false when selection was requested; null when the command only scrolled.</summary>
    [JsonPropertyName("selectOk")] public bool? SelectOk { get; set; }
    [JsonPropertyName("selectError")] public string? SelectError { get; set; }
}

public sealed class BridgeException : Exception
{
    public BridgeException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Owns the long-lived Windows PowerShell helper that talks to Explorer (Shell COM + UI Automation).
/// The helper is shipped as an embedded resource, extracted to %LOCALAPPDATA%, and driven over
/// stdin/stdout with one JSON request per line.
/// </summary>
public sealed class BridgeClient : IAsyncDisposable
{
    private const string ResourceName = "ExplorerABC.Bridge.ExplorerBridge.ps1";
    private const string ScriptFileName = "ExplorerBridge.ps1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StringBuilder _stderrTail = new();
    private readonly object _stderrGate = new();
    private Process? _process;
    private int _nextId;
    private bool _disposed;

    public string ScriptPath { get; }
    public string BridgeDirectory { get; }

    public BridgeClient()
    {
        BridgeDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExplorerABC", "bridge");
        ScriptPath = Path.Combine(BridgeDirectory, ScriptFileName);
    }

    private static string PowerShellPath
    {
        get
        {
            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string p = Path.Combine(windir, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            return File.Exists(p) ? p : "powershell.exe";
        }
    }

    public void ExtractScript()
    {
        try
        {
            Directory.CreateDirectory(BridgeDirectory);
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
            if (stream == null)
            {
                Log.Error($"Embedded bridge resource not found: {ResourceName}");
                return;
            }
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            byte[] embedded = ms.ToArray();

            if (File.Exists(ScriptPath))
            {
                byte[] existing = File.ReadAllBytes(ScriptPath);
                if (existing.AsSpan().SequenceEqual(embedded)) return;
            }
            // UTF-8 with BOM: Windows PowerShell 5.1 reads BOM-less files as ANSI and would
            // mangle the Chinese strings and any non-ASCII characters in the script.
            byte[] withBom = new byte[embedded.Length + 3];
            withBom[0] = 0xEF; withBom[1] = 0xBB; withBom[2] = 0xBF;
            Buffer.BlockCopy(embedded, 0, withBom, 3, embedded.Length);
            File.WriteAllBytes(ScriptPath, withBom);
            Log.Info($"bridge script extracted ({embedded.Length} bytes)");
        }
        catch (Exception ex)
        {
            Log.Error("bridge script extraction failed", ex);
        }
    }

    private void EnsureProcess()
    {
        if (_process is { HasExited: false }) return;
        CleanupProcess();

        ExtractScript();
        if (!File.Exists(ScriptPath)) throw new BridgeException("Bridge script is missing");

        var psi = new ProcessStartInfo
        {
            FileName = PowerShellPath,
            Arguments = $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -STA -File \"{ScriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = BridgeDirectory,
        };
        psi.Environment["EXPLORERABC_BRIDGE"] = "1";

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.ErrorDataReceived += (_, e) => OnStderr(e.Data);
        proc.Exited += (_, _) => Log.Warn("bridge process exited");
        proc.Start();
        proc.BeginErrorReadLine();
        _process = proc;
        Log.Info($"bridge started pid={proc.Id}");
    }

    private void OnStderr(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_stderrGate)
        {
            _stderrTail.AppendLine(line);
            if (_stderrTail.Length > 6000) _stderrTail.Remove(0, _stderrTail.Length - 4000);
        }
        if (line.Contains("dpi-awareness", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("exception", StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"bridge stderr: {line}");
        }
    }

    private void CleanupProcess()
    {
        var proc = _process;
        _process = null;
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
            }
        }
        catch { }
        try { proc.Dispose(); } catch { }
    }

    private async Task<T> SendAsync<T>(object request, TimeSpan timeout, CancellationToken ct) where T : class
    {
        if (_disposed) throw new ObjectDisposedException(nameof(BridgeClient));
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // One retry: a dead helper (e.g. killed by Explorer restart) is restarted once.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return await SendOnceAsync<T>(request, timeout, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt == 0 && !ct.IsCancellationRequested)
                {
                    Log.Warn($"bridge call failed ({ex.GetType().Name}: {ex.Message}); restarting helper and retrying");
                    CleanupProcess();
                }
            }
            throw new BridgeException("Bridge call failed after retry");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T> SendOnceAsync<T>(object request, TimeSpan timeout, CancellationToken ct) where T : class
    {
        EnsureProcess();
        var proc = _process ?? throw new BridgeException("Bridge process is not running");
        int id = Interlocked.Increment(ref _nextId);
        string line = JsonSerializer.Serialize(request, JsonOptions);

        try
        {
            await proc.StandardInput.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            string? response = await proc.StandardOutput.ReadLineAsync().WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (response == null)
            {
                string err = StderrTail();
                throw new BridgeException($"bridge closed stdout (stderr: {err})");
            }
            var parsed = JsonSerializer.Deserialize<T>(response, JsonOptions)
                         ?? throw new BridgeException("bridge returned empty JSON");
            return parsed;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            string err = StderrTail();
            CleanupProcess();
            throw new BridgeException($"bridge call timed out after {timeout.TotalSeconds:0.#}s (stderr: {err})");
        }
        catch (IOException ex)
        {
            CleanupProcess();
            throw new BridgeException($"bridge pipe failed: {ex.Message} (stderr: {StderrTail()})", ex);
        }
    }

    private string StderrTail()
    {
        lock (_stderrGate)
        {
            return _stderrTail.ToString().Trim();
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public async Task PingAsync(CancellationToken ct = default)
    {
        var r = await SendAsync<Dictionary<string, JsonElement>>(
            new { cmd = "ping", id = 0 }, TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
        bool ok = r.TryGetValue("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        if (!ok) throw new BridgeException("bridge ping failed");
    }

    public Task<BridgeState> StateAsync(long hwnd, CancellationToken ct = default) =>
        SendAsync<BridgeState>(new { cmd = "state", hwnd, id = 0 }, TimeSpan.FromSeconds(12), ct);

    public Task<BridgeViewResult> ViewAsync(long hwnd, int expectTab, string? expectPath, CancellationToken ct = default) =>
        SendAsync<BridgeViewResult>(new { cmd = "view", hwnd, expectTab, expectPath = expectPath ?? string.Empty, id = 0 },
            TimeSpan.FromSeconds(12), ct);

    /// <summary>
    /// Scroll the active list to <paramref name="pct"/> and, when <paramref name="select"/> is true,
    /// select the row at <paramref name="selectIndex"/> (matched by name) with UIA
    /// SelectionItemPattern in the same helper round-trip. Selection replaces the current selection.
    /// </summary>
    public Task<BridgeScrollResult> ScrollAsync(
        long hwnd, double pct, bool select, int selectIndex, string selectName, CancellationToken ct = default) =>
        SendAsync<BridgeScrollResult>(new
        {
            cmd = "scroll",
            hwnd,
            pct = Math.Round(pct, 3),
            select,
            selectIndex,
            selectName = selectName ?? string.Empty,
            id = 0,
        }, TimeSpan.FromSeconds(6), ct);

    public async Task QuitAsync()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                await _gate.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                try
                {
                    await _process.StandardInput.WriteLineAsync("{\"cmd\":\"quit\",\"id\":0}").ConfigureAwait(false);
                    await _process.StandardInput.FlushAsync().ConfigureAwait(false);
                    await Task.Delay(120).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
        catch
        {
            // best effort
        }
        finally
        {
            CleanupProcess();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await QuitAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}
