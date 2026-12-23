using System.IO;
using System.Text;
using System.Text.Json;
using SpvAnaf.App.Models;

namespace SpvAnaf.App.Services;

/// <summary>
/// Persistență minimală pentru %APPDATA%\SPV_ANAF\app.json (ultima companie, temă, sincronizare automată).
/// Scriere atomică (*.tmp apoi File.Move) ca și ProfileStore.
/// </summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string FilePath { get; }

    public AppSettingsStore()
        : this(System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SPV_ANAF",
            "app.json"))
    {
    }

    public AppSettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FilePath = path;
    }

    public AppSettings Load()
    {
        if (!File.Exists(FilePath))
            return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions)
                ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var directory = System.IO.Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var tempPath = FilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions), new UTF8Encoding(false));
        File.Move(tempPath, FilePath, overwrite: true);
    }
}
