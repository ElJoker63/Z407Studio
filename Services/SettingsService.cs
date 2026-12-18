using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Z407Control.Services;

public sealed class AppSettings
{
    public bool AutoHeal { get; set; } = true;
    public bool RestoreDefaultOutput { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public string? CachedBleAddress { get; set; }
    public int SpeakerVolume { get; set; } = 50;
    public int BassLevel { get; set; } = 8;
    public string LastInput { get; set; } = "bluetooth";
    public string? PostponedUpdateTag { get; set; }
    public DateTime? PostponedUpdateUntilUtc { get; set; }
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string DataFolder
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Z407Studio");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string SettingsPath => Path.Combine(DataFolder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch
        {
            // configuración corrupta: usar valores por defecto
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // no bloqueamos la app por no poder guardar preferencias
        }
    }
}
