using System.Text.Json;

namespace LlmInspector.Core.Services;

public enum AppThemeMode
{
    Dark,
    Light
}

public enum AppLanguage
{
    Japanese,
    English
}

public sealed class AppSettings
{
    public int SamplingIntervalMs { get; set; } = 1000;
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    public AppLanguage Language { get; set; } = AppLanguage.Japanese;
    public string CustomOllamaEndpoint { get; set; } = string.Empty;
    public bool DetailedProxyEnabled { get; set; } = false;
    public string ProxyListenUrl { get; set; } = "http://127.0.0.1:11435";
    public bool SanitizeExports { get; set; } = true;

    public static readonly int[] AllowedIntervalsMs = [250, 500, 1000, 2000];
}

public sealed class SettingsService
{
    private readonly string _settingsPath;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SettingsService(string? settingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(settingsPath))
        {
            _settingsPath = settingsPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _settingsPath = Path.Combine(appData, "LLM-Inspector", "settings.json");
        }
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new AppSettings();
            }

            string json = File.ReadAllText(_settingsPath);
            AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
            {
                return new AppSettings();
            }

            if (!AppSettings.AllowedIntervalsMs.Contains(loaded.SamplingIntervalMs))
            {
                loaded.SamplingIntervalMs = 1000;
            }

            return loaded;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_settingsPath, json);
    }
}
