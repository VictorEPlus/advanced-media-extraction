using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MediaWorkbench.Avalonia;

/// <summary>
/// When something goes wrong that nothing else catches, what failed, what the app was busy with and how much memory was left are
/// added to crash.log in the data folder, so an app that closed by itself leaves a trail. A marker file exists while the app runs;
/// finding it at the next start means the last session ended without closing normally, even when the failure was below .NET (in
/// the graphics driver or VLC) and nothing could be written.
/// </summary>
internal static class CrashLog
{
    private const string FileName = "crash.log";
    private const string RunningMarker = "running.txt";
    private const long MaximumBytes = 2 * 1024 * 1024;

    /// <summary>Set once the data folder is known.</summary>
    public static string? DataDirectory { get; set; }

    /// <summary>What the app is busy with (exports running, the open file), asked for at the moment of writing.</summary>
    public static Func<string>? Activity { get; set; }

    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>Failures on other threads: written down; .NET still closes the app after one of those.</summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Write("Unhandled error on a background thread", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()), args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Write("Unobserved background task", args.Exception, fatal: false);
            args.SetObserved();
        };
    }

    public static void Write(string where, Exception exception, bool fatal)
    {
        if (DataDirectory is not { } directory) return;
        try
        {
            var text = new StringBuilder();
            text.AppendLine($"==== {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {where}  ({(fatal ? "the app closed" : "the app kept running")})");
            text.AppendLine(Memory());
            string? busy = null;
            try { busy = Activity?.Invoke(); }
            catch (Exception) { }
            if (!string.IsNullOrWhiteSpace(busy)) text.AppendLine("Busy with: " + busy);
            text.AppendLine(exception.ToString());
            text.AppendLine();
            var path = PathIn(directory);
            Directory.CreateDirectory(directory);
            if (File.Exists(path) && new FileInfo(path).Length > MaximumBytes)
                File.Move(path, path + ".old", overwrite: true);
            File.AppendAllText(path, text.ToString());
        }
        // Writing the log must never become a second failure.
        catch (Exception) { }
    }

    /// <summary>
    /// Marks the session as running. When the last one did not close normally (its marker is still there and the app that wrote it
    /// is no longer running; a second copy of the app open at the same time is not a crash), returns when that session started.
    /// </summary>
    public static DateTimeOffset? BeginSession(string dataDirectory)
    {
        var marker = Path.Combine(dataDirectory, RunningMarker);
        DateTimeOffset? crashed = null;
        try
        {
            if (File.Exists(marker))
            {
                var lines = File.ReadAllLines(marker);
                var stillRunning = lines.Length > 0 && int.TryParse(lines[0], out var id) && IsThisAppRunning(id);
                if (!stillRunning)
                    crashed = lines.Length > 1 && DateTimeOffset.TryParse(lines[1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var started)
                        ? started : File.GetLastWriteTime(marker);
            }
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllLines(marker, [Environment.ProcessId.ToString(), DateTimeOffset.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture)]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        return crashed;
    }

    /// <summary>A normal close: the marker goes.</summary>
    public static void EndSession(string dataDirectory)
    {
        try
        {
            var marker = Path.Combine(dataDirectory, RunningMarker);
            if (File.Exists(marker) && File.ReadAllLines(marker) is [var id, ..] && id == Environment.ProcessId.ToString())
                File.Delete(marker);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>When crash.log was last written to, if it exists.</summary>
    public static DateTime? LastWritten(string dataDirectory) => File.Exists(PathIn(dataDirectory)) ? File.GetLastWriteTime(PathIn(dataDirectory)) : null;

    private static bool IsThisAppRunning(int processId)
    {
        if (processId == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && string.Equals(process.ProcessName, Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>The app's own memory and the computer's: running out is the usual reason for failures while AI tools are working.</summary>
    internal static string Memory()
    {
        var text = new StringBuilder();
        try
        {
            using var self = Process.GetCurrentProcess();
            text.Append($"App memory: {self.PrivateMemorySize64 / 1048576:N0} MB private, {self.WorkingSet64 / 1048576:N0} MB in use, {GC.GetTotalMemory(false) / 1048576:N0} MB managed.");
        }
        catch (Exception) { text.Append("App memory: unknown."); }
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref status))
                text.Append($" Computer: {status.AvailablePhysical / 1048576:N0} of {status.TotalPhysical / 1048576:N0} MB free ({status.MemoryLoad}% used), "
                    + $"{status.AvailablePageFile / 1048576:N0} of {status.TotalPageFile / 1048576:N0} MB committable left.");
        }
        return text.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
