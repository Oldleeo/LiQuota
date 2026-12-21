namespace CodexQuotaWidget;

internal sealed class Protection(bool preview) : IDisposable
{
    private CancellationTokenSource? _watch;
    private int[] _blocked = [];
    private string? _account;
    private bool _failed;
    private volatile bool _workerError;
    private bool Locked => _blocked.Length > 0;
    private string _status = "正在检查";
    internal string Status => _workerError ? "无法执行限制" : _status;
    internal int NextSeconds { get; private set; } = 60;
    internal event Action<string>? Notify;

    internal static bool Matches(AppSettings c, int duration) => c.Scope switch
    {
        "Week" => duration == 10080,
        "Five" => duration == 300,
        "Any" => duration > 0,
        _ => false
    };

    internal static string ScopeText(AppSettings c) => c.Scope switch
    {
        "Week" => "周额度",
        "Five" => "5 小时额度",
        _ => "任一 Codex 窗口"
    };

    internal static QuotaWindow[] Valid(AppSettings c, QuotaSnapshot? snapshot, DateTimeOffset now) =>
        snapshot?.Windows.Where(w => w.Id.StartsWith("codex:", StringComparison.OrdinalIgnoreCase)
            && Matches(c, w.WindowDurationMins) && w.UsedPercent is >= 0 and <= 100
            && w.ResetsAt > now && w.ResetsAt <= now.AddMinutes((double)w.WindowDurationMins + 30)).ToArray() ?? [];

    internal static int[] Decide(AppSettings c, int[] previous, QuotaWindow[] windows)
    {
        if (!c.ProtectionEnabled) return [];
        var active = previous.Where(m => Matches(c, m)).ToHashSet();
        foreach (var group in windows.GroupBy(w => w.WindowDurationMins))
        {
            if (group.Min(w => w.RemainingPercent) <= c.Threshold) active.Add(group.Key);
            else if (c.AutoUnlock) active.Remove(group.Key);
        }
        return active.Order().ToArray();
    }

    internal void Evaluate(AppSettings c, QuotaSnapshot? snapshot, bool failed = false)
    {
        var now = DateTimeOffset.Now;
        var valid = Valid(c, snapshot, now);
        var lowest = valid.MinBy(w => w.RemainingPercent);
        var before = Locked;
        if (snapshot?.AccountId is string account)
        {
            if (_account != account) _blocked = [];
            _account = account;
        }

        _blocked = Decide(c, _blocked, valid);
        NextSeconds = c.CheckSeconds;
        if (c.ProtectionEnabled && (failed || (!Locked && lowest?.RemainingPercent <= c.Threshold + 5)))
            NextSeconds = Math.Min(15, NextSeconds);
        if (Locked && c.AutoUnlock && lowest?.ResetsAt is DateTimeOffset reset)
            NextSeconds = (int)Math.Min(NextSeconds, Math.Max(3, (reset - now).TotalSeconds + 2));

        _status = !c.ProtectionEnabled ? "已关闭" : Locked ? (c.AutoUnlock ? "已限制" : "已锁定 · 手动解除") :
            failed ? "读取失败 · 重试中" : lowest == null ? "等待有效额度" : "保护中";
        if (preview) return;

        if (Locked && _watch == null)
        {
            _watch = new CancellationTokenSource();
            var token = _watch.Token;
            _ = Task.Run(() => LocalWorkers.WatchAsync(token, ok =>
            {
                if (!token.IsCancellationRequested) _workerError = !ok;
            }), token);
        }
        if (!Locked) StopWatching();
        if (before != Locked)
        {
            Notify?.Invoke(Locked ? $"剩余 ≤ {c.Threshold}%，正在限制本机 Codex 桌面任务。" : "本机 Codex 桌面任务限制已解除。");
        }
        if (_workerError && !_failed) Notify?.Invoke("无法检查或停止桌面进程，请手动检查任务。");
        _failed = _workerError;
    }

    private void StopWatching()
    {
        _watch?.Cancel();
        _watch?.Dispose();
        _watch = null;
        _workerError = false;
    }

    public void Dispose() => StopWatching();
}
