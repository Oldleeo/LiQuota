using CodexQuotaWidget;
using System.Text.Json;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

using var rateDocument = JsonDocument.Parse("""
{
  "accountId": "acct_test",
  "rateLimitsByLimitId": {
    "codex": {
      "limitName": "codex",
      "planType": "plus",
      "primary": { "usedPercent": 37.5, "windowDurationMins": 300, "resetsAt": 1893456000 },
      "secondary": { "usedPercent": 11, "windowDurationMins": 10080, "resetsAt": 1894060800 }
    },
    "review": {
      "limitName": "Code review",
      "primary": { "usedPercent": 5, "windowDurationMins": 1440, "resetsAt": 1893456000 }
    }
  },
  "rateLimitResetCredits": { "availableCount": 2 }
}
""");
using var accountDocument = JsonDocument.Parse("""
{
  "account": {
    "type": "chatgpt",
    "email": "li@example.com",
    "planType": "pro"
  }
}
""");

var snapshot = CodexAppServerClient.ParseSnapshot(rateDocument.RootElement, accountDocument.RootElement);
Assert(snapshot.Windows.Count == 3, "Expected all primary and secondary quota windows.");
Assert(snapshot.Windows[0].WindowDurationMins == 300, "Quota windows must be sorted by duration.");
Assert(snapshot.Windows[0].Title == "5 小时额度", "A 300-minute quota must be labelled as 5 hours.");
Assert(Math.Abs(snapshot.Windows[0].RemainingPercent - 62.5) < 0.001, "Remaining percentage is incorrect.");
Assert(snapshot.PlanType == "pro", "account/read plan should take precedence.");
Assert(snapshot.AccountEmail == "li@example.com", "Account email was not parsed.");
Assert(snapshot.AccountId == "acct_test", "Account id was not parsed.");
Assert(snapshot.ResetCredits == 2, "Reset credits were not parsed.");
Assert(MainViewModel.FormatAccount(snapshot.AccountEmail, snapshot.AccountType) == "当前账号  li***@example.com",
    "Account display should be privacy-masked.");

using var legacyDocument = JsonDocument.Parse("""
{
  "rateLimits": {
    "planType": "plus",
    "primary": { "usedPercent": 20, "windowDurationMins": 60 }
  }
}
""");
var legacy = CodexAppServerClient.ParseSnapshot(legacyDocument.RootElement);
Assert(legacy.Windows.Count == 1 && legacy.Windows[0].RemainingPercent == 80,
    "Legacy rateLimits payload should remain supported.");

Console.WriteLine("LiQuota smoke tests passed.");
var settings = new AppSettings();
Assert(!settings.ProtectionEnabled, "Protection must be disabled by default.");
Assert(!JsonSerializer.Deserialize<AppSettings>("{}")!.ProtectionEnabled, "Upgrade must not opt in.");
var invalid = new AppSettings { ProtectionEnabled = true, Threshold = 123 };
invalid.Normalize();
Assert(!invalid.ProtectionEnabled, "Invalid settings must not enable enforcement");
settings.ProtectionEnabled = true;
var week = new QuotaWindow("codex:primary", "周", 95, 10080, DateTimeOffset.Now.AddDays(2));
var shortWindow = new QuotaWindow("codex:secondary", "短", 99, 300, DateTimeOffset.Now.AddHours(1));
var sample = snapshot with { Windows = [week, shortWindow, week with { Id = "review:primary", UsedPercent = 100 }] };
int[] Next(int[] previous, QuotaSnapshot? read) =>
    Protection.Decide(settings, previous, Protection.Valid(settings, read, DateTimeOffset.Now));
Assert(Next([], sample).SequenceEqual(new[] { 10080 }), "5% should lock weekly only");
Assert(Next([], sample with { Windows = [week with { UsedPercent = 94 }] }).Length == 0, "6% does not lock");
Assert(Next([10080], null).Length == 1, "No data keeps lock");
Assert(Next([10080], sample with { Windows = [week with { UsedPercent = 0, ResetsAt = DateTimeOffset.Now.AddDays(-1) }] }).Length == 1, "Stale window cannot unlock");
var resetSample = sample with { Windows = [week with { UsedPercent = 0 }] };
Assert(Next([10080], resetSample).Length == 0, "Automatic release");
settings.AutoUnlock = false;
Assert(Next([10080], resetSample).Length == 1, "Manual lock survives reset");
settings.ProtectionEnabled = false;
Assert(Next([10080], sample).Length == 0, "Disable releases instantly");
settings.ProtectionEnabled = true; settings.AutoUnlock = true; settings.Scope = "Any";
Assert(Next([], sample).SequenceEqual(new[] { 300, 10080 }), "Any standard Codex window");
Assert(Next([300, 10080], resetSample).SequenceEqual(new[] { 300 }), "Disappearing window cannot silently unlock");
settings.Threshold = 1;
Assert(Next([], sample).SequenceEqual(new[] { 300 }), "Custom threshold");
settings.Threshold = 0;
Assert(Next([], sample).Length == 0, "Other buckets ignored");
Assert(Next([], sample with { Windows = [week with { UsedPercent = 100 }] }).Length == 1, "Zero threshold");
settings.Scope = "Five"; settings.Threshold = 7;
Assert(Next([], sample).SequenceEqual(new[] { 300 }), "5h only");
Assert(LocalWorkers.IsLocalWork("codex.exe -c features.test=true app-server --analytics-default-enabled"), "desktop classification");
Assert(!LocalWorkers.IsLocalWork("codex.exe exec-server --remote example"), "remote excluded");
Assert(!LocalWorkers.IsLocalWork("codex.exe login") && !LocalWorkers.IsLocalWork("codex.exe exec test"), "Standalone CLI excluded");
Assert(!LocalWorkers.IsLocalWork("codex.exe app-server --stdio"), "Meter must be excluded.");
Assert(!LocalWorkers.IsLocalWork("codex.exe exec echo app-server --analytics-default-enabled"), "Prompt text is not a worker.");
var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
    @"WindowsApps\OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0\app");
var worker = Path.Combine(store, @"resources\codex.exe");
Assert(LocalWorkers.IsDesktopPair(worker, Path.Combine(store, "ChatGPT.exe")), "Desktop parent and child");
Assert(!LocalWorkers.IsDesktopPair(worker, Path.Combine(store, "LiQuota.exe")), "Unrelated parent excluded");
Assert(!LocalWorkers.IsDesktopPair("codex.exe", Path.Combine(store, "ChatGPT.exe")), "Unknown installation excluded");
using var guard = new Protection(preview: true);
guard.Evaluate(settings, sample);
Assert(guard.Status == "已限制", "Preview should simulate a lock without starting a worker scan");
guard.Evaluate(settings, sample with { AccountId = "different", Windows = [] });
Assert(guard.Status == "等待有效额度", "New account must not inherit a previous lock");
if (args.Contains("--preview-workers"))
{
    Console.WriteLine($"Recognized desktop backends (read-only): {LocalWorkers.Scan(CancellationToken.None, preview: true)}");
}
Console.WriteLine("All protection tests passed.");
