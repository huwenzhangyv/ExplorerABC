using System.Text;

namespace ExplorerABC;

/// <summary>Append-only diagnostic log under %LOCALAPPDATA%\ExplorerABC\logs\explorerabc.log.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExplorerABC", "logs");

    public static string FilePath { get; } = Path.Combine(Dir, "explorerabc.log");

    private static readonly string DiagPath = Path.Combine(Path.GetTempPath(), "ExplorerABC-diag.log");

    /// <summary>Best-effort diagnostic sink for environments where the main log cannot be written.</summary>
    public static void Diag(string message)
    {
        try
        {
            File.AppendAllText(DiagPath,
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}");

    public static void StartSession()
    {
        Diag($"session start pid={Environment.ProcessId} exe='{Environment.ProcessPath}' localAppData='{Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}' dir='{Dir}' temp='{Path.GetTempPath()}'");
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(FilePath))
                {
                    var info = new FileInfo(FilePath);
                    if (info.Length > 1_500_000)
                    {
                        byte[] tail;
                        using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            long keep = Math.Min(info.Length, 300_000);
                            fs.Seek(-keep, SeekOrigin.End);
                            tail = new byte[keep];
                            int read = 0;
                            while (read < tail.Length)
                            {
                                int n = fs.Read(tail, read, tail.Length - read);
                                if (n <= 0) break;
                                read += n;
                            }
                        }
                        File.WriteAllBytes(FilePath, tail);
                    }
                }
                File.AppendAllText(FilePath,
                    $"{Environment.NewLine}===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} session start (pid {Environment.ProcessId}) ====={Environment.NewLine}",
                    new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            // logging must never take the app down
            Diag($"StartSession failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}",
                    new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            // ignore, but leave a trail for diagnostics
            Diag($"Write failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
