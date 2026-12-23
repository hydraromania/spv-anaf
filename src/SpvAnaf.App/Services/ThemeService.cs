namespace SpvAnaf.App.Services;

using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;

/// <summary>
/// Comutare dinamică Light / Dark la runtime pentru aplicația SPV_ANAF.
/// Tema se salvează în %APPDATA%\SPV_ANAF\app.json (cheia "Theme").
/// Stilurile folosesc DynamicResource, deci schimbarea valorilor din
/// Application.Resources reîmprospătează automat interfața.
/// </summary>
public enum ThemeMode { Light, Dark }

public static class ThemeService
{
    private const string ThemeKey = "Theme";
    private static readonly Uri ThemesUri = new("pack://application:,,,/SPV_ANAF;component/Resources/Themes.xaml", UriKind.Absolute);

    private static readonly Dictionary<string, object?> _lightValues = new();
    private static readonly HashSet<string> _overriddenKeys = new();
    private static ThemeMode _current = ThemeMode.Light;

    public static ThemeMode Current
    {
        get => _current;
        set => Apply(value);
    }

    public static event EventHandler<ThemeMode>? ThemeChanged;

    static ThemeService()
    {
        var app = Application.Current;
        if (app is null) return;
        _current = LoadPersistedTheme();
        Apply(_current, persist: false);
    }

    public static void Apply(ThemeMode theme, bool persist = true)
    {
        var app = Application.Current;
        if (app is null)
        {
            _current = theme;
            return;
        }

        var source = EnsureThemeDictionary(app);
        if (_lightValues.Count == 0) SnapshotLight(source);

        if (theme == ThemeMode.Dark)
        {
            foreach (DictionaryEntry kv in source)
            {
                if (kv.Key is string key && key.EndsWith(".Dark", System.StringComparison.Ordinal))
                {
                    var baseKey = key[..^5];
                    app.Resources[baseKey] = kv.Value;
                    _overriddenKeys.Add(baseKey);
                }
            }
        }
        else
        {
            foreach (var key in _overriddenKeys)
            {
                if (_lightValues.TryGetValue(key, out var lightValue))
                    app.Resources[key] = lightValue;
                else
                    app.Resources.Remove(key);
            }
            _overriddenKeys.Clear();
        }

        _current = theme;
        if (persist) PersistTheme(theme);
        ThemeChanged?.Invoke(null, theme);
    }

    private static ResourceDictionary EnsureThemeDictionary(Application app)
    {
        foreach (var merged in app.Resources.MergedDictionaries)
            if (merged.Source is Uri uri && uri.OriginalString.EndsWith("Themes.xaml", StringComparison.OrdinalIgnoreCase))
                return merged;
        var dictionary = new ResourceDictionary { Source = ThemesUri };
        app.Resources.MergedDictionaries.Add(dictionary);
        return dictionary;
    }

    private static void SnapshotLight(ResourceDictionary dictionary)
    {
        _lightValues.Clear();
        foreach (DictionaryEntry kv in dictionary)
            if (kv.Key is string key && !key.EndsWith(".Dark", System.StringComparison.Ordinal))
                _lightValues[key] = kv.Value;
    }

    private static string AppDataDir()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SPV_ANAF");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static ThemeMode LoadPersistedTheme()
    {
        try
        {
            var path = Path.Combine(AppDataDir(), "app.json");
            if (!File.Exists(path)) return ThemeMode.Light;
            using var stream = File.OpenRead(path);
            var parsed = JsonNode.Parse(stream);
            if (parsed is JsonObject obj)
            {
                var value = obj["Theme"]?.ToString();
                if (value == "Dark") return ThemeMode.Dark;
            }
        }
        catch { /* fișier corupt → revine la Light */ }
        return ThemeMode.Light;
    }

    private static void PersistTheme(ThemeMode theme)
    {
        try
        {
            var dir = AppDataDir();
            var path = Path.Combine(dir, "app.json");
            var tmp = path + ".tmp";
            JsonObject obj;
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                var parsed = JsonNode.Parse(stream);
                obj = parsed as JsonObject ?? new JsonObject();
            }
            else
            {
                obj = new JsonObject();
            }
            obj[ThemeKey] = theme.ToString();
            File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* persistența e opțională; temea funcționează și fără fișier */ }
    }
}