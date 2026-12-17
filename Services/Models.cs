using System;

namespace Z407Control.Services;

public enum LogLevel
{
    Info,
    Good,
    Warn,
    Error
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss");

    public string LevelText => Level switch
    {
        LogLevel.Good => "OK",
        LogLevel.Warn => "AVISO",
        LogLevel.Error => "ERROR",
        _ => "INFO"
    };
}

public enum BleState
{
    Disconnected,
    Scanning,
    Connecting,
    Handshaking,
    Ready
}

public sealed record AudioSnapshot(
    bool Z407Active,
    string? Z407EndpointId,
    string? Z407Name,
    string? DefaultEndpointId,
    string DefaultName,
    float MasterVolume,
    bool Muted,
    float Z407Volume = 0f,
    bool Z407Muted = false)
{
    public bool Z407IsDefault =>
        Z407Active &&
        !string.IsNullOrEmpty(Z407EndpointId) &&
        string.Equals(Z407EndpointId, DefaultEndpointId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Volumen real del Z407 en pasos de hardware (0-32), sincronizado por AVRCP.</summary>
    public int Z407Step => Math.Clamp((int)Math.Round(Z407Volume * 32f), 0, 32);
}
