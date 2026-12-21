using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace CodexQuotaWidget;

// Only the Store desktop backend is in scope. A process named codex.exe can
// also be a CLI, an unrelated app-server, a remote bridge or LiQuota's reader.
internal static class LocalWorkers
{
    private static readonly string Owner = WindowsIdentity.GetCurrent().User!.Value;
    private static readonly string Store = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + @"\";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgvW(string command, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint ptr);

    internal static bool IsLocalWork(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return false;
        var ptr = CommandLineToArgvW(cmd, out int count);
        if (ptr == 0) return false;
        try
        {
            string Arg(int i) => Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr, i * IntPtr.Size)) ?? "";
            int index = 1;
            while (index + 1 < count && Arg(index) is "-c" or "--config") index += 2;
            return index + 1 < count && Arg(index) == "app-server" &&
                   Arg(index + 1) == "--analytics-default-enabled";
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    internal static bool IsDesktopPair(string worker, string? host)
    {
        if (!worker.StartsWith(Store, StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(worker[Store.Length..],
                @"^OpenAI\.Codex_[\d.]+_(?:x64|arm64|x86)__2p2nqsd0c76g0\\app\\resources\\codex\.exe$",
                RegexOptions.IgnoreCase)) return false;

        var app = Path.GetDirectoryName(Path.GetDirectoryName(worker))!;
        return string.Equals(host, Path.Combine(app, "ChatGPT.exe"), StringComparison.OrdinalIgnoreCase);
    }

    internal static int Scan(CancellationToken token, bool preview)
    {
        int count = 0;
        using var search = new ManagementObjectSearcher("SELECT * FROM Win32_Process WHERE Name='codex.exe'");
        using var result = search.Get();
        foreach (ManagementObject entry in result)
            using (entry)
            {
                if (token.IsCancellationRequested) break;
                int id = Convert.ToInt32(entry["ProcessId"]);
                int parent = Convert.ToInt32(entry["ParentProcessId"]);
                if (parent == Environment.ProcessId || entry["ExecutablePath"] is not string path ||
                    entry["CommandLine"] is not string cmd || !IsLocalWork(cmd)) continue;
                try
                {
                    using var p = Process.GetProcessById(id);
                    using var host = Process.GetProcessById(parent);
                    _ = p.Handle;
                    using var owner = entry.InvokeMethod("GetOwnerSid", null, null);
                    if (Convert.ToUInt32(owner["ReturnValue"]) != 0 || owner["Sid"] as string != Owner ||
                        p.HasExited || host.HasExited || host.StartTime > p.StartTime ||
                        !string.Equals(p.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase) ||
                        !IsDesktopPair(path, host.MainModule?.FileName)) continue;

                    // Recheck creation time against the WMI snapshot to avoid PID reuse.
                    var created = ManagementDateTimeConverter.ToDateTime((string)entry["CreationDate"]);
                    if ((p.StartTime - created).Duration().TotalMilliseconds > 1) continue;
                    count++;
                    if (!preview && !token.IsCancellationRequested) p.Kill(entireProcessTree: false);
                }
                catch (ArgumentException) { /* already exited */ }
                catch (InvalidOperationException) { /* already exited */ }
            }
        return count;
    }

    internal static async Task WatchAsync(CancellationToken token, Action<bool> report)
    {
        string? previous = null;
        long next = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var ids = new List<int>();
                foreach (var p in Process.GetProcessesByName("codex")) using (p) ids.Add(p.Id);
                ids.Sort();
                var current = string.Join(",", ids);
                if (current != previous || Environment.TickCount64 >= next)
                {
                    Scan(token, preview: false);
                    report(true);
                    next = Environment.TickCount64 + 10000;
                    previous = current;
                }
            }
            catch (Exception)
            {
                report(false);
                await Task.Delay(5000, token).ConfigureAwait(false);
            }
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
    }
}
