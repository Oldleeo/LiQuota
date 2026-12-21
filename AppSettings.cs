using System.IO;
using System.Text.Json;

namespace CodexQuotaWidget;

internal sealed class AppSettings
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiQuota");
    private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.json");

    public int HorizontalOffset { get; set; }
    public int VerticalOffset { get; set; }
    public string Theme { get; set; } = "System";
    public bool LowQuotaNotifications { get; set; }
    public int AlertPercent { get; set; } = 20;
    public bool ProtectionEnabled { get; set; }
    public int Threshold { get; set; } = 5;
    public string Scope { get; set; } = "Week";
    public int CheckSeconds { get; set; } = 60;
    public bool AutoUnlock { get; set; } = true;
    public AppSettings Copy() => (AppSettings)MemberwiseClone();
    public void Normalize()
    {
        if (Threshold is < 0 or > 99 || Scope is not ("Week" or "Five" or "Any"))
        {
            ProtectionEnabled = false;
            Threshold = 5;
            Scope = "Week";
        }
        if (AlertPercent is < 1 or > 100) AlertPercent = 20;
        if (CheckSeconds is < 10 or > 300) CheckSeconds = 60;
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (settings is not null)
                {
                    settings.HorizontalOffset = Math.Clamp(settings.HorizontalOffset, -30, 30);
                    settings.VerticalOffset = Math.Clamp(settings.VerticalOffset, -20, 20);
                    settings.Theme = settings.Theme is "Light" or "Dark" ? settings.Theme : "System";
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch
        {
            // A corrupt settings file should never prevent the badge from starting.
        }

        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(SettingsDirectory);
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, SettingsPath, true);
    }
}
