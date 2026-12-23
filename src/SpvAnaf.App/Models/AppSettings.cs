namespace SpvAnaf.App.Models;

public class AppSettings
{
    public string LastCompanyCUI { get; set; } = string.Empty;
    public string Theme { get; set; } = "Light";
    public string Version { get; set; } = "0.1.0";
    public string CacheVersion { get; set; } = "1";
    public string DownloadFolder { get; set; } = string.Empty;
    public int SyncIntervalDays { get; set; } = 7;
    public int AutoSyncMinutes { get; set; } = 0;
    public bool AskAtStartup { get; set; } = true;
}
