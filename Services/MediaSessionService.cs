using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace Z407Control.Services;

/// <summary>Instantánea de la sesión multimedia activa que reporta Windows (SMTC).</summary>
public sealed record MediaSnapshot(
    bool HasSession,
    string Title,
    string Artist,
    string App,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    double PositionSeconds,
    double DurationSeconds)
{
    public static readonly MediaSnapshot Empty =
        new(false, string.Empty, string.Empty, string.Empty, false, false, false, false, 0, 0);

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Artist)) parts.Add(Artist);
            if (!string.IsNullOrWhiteSpace(App)) parts.Add(App);
            return parts.Count > 0 ? string.Join(" · ", parts) : "Windows no reporta multimedia";
        }
    }
}

/// <summary>
/// Lee la sesión multimedia actual de Windows mediante System Media Transport
/// Controls (la misma fuente que usa la notificación de multimedia). Permite
/// mostrar título, artista, app y estado, y controlar play/pausa/anterior/siguiente
/// sin simular teclas.
/// </summary>
public sealed class MediaSessionService : IDisposable
{
    private readonly object _gate = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private CancellationTokenSource? _cts;
    private int _started;
    private bool _disposed;

    public MediaSnapshot Current { get; private set; } = MediaSnapshot.Empty;
    public event Action? Changed;

    public async Task StartAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
            return;

        _cts = new CancellationTokenSource();
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            HookSession(_manager.GetCurrentSession());
        }
        catch
        {
            // Sin SMTC disponible: la UI cae al modo "sin reproducción".
        }

        _ = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RefreshAsync(); } catch { /* sesión cambiando */ }
            try { await Task.Delay(1000, ct); } catch { break; }
        }
    }

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender,
        CurrentSessionChangedEventArgs args)
    {
        try { HookSession(sender.GetCurrentSession()); } catch { }
        _ = RefreshAsync();
    }

    private void HookSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(_session, session))
            return;

        if (_session is not null)
        {
            try { _session.MediaPropertiesChanged -= OnMediaPropertiesChanged; } catch { }
            try { _session.PlaybackInfoChanged -= OnPlaybackInfoChanged; } catch { }
            try { _session.TimelinePropertiesChanged -= OnTimelinePropertiesChanged; } catch { }
        }

        lock (_gate)
            _session = session;

        if (session is not null)
        {
            try { session.MediaPropertiesChanged += OnMediaPropertiesChanged; } catch { }
            try { session.PlaybackInfoChanged += OnPlaybackInfoChanged; } catch { }
            try { session.TimelinePropertiesChanged += OnTimelinePropertiesChanged; } catch { }
        }
    }

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        MediaPropertiesChangedEventArgs args) => _ = RefreshAsync();

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender,
        PlaybackInfoChangedEventArgs args) => _ = RefreshAsync();

    private void OnTimelinePropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender,
        TimelinePropertiesChangedEventArgs args) => _ = RefreshAsync();

    /// <summary>Relee la sesión actual y publica la instantánea si cambió.</summary>
    public async Task RefreshAsync()
    {
        if (_disposed)
            return;

        GlobalSystemMediaTransportControlsSession? session;
        lock (_gate)
            session = _session;

        MediaSnapshot next;
        if (session is null)
        {
            next = MediaSnapshot.Empty;
        }
        else
        {
            try
            {
                var props = await session.TryGetMediaPropertiesAsync();
                var playback = session.GetPlaybackInfo();
                var timeline = session.GetTimelineProperties();
                var controls = playback.Controls;

                bool playing = playback.PlaybackStatus ==
                               GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                next = new MediaSnapshot(
                    HasSession: true,
                    Title: props?.Title ?? string.Empty,
                    Artist: props?.Artist ?? string.Empty,
                    App: FriendlyAppName(session.SourceAppUserModelId),
                    IsPlaying: playing,
                    CanPlayPause: controls?.IsPlayPauseToggleEnabled ?? true,
                    CanNext: controls?.IsNextEnabled ?? false,
                    CanPrevious: controls?.IsPreviousEnabled ?? false,
                    PositionSeconds: timeline.Position.TotalSeconds,
                    DurationSeconds: timeline.EndTime.TotalSeconds);
            }
            catch
            {
                next = Current;
            }
        }

        // La posición cambia cada segundo mientras reproduce: redondeada evita
        // notificar por fracciones irrelevantes.
        var normalized = next with
        {
            PositionSeconds = Math.Round(next.PositionSeconds),
            DurationSeconds = Math.Round(next.DurationSeconds)
        };

        if (normalized == Current)
            return;

        Current = normalized;
        try { Changed?.Invoke(); } catch { }
    }

    public async Task<bool> TogglePlayPauseAsync()
    {
        var session = GetSession();
        if (session is null) return false;
        try { return await session.TryTogglePlayPauseAsync(); }
        catch { return false; }
    }

    public async Task<bool> NextAsync()
    {
        var session = GetSession();
        if (session is null) return false;
        try { return await session.TrySkipNextAsync(); }
        catch { return false; }
    }

    public async Task<bool> PreviousAsync()
    {
        var session = GetSession();
        if (session is null) return false;
        try { return await session.TrySkipPreviousAsync(); }
        catch { return false; }
    }

    private GlobalSystemMediaTransportControlsSession? GetSession()
    {
        lock (_gate)
            return _session;
    }

    private static string FriendlyAppName(string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId))
            return string.Empty;

        var name = appUserModelId;
        int bang = name.IndexOf('!');
        if (bang >= 0 && bang + 1 < name.Length)
            name = name[(bang + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        return name switch
        {
            "Spotify" => "Spotify",
            "msedge" => "Microsoft Edge",
            "chrome" => "Google Chrome",
            "firefox" => "Firefox",
            "vlc" => "VLC",
            "foobar2000" => "foobar2000",
            "wmplayer" => "Windows Media Player",
            "Microsoft.ZuneMusic" => "Media Player",
            "Music.UI" => "Media Player",
            "Telegram.TelegramDesktop" => "Telegram",
            "308046B0AF4A39CB" => "Microsoft Edge",
            _ => name
        };
    }

    /// <summary>Volcado de diagnóstico para --media.</summary>
    public static async Task<string> ProbeAsync()
    {
        var sb = new StringBuilder();
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager.GetSessions();
            sb.AppendLine($"sessions={sessions.Count}");
            foreach (var s in sessions)
            {
                var props = await s.TryGetMediaPropertiesAsync();
                var playback = s.GetPlaybackInfo();
                var timeline = s.GetTimelineProperties();
                sb.AppendLine($"app={s.SourceAppUserModelId} status={playback.PlaybackStatus} " +
                              $"title='{props?.Title}' artist='{props?.Artist}' " +
                              $"pos={timeline.Position.TotalSeconds:0.0} end={timeline.EndTime.TotalSeconds:0.0}");
            }

            var current = manager.GetCurrentSession();
            sb.AppendLine(current is null
                ? "current=none"
                : $"current={current.SourceAppUserModelId}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"EX {ex.GetType().Name}: {ex.Message}");
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _cts?.Cancel(); } catch { }
        if (_manager is not null)
        {
            try { _manager.CurrentSessionChanged -= OnCurrentSessionChanged; } catch { }
            _manager = null;
        }
        HookSession(null);
        _cts?.Dispose();
        _cts = null;
    }
}
