using System.Windows;

namespace CodexQuotaWidget;

public partial class ProtectionWindow : Window
{
    private readonly AppSettings _source;
    private readonly Func<QuotaSnapshot?> _snapshot;
    internal AppSettings? Result { get; private set; }

    internal ProtectionWindow(AppSettings settings, Func<QuotaSnapshot?> snapshot, string status)
    {
        InitializeComponent();
        _source = settings;
        _snapshot = snapshot;
        Current.Text = status;
        Fill(settings);
    }

    private void Fill(AppSettings c)
    {
        GuardSwitch.IsChecked = c.ProtectionEnabled;
        ScopeBox.SelectedIndex = c.Scope switch { "Week" => 0, "Five" => 1, _ => 2 };
        Limit.Text = c.Threshold.ToString();
        Period.Text = c.CheckSeconds.ToString();
        Auto.IsChecked = c.AutoUnlock;
        Warn.IsChecked = c.LowQuotaNotifications;
        WarnAt.Text = c.AlertPercent.ToString();
        Error.Visibility = Visibility.Collapsed;
    }

    private void Defaults_Click(object sender, RoutedEventArgs e) => Fill(new AppSettings());

    private void ShowError(string text)
    {
        Error.Text = text;
        Error.Visibility = Visibility.Visible;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!IsHitTestVisible) return;
        var c = _source.Copy();
        c.ProtectionEnabled = GuardSwitch.IsChecked == true;
        c.LowQuotaNotifications = Warn.IsChecked == true;
        c.Scope = ScopeBox.SelectedIndex switch { 0 => "Week", 1 => "Five", _ => "Any" };
        c.AutoUnlock = Auto.IsChecked == true;
        if (!int.TryParse(Limit.Text, out int limit) || limit is < 0 or > 99)
        {
            if (c.ProtectionEnabled) { ShowError("停止阈值应为 0 到 99 之间的整数。"); return; }
            limit = c.Threshold;
        }
        if (!int.TryParse(Period.Text, out int seconds) || seconds is < 10 or > 300)
        { ShowError("检查间隔应为 10 到 300 秒之间的整数。"); return; }
        if (!int.TryParse(WarnAt.Text, out int alert) || alert is < 1 or > 100)
        {
            if (c.LowQuotaNotifications) { ShowError("提醒阈值应为 1 到 100 之间的整数。"); return; }
            alert = c.AlertPercent;
        }
        c.Threshold = limit;
        c.CheckSeconds = seconds;
        c.AlertPercent = alert;
        var lowest = Protection.Valid(c, _snapshot(), DateTimeOffset.Now).MinBy(w => w.RemainingPercent);
        if (c.ProtectionEnabled && (!_source.ProtectionEnabled || lowest == null || lowest.RemainingPercent <= limit))
        {
            var msg = lowest == null ? "未取得有效额度，恢复读取后将执行保护。" :
                $"上次读取的{lowest.Title}剩余 {lowest.RemainingPercent:0.#}%。";
            msg += $"\n剩余 ≤ {limit}% 时会强制停止本机 Codex 桌面后端，可能丢失进行中的工作或导致桌面端断开。";
            if (System.Windows.MessageBox.Show(this, msg + " 确定保存吗？", "确认额度保护设置",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        try { c.Save(); }
        catch (Exception ex) { ShowError("无法保存设置，原设置仍然有效。" + ex.Message); return; }
        Result = c;
        DialogResult = true;
    }
}
