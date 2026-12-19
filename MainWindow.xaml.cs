using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Z407Control.Services;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Z407Control;

public partial class MainWindow : Window
{
    private readonly Z407BleClient _ble = new();
    private readonly MediaSessionService _media = new();
    private readonly AudioSpectrumService _spectrum = new();
    private readonly List<ScaleTransform> _visBars = new();
    private readonly AppSettings _settings;
    private readonly ActivityLog _log;
    private readonly ObservableCollection<LogEntry> _recentLogs = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Border> _volumeSegments = new();
    private readonly List<Border> _bassSegments = new();

    private DispatcherTimer? _timer;
    private Task? _bleTask;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _trayStartupItem;
    private WinForms.ToolStripMenuItem? _trayRadioItem;
    private WinForms.ToolStripMenuItem? _trayUsbItem;
    private RadioPowerInfo _radioPower = new(false, false, string.Empty, string.Empty);
    private bool _radioPowerChanging;
    private Drawing.Icon? _trayIcon;

    private bool _uiReady;
    private bool _updatingUi;
    private bool _refreshing;
    private bool _repairing;
    private bool _exiting;
    private bool _trayHintShown;
    private bool _speakerPlaying;
    private bool _mediaAnimating;
    private DispatcherTimer? _visTimer;
    private string? _visEndpointId;

    private DispatcherTimer? _updateTimer;
    private UpdateInfo? _pendingUpdate;
    private UpdateDialog? _updateDialog;
    private WinForms.ToolStripMenuItem? _trayUpdateItem;
    private bool _updateCheckRunning;
    private bool _updateInstalling;
    private string? _updateNotifiedTag;

    private int _selectedVolume;
    private int _selectedBass;
    private string _selectedInput;

    private DispatcherTimer? _volumeAnimTimer;
    private double _shownStep;
    private double _targetStep;
    private double _volFromStep;
    private double _volToStep;
    private DateTime _volAnimStart;
    private int _lastBassLit = -1;
    private SolidColorBrush _dimSegBrush = new(Color.FromRgb(0x23, 0x27, 0x30));

    private AudioSnapshot _snapshot = new(false, null, null, null, "Sin salida", 0f, false);
    private Z407LinkInfo _linkInfo = new(0, string.Empty, 0);
    private BleState _lastBleState = BleState.Disconnected;

    private bool _audioInitialized;
    private bool _prevZ407Active;
    private bool _prevZ407WasDefault;
    private bool _restoreDefaultAfterDrop;
    private DateTime? _droppedAt;
    private DateTime _lastHealAttempt = DateTime.MinValue;
    private int _healAttempts;
    private int _dropsToday;
    private DateTime _dropDay = DateTime.Today;
    private DateTime? _lastDropAt;
    private int _lastConnectionCount = -1;
    private DateTime _lastRegistryRead = DateTime.MinValue;

    // Vigilancia de salida silenciosa y de enlace A2DP mudo.
    private DateTime? _defaultDriftSince;
    private DateTime _lastDefaultRestoreAttempt = DateTime.MinValue;
    private DateTime _lastDriftLog = DateTime.MinValue;
    private bool _driftAnnounced;
    // Vigilancia de "enlace sano pero sin audio": primer sonido tras un silencio largo
    // (reafirma la entrada Bluetooth del altavoz).
    private DateTime _lastZ407SoundAt = DateTime.MinValue;
    private DateTime _lastInputNudgeAt = DateTime.MinValue;
    // Vigilancia silenciosa del enlace Bluetooth clásico (sin tocar el volumen).
    private ClassicLinkMonitor? _classicLink;
    private bool? _classicWasConnected;
    private DateTime? _classicLostSince;
    private bool _classicAnnounced;
    private DateTime _lastClassicLog = DateTime.MinValue;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();

        VersionText.Text = $"GATT fdc2 · AVRCP · v{AppVersion()}";

        _settings = SettingsService.Load();
        _log = new ActivityLog(Dispatcher);
        _selectedVolume = Math.Clamp(_settings.SpeakerVolume, 0, 100);
        _selectedBass = Math.Clamp(_settings.BassLevel, 0, 16);
        _selectedInput = string.IsNullOrWhiteSpace(_settings.LastInput) ? "bluetooth" : _settings.LastInput;

        LogList.ItemsSource = _recentLogs;
        _log.Entries.CollectionChanged += (_, __) => RefreshRecentLogs();

        BuildSegments();
        UpdateVolumeUi();
        UpdateBassUi();
        UpdateSelectedInputUi();

        ToggleAutoHeal.IsChecked = _settings.AutoHeal;
        ToggleRestoreDefault.IsChecked = _settings.RestoreDefaultOutput;
        UpdateRepairUi();

        RootGrid.Opacity = 0;
        RootGrid.RenderTransform = new TranslateTransform(0, 10);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += OnWindowStateChanged;
    }

    // ── Animaciones ─────────────────────────────────────────────────────────
    private void PlayIntroAndAmbient()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        RootGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        if (RootGrid.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });

        AnimatePulse(StatusDot, 0.45, 1.0, 1400);
        AnimatePulse(SatLedL, 0.3, 1.0, 1700);
        AnimatePulse(SatLedR, 0.3, 1.0, 1700);
        AnimatePulse(SubLed, 0.4, 1.0, 2100);
        AnimatePulse(GlowA, 0.35, 0.75, 5200);
        AnimatePulse(GlowB, 0.2, 0.5, 6800);

        try
        {
            if (DialArc.Effect is DropShadowEffect glow)
            {
                glow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.45, 0.95, TimeSpan.FromMilliseconds(1800))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            }
        }
        catch
        {
            // efecto opcional
        }
    }

    private static void AnimatePulse(UIElement element, double from, double to, int milliseconds)
    {
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
    }

    // ── Multimedia de Windows (SMTC) ────────────────────────────────────────
    private void OnMediaChanged()
    {
        Dispatcher.BeginInvoke(new Action(UpdateMediaUi));
    }

    private void UpdateMediaUi()
    {
        if (!_uiReady)
            return;

        var media = _media.Current;
        bool has = media.HasSession;

        MediaTitleText.Text = has && !string.IsNullOrWhiteSpace(media.Title)
            ? media.Title
            : "Sin reproducción";
        MediaSubText.Text = has ? media.Subtitle : "Windows no reporta multimedia";
        MediaTitleText.Foreground = has ? Res("TextBrush") : Res("MutedBrush");
        MediaEq.Opacity = has ? 1.0 : 0.35;

        PcPlayIcon.Text = media.IsPlaying ? "\uE769" : "\uE768";
        PcPlayButton.ToolTip = media.IsPlaying
            ? "Pausar (reproductor del PC)"
            : "Reproducir (reproductor del PC)";
        PcPrevButton.IsEnabled = !has || media.CanPrevious;
        PcNextButton.IsEnabled = !has || media.CanNext;
        PcPlayButton.IsEnabled = !has || media.CanPlayPause;

        ApplyMediaAnimation(media.IsPlaying);
    }

    /// <summary>Los LEDs aceleran su pulso mientras la sesión multimedia está reproduciendo.</summary>
    private void ApplyMediaAnimation(bool playing)
    {
        if (playing == _mediaAnimating)
            return;

        _mediaAnimating = playing;

        if (playing)
        {
            AnimatePulse(SatLedL, 0.35, 1.0, 620);
            AnimatePulse(SatLedR, 0.35, 1.0, 620);
            AnimatePulse(SubLed, 0.5, 1.0, 780);
        }
        else
        {
            AnimatePulse(SatLedL, 0.3, 1.0, 1700);
            AnimatePulse(SatLedR, 0.3, 1.0, 1700);
            AnimatePulse(SubLed, 0.4, 1.0, 2100);
        }
    }

    // ── Visualizador (espectro real del audio de Windows) ──────────────────
    private void BuildVisualizer()
    {
        MediaEq.Children.Clear();
        _visBars.Clear();

        var accent = Res("AccentBrush");
        for (int i = 0; i < AudioSpectrumService.BandCount; i++)
        {
            var scale = new ScaleTransform(1, 0.12);
            var bar = new System.Windows.Shapes.Rectangle
            {
                Width = 2.6,
                Height = 18,
                RadiusX = 1,
                RadiusY = 1,
                Fill = accent,
                Opacity = 0.45 + 0.55 * (i / (double)(AudioSpectrumService.BandCount - 1)),
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = scale,
                Margin = new Thickness(i == 0 ? 0 : 1.4, 0, 0, 0)
            };
            MediaEq.Children.Add(bar);
            _visBars.Add(scale);
        }
    }

    private void UpdateVisualizer()
    {
        if (!_uiReady || _visBars.Count == 0)
            return;

        var frame = _spectrum.SampleFrame();

        for (int i = 0; i < _visBars.Count && i < frame.Bands.Length; i++)
        {
            float band = Math.Clamp(frame.Bands[i], 0f, 1f);
            _visBars[i].ScaleY = 0.12 + 0.88 * Math.Pow(band, 0.9);
        }

        double bass = frame.Bass;
        double mid = frame.Mid;
        double high = frame.High;
        double energy = frame.Energy;

        // Los altavoces dibujados y el icono del dial siguen la energía real:
        // el subwoofer responde a los graves y los satélites a medios/agudos.
        SetScale(SatDriverLScale, 1.0 + 0.11 * (0.7 * mid + 0.3 * high));
        SetScale(SatDriverRScale, 1.0 + 0.11 * (0.6 * mid + 0.4 * bass));
        SetScale(SubConeScale, 1.0 + 0.14 * bass);
        SetScale(DialSpeakerScale, 1.0 + 0.20 * energy);
    }

    private static void SetScale(ScaleTransform scale, double value)
    {
        scale.ScaleX = value;
        scale.ScaleY = value;
    }

    // ── Ciclo de vida ───────────────────────────────────────────────────────
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // immersive dark mode
            int corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
        }
        catch
        {
            // estética opcional
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _uiReady = true;
        PlayIntroAndAmbient();

        _ble.CachedAddressHex = _settings.CachedBleAddress;
        _ble.Log += (level, message) => _log.Add(level, message);
        _ble.StateChanged += OnBleStateChanged;
        _bleTask = Task.Run(() => _ble.RunAsync(_cts.Token));
        _ = InitClassicLinkMonitorAsync();

        _media.Changed += OnMediaChanged;
        _ = _media.StartAsync();
        UpdateMediaUi();

        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        RefreshPowerUi();
        SetupTray();
        _log.Add(LogLevel.Info, "Z407 Studio iniciado · buscando el altavoz");

        BuildVisualizer();
        _visTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _visTimer.Tick += (_, __) => UpdateVisualizer();
        _visTimer.Start();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += async (_, __) => await RefreshAsync();
        _timer.Start();

        _updateTimer = new DispatcherTimer { Interval = UpdateService.CheckInterval };
        _updateTimer.Tick += async (_, __) => await CheckForUpdatesAsync(manual: false);
        _updateTimer.Start();
        _ = CheckForUpdatesAsync(manual: false);

        UpdateBleUi();
        await RefreshAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting && _settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray(showHint: true);
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        _visTimer?.Stop();
        _visTimer = null;
        _updateTimer?.Stop();
        _updateTimer = null;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _cts.Cancel();
        if (_tray is not null)
        {
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            _tray = null;
        }
        _trayIcon?.Dispose();
        _trayIcon = null;
        try { _classicLink?.Dispose(); } catch { }
        _classicLink = null;
        try { _media.Dispose(); } catch { }
        try { _spectrum.Dispose(); } catch { }
        _ble.Dispose();
        _cts.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }

    public void HideToTray(bool showHint = false)
    {
        Hide();
        if (showHint && !_trayHintShown && _tray is not null)
        {
            _trayHintShown = true;
            try
            {
                _tray.ShowBalloonTip(2500, "Z407 Studio",
                    "Sigue en la bandeja del sistema. Doble clic para abrir.", WinForms.ToolTipIcon.Info);
            }
            catch { }
        }
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void ExitApp()
    {
        _exiting = true;
        Close();
    }

    // ── Construcción de UI dinámica ─────────────────────────────────────────
    private void BuildSegments()
    {
        _dimSegBrush.Freeze();
        var dim = _dimSegBrush;

        // 32 escalones = pasos reales de hardware que reporta AVRCP.
        for (int i = 0; i < 32; i++)
        {
            var seg = new Border
            {
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0),
                Background = dim
            };
            _volumeSegments.Add(seg);
            VolumeGrid.Children.Add(seg);
        }

        // Perfil tipo ecualizador: alturas escalonadas que dibujan una curva.
        var bassHeights = new double[] { 16, 24, 34, 46, 56, 48, 38, 28, 20, 28, 40, 52, 56, 44, 32, 22 };
        for (int i = 0; i < 16; i++)
        {
            var seg = new Border
            {
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(4, 0, 4, 0),
                Height = bassHeights[i],
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = dim,
                RenderTransformOrigin = new Point(0.5, 1),
                RenderTransform = new ScaleTransform(1, 1)
            };
            _bassSegments.Add(seg);
            BassGrid.Children.Add(seg);
        }

        DialTrack.Data = BuildArc(new Point(95, 95), 82, 135, 270);
    }

    private static Geometry BuildArc(Point center, double radius, double startAngle, double sweepAngle)
    {
        sweepAngle = Math.Clamp(sweepAngle, 0, 359.999);
        var start = PointOnCircle(center, radius, startAngle);
        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };

        if (sweepAngle < 0.05)
        {
            figure.Segments.Add(new LineSegment(start, true));
        }
        else
        {
            var end = PointOnCircle(center, radius, startAngle + sweepAngle);
            figure.Segments.Add(new ArcSegment(
                end,
                new Size(radius, radius),
                0,
                isLargeArc: sweepAngle > 180,
                SweepDirection.Clockwise,
                isStroked: true));
        }

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        geo.Freeze();
        return geo;
    }

    private static Point PointOnCircle(Point center, double radius, double angleDeg)
    {
        var rad = angleDeg * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private static string AppVersion()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version;
        return version is null ? "—" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    // ── Bandeja del sistema ─────────────────────────────────────────────────
    private void SetupTray()
    {
        try
        {
            if (string.IsNullOrEmpty(Environment.ProcessPath))
                return;

            _trayIcon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            var menu = new WinForms.ContextMenuStrip();

            var openItem = new WinForms.ToolStripMenuItem("Abrir Z407 Studio");
            openItem.Click += (_, __) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
            menu.Items.Add(openItem);

            _trayUpdateItem = new WinForms.ToolStripMenuItem("Actualización disponible…") { Visible = false };
            _trayUpdateItem.Click += (_, __) => Dispatcher.BeginInvoke(new Action(OpenPendingUpdate));
            menu.Items.Add(_trayUpdateItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());

            menu.Items.Add("Volumen +", null, (_, __) => Dispatcher.BeginInvoke(new Action(() => _ = SendVolumeAsync(true))));
            menu.Items.Add("Volumen −", null, (_, __) => Dispatcher.BeginInvoke(new Action(() => _ = SendVolumeAsync(false))));
            menu.Items.Add("Play / Pausa", null, (_, __) => Dispatcher.BeginInvoke(new Action(() => _ = SendSpeakerPlayPauseAsync())));
            menu.Items.Add("Reparar audio", null, (_, __) => Dispatcher.BeginInvoke(new Action(() => _ = RunRepairAsync(false))));
            menu.Items.Add(new WinForms.ToolStripSeparator());

            _trayStartupItem = new WinForms.ToolStripMenuItem("Iniciar con Windows");
            _trayStartupItem.Click += (_, __) =>
            {
                bool enable = !StartupService.IsEnabled();
                bool ok = StartupService.SetEnabled(enable);
                _settings.StartWithWindows = ok && enable;
                SettingsService.Save(_settings);
                Dispatcher.BeginInvoke(new Action(() =>
                    _log.Add(ok ? LogLevel.Info : LogLevel.Warn,
                        ok ? (enable ? "Inicio con Windows activado." : "Inicio con Windows desactivado.")
                           : "No se pudo cambiar el inicio con Windows.")));
            };
            menu.Items.Add(_trayStartupItem);

            _trayRadioItem = new WinForms.ToolStripMenuItem("Desactivar ahorro de energía Bluetooth");
            _trayRadioItem.Click += (_, __) =>
                Dispatcher.BeginInvoke(new Action(() => { _ = ToggleRadioPowerAsync(); }));
            menu.Items.Add(_trayRadioItem);

            _trayUsbItem = new WinForms.ToolStripMenuItem("Desactivar ahorro de energía USB");
            _trayUsbItem.Click += (_, __) =>
            {
                var current = PowerTweaks.IsUsbSelectiveSuspendEnabledAc();
                if (current is null) return;
                bool newValue = !current.Value;
                if (PowerTweaks.SetUsbSelectiveSuspendAc(newValue))
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _log.Add(newValue ? LogLevel.Warn : LogLevel.Good,
                            newValue
                                ? "Suspensión selectiva USB reactivada en el plan de energía."
                                : "Suspensión selectiva USB desactivada en AC (plan de energía).");
                        RefreshPowerUi();
                    }));
                }
            };
            menu.Items.Add(_trayUsbItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());

            var checkUpdatesItem = new WinForms.ToolStripMenuItem("Buscar actualizaciones");
            checkUpdatesItem.Click += (_, __) => Dispatcher.BeginInvoke(new Action(() => _ = CheckForUpdatesAsync(manual: true)));
            menu.Items.Add(checkUpdatesItem);

            var resetItem = new WinForms.ToolStripMenuItem("Reiniciar Z407 de fábrica…");
            resetItem.Click += (_, __) => Dispatcher.BeginInvoke(new Action(ConfirmFactoryReset));
            menu.Items.Add(resetItem);

            var exitItem = new WinForms.ToolStripMenuItem("Salir");
            exitItem.Click += (_, __) => Dispatcher.BeginInvoke(new Action(ExitApp));
            menu.Items.Add(exitItem);

            menu.Opening += (_, __) =>
            {
                if (_trayStartupItem is not null)
                    _trayStartupItem.Checked = StartupService.IsEnabled();
                if (_trayRadioItem is not null)
                {
                    _trayRadioItem.Enabled = _radioPower.Supported;
                    _trayRadioItem.Checked = _radioPower.Supported && !_radioPower.PowerSavingEnabled;
                }
                if (_trayUsbItem is not null)
                {
                    var usb = PowerTweaks.IsUsbSelectiveSuspendEnabledAc();
                    _trayUsbItem.Enabled = usb.HasValue;
                    _trayUsbItem.Checked = usb == false;
                }
            };

            _tray = new WinForms.NotifyIcon
            {
                Icon = _trayIcon ?? Drawing.SystemIcons.Application,
                Text = "Z407 Studio",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.DoubleClick += (_, __) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
            _tray.BalloonTipClicked += (_, __) => Dispatcher.BeginInvoke(new Action(OpenPendingUpdate));
        }
        catch
        {
            // la app funciona igual sin bandeja
        }
    }

    // ── Actualizaciones (GitHub Releases) ───────────────────────────────────
    private bool IsHiddenToTray()
    {
        return !IsVisible || WindowState == WindowState.Minimized;
    }

    private bool IsUpdatePostponed(string tag)
    {
        return string.Equals(_settings.PostponedUpdateTag, tag, StringComparison.OrdinalIgnoreCase)
            && _settings.PostponedUpdateUntilUtc is DateTime until
            && until > DateTime.UtcNow;
    }

    private void SetTrayUpdateItem(UpdateInfo? info)
    {
        if (_trayUpdateItem is null)
            return;

        if (info is null)
        {
            _trayUpdateItem.Visible = false;
            return;
        }

        _trayUpdateItem.Text = $"Actualización {info.Tag} disponible…";
        _trayUpdateItem.Visible = true;
    }

    private void ShowTrayBalloon(string title, string text, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        try { _tray?.ShowBalloonTip(4000, title, text, icon); } catch { }
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateCheckRunning || _exiting || _updateInstalling)
            return;

        _updateCheckRunning = true;
        try
        {
            var info = await UpdateService.CheckAsync();
            if (info is null)
            {
                _pendingUpdate = null;
                _updateNotifiedTag = null;
                SetTrayUpdateItem(null);

                if (manual)
                {
                    _log.Add(LogLevel.Info, $"Z407 Studio v{AppVersion()} está al día.");
                    if (IsHiddenToTray())
                        ShowTrayBalloon("Z407 Studio", $"Ya tienes la última versión (v{AppVersion()}).");
                }
                return;
            }

            if (_pendingUpdate?.Tag != info.Tag)
                _updateNotifiedTag = null;
            _pendingUpdate = info;
            SetTrayUpdateItem(info);

            if (!manual && IsUpdatePostponed(info.Tag))
                return;

            _log.Add(LogLevel.Info, $"Nueva versión disponible: {info.Tag} (actual v{AppVersion()}).");

            if (IsHiddenToTray())
                NotifyUpdateInTray(info);
            else
                ShowUpdateDialog(info);
        }
        catch (Exception ex)
        {
            if (manual)
            {
                _log.Add(LogLevel.Warn, $"No se pudo comprobar actualizaciones: {ex.Message}");
                if (IsHiddenToTray())
                    ShowTrayBalloon("Z407 Studio", "No se pudo comprobar si hay actualizaciones.", WinForms.ToolTipIcon.Warning);
            }
        }
        finally
        {
            _updateCheckRunning = false;
        }
    }

    private void NotifyUpdateInTray(UpdateInfo info)
    {
        if (_tray is null || _updateNotifiedTag == info.Tag)
            return;

        _updateNotifiedTag = info.Tag;
        try
        {
            _tray.ShowBalloonTip(10000, "Z407 Studio",
                $"Nueva versión {info.Tag} disponible. Haz clic para actualizar ahora o aplazarla.",
                WinForms.ToolTipIcon.Info);
        }
        catch
        {
            // sin notificación disponible; el menú de bandeja sigue mostrando la actualización
        }
    }

    private void OpenPendingUpdate()
    {
        if (_pendingUpdate is not null)
        {
            ShowUpdateDialog(_pendingUpdate);
            return;
        }

        _ = CheckForUpdatesAsync(manual: true);
    }

    private void ShowUpdateDialog(UpdateInfo info)
    {
        if (_updateDialog is not null)
        {
            if (_updateDialog.WindowState == WindowState.Minimized)
                _updateDialog.WindowState = WindowState.Normal;
            _updateDialog.Activate();
            return;
        }

        var dialog = new UpdateDialog(info);
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.Owner = this;
        }
        _updateDialog = dialog;
        dialog.Postponed += OnUpdatePostponed;
        dialog.RestartRequested += OnUpdateRestartRequested;
        dialog.Closed += (_, __) =>
        {
            if (ReferenceEquals(_updateDialog, dialog))
                _updateDialog = null;
        };
        dialog.Show();
    }

    private void OnUpdatePostponed(UpdateInfo info)
    {
        _settings.PostponedUpdateTag = info.Tag;
        _settings.PostponedUpdateUntilUtc = DateTime.UtcNow.Add(UpdateService.CheckInterval);
        SettingsService.Save(_settings);
        _updateNotifiedTag = null;

        SetTrayUpdateItem(info);
        var local = DateTime.Now.Add(UpdateService.CheckInterval);
        _log.Add(LogLevel.Info, $"Actualización {info.Tag} aplazada; se volverá a avisar a las {local:HH:mm}.");
    }

    private void OnUpdateRestartRequested()
    {
        _updateInstalling = true;
        _exiting = true;
        _settings.PostponedUpdateTag = null;
        _settings.PostponedUpdateUntilUtc = null;
        SettingsService.Save(_settings);
        _log.Add(LogLevel.Good, $"Actualización {_pendingUpdate?.Tag ?? "nueva"} verificada; aplicando y reiniciando Z407 Studio…");
        Close();
    }

    private void ConfirmFactoryReset()
    {
        ShowFromTray();
        var answer = MessageBox.Show(this,
            "Esto enviará el comando de reinicio de fábrica al Z407 (8300).\n\n" +
            "Se perderán el emparejamiento y los ajustes del altavoz. ¿Continuar?",
            "Reiniciar Z407 de fábrica", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes)
            _ = FactoryResetAsync();
    }

    private async Task FactoryResetAsync()
    {
        if (await _ble.FactoryResetAsync())
            _log.Add(LogLevel.Warn, "Comando de reinicio de fábrica enviado al Z407.");
        else
            _log.Add(LogLevel.Error, "No se pudo enviar el reinicio de fábrica (BLE no disponible).");
    }

    // ── Polling y estado de audio ───────────────────────────────────────────
    private async Task RefreshAsync()
    {
        if (!_uiReady || _exiting || _refreshing)
            return;

        _refreshing = true;
        try
        {
            var now = DateTime.Now;
            var snap = CoreAudioService.GetSnapshot();
            UpdateAudioStateMachine(snap, now);
            _snapshot = snap;
            UpdateAudioUi(snap);
            UpdateSpectrumSource(snap);

            if ((now - _lastRegistryRead).TotalMilliseconds > 2000)
            {
                _lastRegistryRead = now;
                var info = BluetoothAudioRepair.ReadLinkInfo();
                if (_lastConnectionCount >= 0 && info.Address == _linkInfo.Address &&
                    info.Address != 0 && info.ConnectionCount > _lastConnectionCount)
                {
                    _log.Add(LogLevel.Info,
                        $"Perfil A2DP reconectado por Windows (conexión #{info.ConnectionCount}).");
                }
                if (_lastConnectionCount < 0 && info.Address != 0)
                    _lastConnectionCount = info.ConnectionCount;
                else
                    _lastConnectionCount = info.ConnectionCount;
                _linkInfo = info;
            }

            UpdateBleUi();
            UpdateRepairUi();

            // Lectura silenciosa del enlace clásico (A2DP/AVRCP): no envía nada al altavoz.
            try { _classicLink?.Refresh(); } catch { }
            UpdateClassicLinkWatchdog(snap, now);
            UpdateSilenceWatchdog(snap, now);
        }
        catch (Exception ex)
        {
            _log.Add(LogLevel.Warn, $"Actualización de UI: {ex.Message}");
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>El visualizador captura la salida predeterminada actual; si cambia, reinicia la captura.</summary>
    private void UpdateSpectrumSource(AudioSnapshot snap)
    {
        if (!string.Equals(_visEndpointId, snap.DefaultEndpointId, StringComparison.OrdinalIgnoreCase))
        {
            _visEndpointId = snap.DefaultEndpointId;
            _spectrum.Restart();
        }
        else
        {
            _spectrum.EnsureRunning();
        }
    }

    private void UpdateAudioStateMachine(AudioSnapshot snap, DateTime now)
    {
        if (_dropDay != DateTime.Today)
        {
            _dropDay = DateTime.Today;
            _dropsToday = 0;
        }

        if (!_audioInitialized)
        {
            _audioInitialized = true;
            _prevZ407Active = snap.Z407Active;
            _prevZ407WasDefault = snap.Z407IsDefault;
            _droppedAt = snap.Z407Active ? null : now;
            _restoreDefaultAfterDrop = snap.Z407Active && snap.Z407IsDefault;
            _log.Add(snap.Z407Active ? LogLevel.Good : LogLevel.Warn,
                snap.Z407Active
                    ? "Perfil A2DP activo: el Z407 está listo como salida de audio."
                    : "Perfil A2DP inactivo al iniciar; esperando enlace de audio.");
            return;
        }

        if (_prevZ407Active && !snap.Z407Active)
        {
            _droppedAt = now;
            _lastDropAt = now;
            _dropsToday++;
            _healAttempts = 0;
            _restoreDefaultAfterDrop = _prevZ407WasDefault;
            _log.Add(LogLevel.Warn,
                $"Enlace A2DP perdido. Windows cambió la salida a: {snap.DefaultName}");
        }
        else if (!_prevZ407Active && snap.Z407Active)
        {
            double seconds = _droppedAt.HasValue ? (now - _droppedAt.Value).TotalSeconds : 0;
            _droppedAt = null;
            _healAttempts = 0;
            _log.Add(LogLevel.Good, $"Enlace A2DP restaurado tras {Math.Max(1, Math.Round(seconds))} s.");

            if (_restoreDefaultAfterDrop && _settings.RestoreDefaultOutput &&
                !snap.Z407IsDefault && snap.Z407EndpointId is not null)
            {
                if (CoreAudioService.TrySetDefaultOutput(snap.Z407EndpointId))
                    _log.Add(LogLevel.Good, "Salida predeterminada devuelta al Z407.");
                else
                    _log.Add(LogLevel.Warn, "No se pudo devolver la salida predeterminada al Z407.");
            }
            _restoreDefaultAfterDrop = false;
        }

        _prevZ407Active = snap.Z407Active;
        _prevZ407WasDefault = snap.Z407IsDefault;

        // Auto-reparación: solo si el altavoz está encendido (BLE listo) y A2DP
        // lleva caído unos segundos, con cooldown para no entrar en bucles.
        if (_settings.AutoHeal && !_repairing && !snap.Z407Active && _ble.IsReady &&
            _droppedAt.HasValue && _healAttempts < 3 &&
            (now - _droppedAt.Value).TotalSeconds >= 6 &&
            (now - _lastHealAttempt).TotalSeconds >= 35)
        {
            _ = RunRepairAsync(auto: true);
        }

        UpdateDefaultOutputWatchdog(snap, now);
    }

    /// <summary>
    /// Detecta el caso de "silencio sin caída": el endpoint del Z407 sigue activo,
    /// pero Windows cambió la salida predeterminada a otro dispositivo. La devuelve
    /// sola al Z407 (si el ajuste está activo) sin esperar a que A2DP se caiga.
    /// </summary>
    private void UpdateDefaultOutputWatchdog(AudioSnapshot snap, DateTime now)
    {
        if (!snap.Z407Active || snap.Z407EndpointId is null || snap.Z407IsDefault)
        {
            _defaultDriftSince = null;
            _driftAnnounced = false;
            return;
        }

        if (_repairing)
            return;

        if (!_defaultDriftSince.HasValue)
        {
            _defaultDriftSince = now;
            _driftAnnounced = false;
        }

        if (!_driftAnnounced)
        {
            _driftAnnounced = true;
            _lastDriftLog = now;
            _log.Add(LogLevel.Warn,
                $"Z407 activo, pero Windows cambió la salida predeterminada a: {snap.DefaultName}.");
        }

        if (!_settings.RestoreDefaultOutput)
            return;

        if ((now - _defaultDriftSince.Value).TotalSeconds >= 1.5 &&
            (now - _lastDefaultRestoreAttempt).TotalSeconds >= 5)
        {
            _lastDefaultRestoreAttempt = now;
            if (CoreAudioService.TrySetDefaultOutput(snap.Z407EndpointId))
            {
                _log.Add(LogLevel.Good, "Salida predeterminada devuelta automáticamente al Z407.");
            }
            else if ((now - _lastDriftLog).TotalSeconds >= 30)
            {
                _lastDriftLog = now;
                _log.Add(LogLevel.Warn, "Windows no permitió devolver la salida al Z407; reintentando.");
            }
        }
    }

    private async Task InitClassicLinkMonitorAsync()
    {
        try
        {
            var info = BluetoothAudioRepair.ReadLinkInfo();
            ulong address = info.Address != 0 ? info.Address : 0xEC8193945B4EUL;
            var monitor = new ClassicLinkMonitor();
            if (await monitor.StartAsync(address))
            {
                monitor.Changed += () => Dispatcher.BeginInvoke(new Action(() => _classicLink?.Refresh()));
                _classicLink = monitor;
                _classicWasConnected = monitor.IsConnected;
            }
        }
        catch
        {
            // monitor opcional
        }
    }

    /// <summary>
    /// Vigila el enlace Bluetooth clásico (el que transporta A2DP) usando solo el
    /// estado que expone Windows: no manda ningún comando al Z407, así que no mueve
    /// el volumen ni muestra el OSD. Si el endpoint sigue "activo" en Windows pero
    /// el enlace clásico se ha caído, auto-repara.
    /// </summary>
    private void UpdateClassicLinkWatchdog(AudioSnapshot snap, DateTime now)
    {
        if (_classicLink is null || !_classicLink.Available || _classicLink.IsConnected is null)
            return;

        bool connected = _classicLink.IsConnected.Value;

        if (_classicWasConnected.HasValue && connected != _classicWasConnected.Value)
        {
            if (connected)
                _log.Add(LogLevel.Good, "Enlace Bluetooth clásico restablecido.");
            else
                _log.Add(LogLevel.Warn, "Enlace Bluetooth clásico perdido.");
            _classicWasConnected = connected;
        }
        else if (!_classicWasConnected.HasValue)
        {
            _classicWasConnected = connected;
        }

        if (connected)
        {
            _classicLostSince = null;
            _classicAnnounced = false;
            return;
        }

        if (_repairing)
            return;

        if (!_classicLostSince.HasValue)
        {
            _classicLostSince = now;
            _classicAnnounced = false;
        }

        // Solo importa si Windows sigue dando el endpoint por activo y el altavoz
        // responde por BLE: ahí la app mostraría "todo bien" y el usuario no oye nada.
        if (!snap.Z407Active || !_ble.IsReady)
            return;

        if (!_classicAnnounced)
        {
            _classicAnnounced = true;
            _lastClassicLog = now;
            _log.Add(LogLevel.Warn,
                "El Z407 figura activo en Windows, pero el enlace Bluetooth clásico está caído (audio mudo).");
        }

        if (!_settings.AutoHeal)
            return;

        if ((now - _classicLostSince.Value).TotalSeconds >= 3 &&
            (now - _lastHealAttempt).TotalSeconds >= 35 &&
            _healAttempts < 3)
        {
            _log.Add(LogLevel.Warn, "Enlace clásico caído con el endpoint activo: auto-reparando.");
            _ = RunRepairAsync(auto: true);
        }
    }

    /// <summary>
    /// El Z407 puede quedarse "mudo" con el enlace A2DP conectado y Windows
    /// reproduciendo (entrada equivocada o amplificador dormido). Windows lo da
    /// todo por bueno, así que reafirmamos la entrada Bluetooth en el primer
    /// sonido tras un silencio largo, sin reiniciar el perfil ni tocar el volumen.
    /// </summary>
    private void UpdateSilenceWatchdog(AudioSnapshot snap, DateTime now)
    {
        if (!snap.Z407Active || snap.Z407EndpointId is null)
            return;

        bool hasSignal = CoreAudioService.TryGetPeak(snap.Z407EndpointId, out float peak) && peak > 0.02f;
        if (!hasSignal)
            return;

        if ((now - _lastZ407SoundAt).TotalMinutes >= 10 &&
            (now - _lastInputNudgeAt).TotalMinutes >= 10 &&
            snap.Z407IsDefault && _ble.IsReady && !_repairing &&
            string.Equals(_selectedInput, "bluetooth", StringComparison.OrdinalIgnoreCase))
        {
            _lastInputNudgeAt = now;
            _ = NudgeBluetoothInputAsync("Primer audio tras un silencio largo: entrada Bluetooth reafirmada.");
        }

        _lastZ407SoundAt = now;
    }

    private async Task NudgeBluetoothInputAsync(string reason)
    {
        try
        {
            if (!_ble.IsReady)
                return;

            if (await _ble.InputBluetoothAsync())
                _log.Add(LogLevel.Info, reason);
        }
        catch
        {
            // el aviso es best-effort; la reparación completa sigue disponible
        }
    }

    private async void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume)
            return;

        // Tras suspender, Windows puede dejar el enlace "conectado" pero mudo.
        _lastZ407SoundAt = DateTime.MinValue;
        _lastInputNudgeAt = DateTime.MinValue;
        _ = Dispatcher.BeginInvoke(new Action(() => { _ = ResumeAudioCheckAsync(); }));
    }

    private async Task ResumeAudioCheckAsync()
    {
        try
        {
            await Task.Delay(2500);
            var snap = CoreAudioService.GetSnapshot();
            if (snap.Z407Active && snap.Z407IsDefault && _ble.IsReady &&
                string.Equals(_selectedInput, "bluetooth", StringComparison.OrdinalIgnoreCase))
            {
                _lastInputNudgeAt = DateTime.Now;
                _lastZ407SoundAt = DateTime.Now;
                await NudgeBluetoothInputAsync("Equipo reanudado: entrada Bluetooth reafirmada.");
            }
        }
        catch
        {
            // vigilancia opcional
        }
    }

    private void UpdateAudioUi(AudioSnapshot snap)
    {
        // Chips laterales
        A2dpChip.Background = Brushes.Transparent;
        DefaultChip.Background = Brushes.Transparent;

        if (snap.Z407Active)
        {
            A2dpDot.Fill = Res("GoodBrush");
            A2dpChipText.Text = "A2DP activo";
            A2dpChipText.Foreground = Res("GoodBrush");
        }
        else
        {
            A2dpDot.Fill = Res("DangerBrush");
            A2dpChipText.Text = "A2DP caído";
            A2dpChipText.Foreground = Res("DangerBrush");
        }

        if (snap.Z407IsDefault)
        {
            DefaultDot.Fill = Res("AccentBrush");
            DefaultChipText.Text = "Salida Z407";
            DefaultChipText.Foreground = Res("AccentBrush");
        }
        else
        {
            DefaultDot.Fill = Res("DimBrush");
            DefaultChipText.Text = "Otra salida";
            DefaultChipText.Foreground = Res("MutedBrush");
        }

        // Diagnóstico
        A2dpStateText.Text = snap.Z407Active ? "Activo" : (_repairing ? "Reiniciando…" : "Inactivo");
        A2dpStateText.Foreground = snap.Z407Active ? Res("GoodBrush") : (_repairing ? Res("AccentBrush") : Res("DangerBrush"));

        DefaultStateText.Text = snap.Z407IsDefault ? "Z407" : "Otro dispositivo";
        DefaultStateText.Foreground = snap.Z407IsDefault ? Res("GoodBrush") : Res("AccentBrush");
        DefaultStateText.ToolTip = snap.DefaultName;

        DropsText.Text = _dropsToday.ToString();
        DropsText.Foreground = _dropsToday > 0 ? Res("AccentBrush") : Res("TextBrush");
        LastDropText.Text = _lastDropAt?.ToString("HH:mm:ss") ?? "—";

        if (_repairing)
        {
            AudioStateBadge.Background = Res("AccentSoftBrush");
            AudioStateText.Text = "REPARANDO";
            AudioStateText.Foreground = Res("AccentBrush");
        }
        else if (snap.Z407Active)
        {
            AudioStateBadge.Background = Res("GoodSoftBrush");
            AudioStateText.Text = "ESTABLE";
            AudioStateText.Foreground = Res("GoodBrush");
        }
        else
        {
            AudioStateBadge.Background = Res("DangerSoftBrush");
            AudioStateText.Text = "CAÍDO";
            AudioStateText.Foreground = Res("DangerBrush");
        }

        // Salida del PC
        DefaultNameText.Text = snap.DefaultName;
        DefaultNameSub.Text = snap.Z407IsDefault
            ? "Z407 · salida predeterminada de Windows"
            : "Salida predeterminada de Windows";

        if (snap.Z407IsDefault)
        {
            BtnDefaultOutput.Content = "Salida activa";
            BtnDefaultOutput.IsEnabled = false;
        }
        else if (snap.Z407Active)
        {
            BtnDefaultOutput.Content = "Usar Z407";
            BtnDefaultOutput.IsEnabled = true;
        }
        else
        {
            BtnDefaultOutput.Content = "Z407 desconectado";
            BtnDefaultOutput.IsEnabled = false;
        }

        // Volumen real del PC
        int pcVol = (int)Math.Round(snap.MasterVolume * 100);
        if (!PcVolumeSlider.IsMouseCaptureWithin && !_updatingUi)
        {
            _updatingUi = true;
            PcVolumeSlider.Value = pcVol;
            PcVolumeSlider.IsEnabled = snap.DefaultEndpointId is not null;
            _updatingUi = false;
        }
        PcVolumeText.Text = $"{pcVol}%";
        PcMuteIcon.Text = snap.Muted ? "\uE74F" : "\uE767";
        PcMuteIcon.Foreground = snap.Muted ? Res("DangerBrush") : Res("TextBrush");
        BtnPcMute.ToolTip = snap.Muted ? "Quitar silencio del PC" : "Silenciar salida del PC";

        // Volumen real del Z407 (endpoint A2DP, AVRCP Absolute Volume).
        if (snap.Z407Active)
        {
            int realPercent = (int)Math.Round(snap.Z407Volume * 100);
            if (realPercent != _selectedVolume)
            {
                _selectedVolume = realPercent;
                SaveSettings();
            }
            VolumeSourceDot.Fill = Res("GoodBrush");
            VolumeSourceText.Text = "En vivo · AVRCP";
            VolumeSourceText.Foreground = Res("GoodBrush");
            VolumeSourceText.ToolTip = "Leído del volumen real del altavoz a través de Windows (AVRCP).";
        }
        else
        {
            VolumeSourceDot.Fill = Res("DimBrush");
            VolumeSourceText.Text = "Sin lectura · estimado";
            VolumeSourceText.Foreground = Res("MutedBrush");
            VolumeSourceText.ToolTip = "El perfil A2DP está inactivo; se muestra el último nivel conocido.";
        }
        UpdateVolumeUi();
    }

    private void UpdateVolumeUi()
    {
        float scalar = _snapshot.Z407Active
            ? _snapshot.Z407Volume
            : _selectedVolume / 100f;

        double target = Math.Clamp(scalar, 0f, 1f) * 32.0;
        if (_volumeAnimTimer is { IsEnabled: true } && Math.Abs(target - _targetStep) < 0.02)
            return;
        if (Math.Abs(target - _shownStep) < 0.02)
        {
            _shownStep = target;
            _targetStep = target;
            RenderVolume(_shownStep);
            return;
        }

        _volFromStep = _shownStep;
        _volToStep = target;
        _targetStep = target;
        _volAnimStart = DateTime.UtcNow;

        if (_volumeAnimTimer is null)
        {
            _volumeAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            _volumeAnimTimer.Tick += (_, __) => StepVolumeAnimation();
        }
        _volumeAnimTimer.Start();
    }

    private void StepVolumeAnimation()
    {
        const double durationMs = 380.0;
        double t = Math.Clamp((DateTime.UtcNow - _volAnimStart).TotalMilliseconds / durationMs, 0, 1);
        // easeOutCubic para que frene suave al llegar al nivel real
        double eased = 1 - Math.Pow(1 - t, 3);
        _shownStep = _volFromStep + (_volToStep - _volFromStep) * eased;
        RenderVolume(_shownStep);
        if (t >= 1)
        {
            _shownStep = _volToStep;
            _volumeAnimTimer?.Stop();
        }
    }

    private void RenderVolume(double step)
    {
        step = Math.Clamp(step, 0, 32);
        int percent = (int)Math.Round(step / 32.0 * 100);
        int lit = (int)Math.Round(step);

        SpeakerVolumeText.Text = percent.ToString();
        VolumeStepText.Text = $"{lit} / 32";

        var accent = Res("AccentBrush");
        for (int i = 0; i < _volumeSegments.Count; i++)
            _volumeSegments[i].Background = i < lit ? accent : _dimSegBrush;

        DialArc.Data = BuildArc(new Point(95, 95), 82, 135, Math.Max(0.05, 270.0 * step / 32.0));
    }

    private void UpdateBassUi()
    {
        BassValueText.Text = $"{_selectedBass} / 16";
        var accent = Res("AccentBrush");
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        for (int i = 0; i < _bassSegments.Count; i++)
        {
            bool lit = i < _selectedBass;
            _bassSegments[i].Background = lit ? accent : _dimSegBrush;

            if (lit && i >= _lastBassLit && _bassSegments[i].RenderTransform is ScaleTransform st)
            {
                var grow = new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(320))
                {
                    BeginTime = TimeSpan.FromMilliseconds((i - Math.Max(0, _lastBassLit)) * 22),
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
                };
                st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            }
        }
        _lastBassLit = _selectedBass;
    }

    private void UpdateSelectedInputUi()
    {
        _updatingUi = true;
        try
        {
            InputBt.IsChecked = _selectedInput == "bluetooth";
            InputAux.IsChecked = _selectedInput == "aux";
            InputUsb.IsChecked = _selectedInput == "usb";
        }
        finally
        {
            _updatingUi = false;
        }
    }

    // ── Estado BLE ──────────────────────────────────────────────────────────
    private void OnBleStateChanged()
    {
        Dispatcher.BeginInvoke(new Action(UpdateBleUi));
    }

    private void UpdateBleUi()
    {
        var state = _ble.State;
        if (state == BleState.Ready && !_ble.IsReady)
            state = BleState.Disconnected;

        bool ready = _ble.IsReady;
        _lastBleState = state;

        switch (state)
        {
            case BleState.Ready:
                StatusDot.Fill = Res("GoodBrush");
                BleStatusText.Text = "Z407 en línea";
                BleDetailText.Text = $"{_ble.DeviceName} · GATT fdc2 listo";
                RssiText.Text = _ble.LastRssi != 0 ? $"{_ble.LastRssi} dBm" : "—";
                break;
            case BleState.Scanning:
                StatusDot.Fill = Res("AccentBrush");
                BleStatusText.Text = "Buscando Z407…";
                BleDetailText.Text = "Escaneando anuncios Bluetooth LE del altavoz.";
                RssiText.Text = "—";
                break;
            case BleState.Connecting:
                StatusDot.Fill = Res("AccentBrush");
                BleStatusText.Text = "Conectando…";
                BleDetailText.Text = "Abriendo el servicio GATT del Z407.";
                RssiText.Text = "—";
                break;
            case BleState.Handshaking:
                StatusDot.Fill = Res("AccentBrush");
                BleStatusText.Text = "Activando control…";
                BleDetailText.Text = "Negociando el protocolo remoto (8405 → 8400).";
                RssiText.Text = "—";
                break;
            default:
                StatusDot.Fill = Res("DangerBrush");
                BleStatusText.Text = "Sin conexión BLE";
                BleDetailText.Text = "El altavoz no responde. Reintentando automáticamente…";
                RssiText.Text = "—";
                break;
        }

        // Botones que dependen del enlace BLE
        foreach (var control in new Control[]
                 {
                     BtnVolUp, BtnVolDown, BtnSpkPlay, BtnSpkPrev, BtnSpkNext,
                     BtnBassUp, BtnBassDown, BtnPair, InputBt, InputAux, InputUsb
                 })
        {
            if (control.IsEnabled != ready)
                control.IsEnabled = ready;
        }

        if (ready)
        {
            var cached = _ble.CachedAddressHex;
            if (!string.IsNullOrEmpty(cached) &&
                !string.Equals(cached, _settings.CachedBleAddress, StringComparison.OrdinalIgnoreCase))
            {
                _settings.CachedBleAddress = cached;
                SettingsService.Save(_settings);
            }
        }
    }

    private void UpdateRepairUi()
    {
        BtnRepair.IsEnabled = !_repairing;
        RepairText.Text = _repairing ? "REPARANDO…" : "REPARAR AUDIO";
        RepairIcon.Text = _repairing ? "\uE895" : "\uE72C";
    }

    // ── Diagnóstico de energía ──────────────────────────────────────────────
    private void RefreshPowerUi()
    {
        RefreshRadioPowerUi();
        RefreshUsbPowerUi();
    }

    private void RefreshRadioPowerUi()
    {
        _radioPower = BluetoothRadioPower.Read();
        if (!_radioPower.Supported)
        {
            RadioPowerText.Text = "Ahorro de energía Bluetooth: no disponible";
            RadioPowerText.Foreground = Res("MutedBrush");
            BtnRadioPower.IsEnabled = false;
            BtnRadioPower.Content = "Cambiar";
            return;
        }

        if (_radioPower.PowerSavingEnabled)
        {
            RadioPowerText.Text = "Ahorro de energía Bluetooth: activado";
            RadioPowerText.Foreground = Res("AccentBrush");
            BtnRadioPower.Content = "Desactivar";
        }
        else
        {
            RadioPowerText.Text = "Ahorro de energía Bluetooth: desactivado";
            RadioPowerText.Foreground = Res("GoodBrush");
            BtnRadioPower.Content = "Reactivar";
        }
        BtnRadioPower.IsEnabled = true;
    }

    private void RefreshUsbPowerUi()
    {
        var enabled = PowerTweaks.IsUsbSelectiveSuspendEnabledAc();
        if (enabled is null)
        {
            UsbPowerText.Text = "Suspensión selectiva USB: no disponible";
            UsbPowerText.Foreground = Res("MutedBrush");
            BtnUsbPower.IsEnabled = false;
            return;
        }

        if (enabled.Value)
        {
            UsbPowerText.Text = "Suspensión selectiva USB: activada";
            UsbPowerText.Foreground = Res("AccentBrush");
            BtnUsbPower.Content = "Desactivar";
        }
        else
        {
            UsbPowerText.Text = "Suspensión selectiva USB: desactivada";
            UsbPowerText.Foreground = Res("GoodBrush");
            BtnUsbPower.Content = "Reactivar";
        }
        BtnUsbPower.IsEnabled = true;
    }

    // ── Reparación A2DP ─────────────────────────────────────────────────────
    private async Task RunRepairAsync(bool auto)
    {
        if (_repairing)
            return;

        _repairing = true;
        _lastHealAttempt = DateTime.Now;
        _healAttempts++;
        UpdateRepairUi();

        _log.Add(LogLevel.Info, auto
            ? "Auto-reparación: reiniciando el perfil A2DP…"
            : "Reparación manual: reiniciando el perfil A2DP…");

        try
        {
            var info = BluetoothAudioRepair.ReadLinkInfo();
            if (info.Address == 0)
            {
                _log.Add(LogLevel.Error, "No se encontró el dispositivo A2DP del Z407 en el registro de Bluetooth.");
                return;
            }

            var result = await BluetoothAudioRepair.CycleA2dpAsync(
                info.Address,
                allowElevation: !auto,
                status: msg => _log.Add(LogLevel.Info, msg));

            if (!result.Success)
            {
                _log.Add(LogLevel.Error, result.Message);
                if (result.AccessDenied && auto)
                {
                    _healAttempts = 3;
                    _log.Add(LogLevel.Info, "La auto-reparación necesita permisos; pulsa REPARAR AUDIO para elevarla.");
                }
                return;
            }

            _log.Add(LogLevel.Info, result.Message);

            bool active = false;
            AudioSnapshot snap = _snapshot;
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(500);
                snap = CoreAudioService.GetSnapshot();
                if (snap.Z407Active)
                {
                    active = true;
                    break;
                }
            }

            if (active)
            {
                if (_ble.IsReady)
                {
                    // Asegura que el altavoz esté en entrada Bluetooth tras reconectar.
                    await _ble.InputBluetoothAsync();
                    _selectedInput = "bluetooth";
                    SaveSettings();
                    UpdateSelectedInputUi();
                    await Task.Delay(250);
                }

                if (_settings.RestoreDefaultOutput && snap.Z407EndpointId is not null)
                {
                    if (!CoreAudioService.TrySetDefaultOutput(snap.Z407EndpointId))
                        _log.Add(LogLevel.Warn, "A2DP volvió, pero Windows no permitió fijar la salida predeterminada.");
                }

                _droppedAt = null;
                _healAttempts = 0;
                _restoreDefaultAfterDrop = false;
                _log.Add(LogLevel.Good, "Audio del Z407 restaurado.");
            }
            else
            {
                _log.Add(LogLevel.Warn,
                    "A2DP todavía no vuelve. Comprueba que el Z407 esté encendido y en modo Bluetooth.");
            }
        }
        catch (Exception ex)
        {
            _log.Add(LogLevel.Error, $"La reparación falló: {ex.Message}");
        }
        finally
        {
            _repairing = false;
            UpdateRepairUi();
            _ = RefreshAsync();
        }
    }

    // ── Comandos del Z407 ───────────────────────────────────────────────────
    private async Task SendVolumeAsync(bool up)
    {
        bool ok = up ? await _ble.VolumeUpAsync() : await _ble.VolumeDownAsync();
        if (!ok) return;

        // El Z407 mueve su volumen real y Windows lo refleja vía AVRCP; releemos
        // el endpoint para mostrar el nivel exacto en lugar de suponerlo.
        await Task.Delay(350);
        var snap = CoreAudioService.GetSnapshot();
        _snapshot = snap;
        if (snap.Z407Active)
            _selectedVolume = (int)Math.Round(snap.Z407Volume * 100);
        else
            _selectedVolume = Math.Clamp(_selectedVolume + (up ? 3 : -3), 0, 100);
        SaveSettings();
        UpdateVolumeUi();
    }

    private async Task SendBassAsync(bool up)
    {
        bool ok = up ? await _ble.BassUpAsync() : await _ble.BassDownAsync();
        if (!ok) return;

        _selectedBass = Math.Clamp(_selectedBass + (up ? 1 : -1), 0, 16);
        SaveSettings();
        UpdateBassUi();
    }

    private async Task SetBassExtremeAsync(bool max)
    {
        // Lleva el dial de graves al tope real y fija ahí el origen de la escala.
        bool ok = true;
        string cmd = max ? "8000" : "8001";
        for (int i = 0; i < 20 && ok; i++)
        {
            ok = await _ble.SendCommandAsync(cmd);
            await Task.Delay(30);
        }
        if (!ok)
        {
            _log.Add(LogLevel.Warn, "No se pudo mover el dial de graves (BLE no disponible).");
            return;
        }

        _selectedBass = max ? 16 : 0;
        SaveSettings();
        UpdateBassUi();
        _log.Add(LogLevel.Good, max
            ? "Graves fijados al máximo real: escala calibrada en 16/16."
            : "Graves fijados al mínimo real: escala calibrada en 0/16.");
    }

    private async Task SendSpeakerPlayPauseAsync()
    {
        if (await _ble.PlayPauseAsync())
        {
            _speakerPlaying = !_speakerPlaying;
            SpkPlayIcon.Text = _speakerPlaying ? "\uE769" : "\uE768";
            _log.Add(LogLevel.Info, _speakerPlaying ? "Z407: reproduciendo." : "Z407: pausado.");
        }
    }

    private async Task SetInputAsync(string tag)
    {
        bool ok = tag switch
        {
            "aux" => await _ble.InputAuxAsync(),
            "usb" => await _ble.InputUsbAsync(),
            _ => await _ble.InputBluetoothAsync()
        };

        if (!ok)
        {
            UpdateSelectedInputUi();
            return;
        }

        _selectedInput = tag;
        SaveSettings();
        var label = tag switch { "aux" => "AUX (línea 3.5 mm)", "usb" => "USB", _ => "Bluetooth" };
        _log.Add(LogLevel.Info, $"Entrada del Z407 cambiada a {label}.");
    }

    private void SaveSettings()
    {
        _settings.SpeakerVolume = _selectedVolume;
        _settings.BassLevel = _selectedBass;
        _settings.LastInput = _selectedInput;
        if (!string.IsNullOrEmpty(_ble.CachedAddressHex))
            _settings.CachedBleAddress = _ble.CachedAddressHex;
        SettingsService.Save(_settings);
    }

    // ── Handlers de ventana ─────────────────────────────────────────────────
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        // WindowChrome gestiona el área maximizada; no requiere ajustes extra.
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.CloseToTray)
            HideToTray(showHint: true);
        else
            ExitApp();
    }

    private void BtnPair_Click(object sender, RoutedEventArgs e)
    {
        _ = PairAsync();
    }

    private async Task PairAsync()
    {
        if (await _ble.BluetoothPairAsync())
            _log.Add(LogLevel.Info, "Modo de emparejamiento Bluetooth activado en el Z407.");
    }

    private async void BtnVolUp_Click(object sender, RoutedEventArgs e) => await SendVolumeAsync(true);
    private async void BtnVolDown_Click(object sender, RoutedEventArgs e) => await SendVolumeAsync(false);
    private async void BtnBassUp_Click(object sender, RoutedEventArgs e) => await SendBassAsync(true);
    private async void BtnBassDown_Click(object sender, RoutedEventArgs e) => await SendBassAsync(false);
    private async void BtnBassMin_Click(object sender, RoutedEventArgs e)
    {
        BtnBassMin.IsEnabled = false;
        try { await SetBassExtremeAsync(false); }
        finally { BtnBassMin.IsEnabled = true; }
    }

    private async void BtnBassMax_Click(object sender, RoutedEventArgs e)
    {
        BtnBassMax.IsEnabled = false;
        try { await SetBassExtremeAsync(true); }
        finally { BtnBassMax.IsEnabled = true; }
    }
    private async void BtnSpkPlay_Click(object sender, RoutedEventArgs e) => await SendSpeakerPlayPauseAsync();

    private async void BtnSpkPrev_Click(object sender, RoutedEventArgs e)
    {
        if (await _ble.PrevTrackAsync())
            _log.Add(LogLevel.Info, "Z407: pista anterior.");
    }

    private async void BtnSpkNext_Click(object sender, RoutedEventArgs e)
    {
        if (await _ble.NextTrackAsync())
            _log.Add(LogLevel.Info, "Z407: pista siguiente.");
    }

    private async void Input_Checked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _updatingUi || sender is not RadioButton rb || rb.Tag is not string tag)
            return;
        await SetInputAsync(tag);
    }

    private async void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _updatingUi)
            return;

        _settings.AutoHeal = ToggleAutoHeal.IsChecked == true;
        _settings.RestoreDefaultOutput = ToggleRestoreDefault.IsChecked == true;
        SettingsService.Save(_settings);
        _log.Add(LogLevel.Info,
            $"Preferencias: auto-reparar {( _settings.AutoHeal ? "ON" : "OFF")}, devolver salida {( _settings.RestoreDefaultOutput ? "ON" : "OFF")}.");
        await Task.CompletedTask;
    }

    private void BtnRepair_Click(object sender, RoutedEventArgs e)
    {
        _ = RunRepairAsync(auto: false);
    }

    private void BtnDefaultOutput_Click(object sender, RoutedEventArgs e)
    {
        var snap = CoreAudioService.GetSnapshot();
        if (!snap.Z407Active || snap.Z407EndpointId is null)
        {
            _log.Add(LogLevel.Warn, "El Z407 no está activo como salida de audio.");
            return;
        }

        if (CoreAudioService.TrySetDefaultOutput(snap.Z407EndpointId))
            _log.Add(LogLevel.Good, "Z407 fijado como salida predeterminada de Windows.");
        else
            _log.Add(LogLevel.Warn, "Windows no permitió cambiar la salida predeterminada.");

        _ = RefreshAsync();
    }

    // ── Controles del PC ────────────────────────────────────────────────────
    private void BtnPcMute_Click(object sender, RoutedEventArgs e)
    {
        if (CoreAudioService.TrySetMute(!_snapshot.Muted))
            _ = RefreshAsync();
    }

    private void PcVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _updatingUi)
            return;

        int value = (int)Math.Round(e.NewValue);
        PcVolumeText.Text = $"{value}%";
        CoreAudioService.TrySetMasterVolume((float)(value / 100.0));
    }

    private async void PcMedia_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag)
            return;

        bool handled = false;
        if (_media.Current.HasSession)
        {
            handled = tag switch
            {
                "prev" => await _media.PreviousAsync(),
                "next" => await _media.NextAsync(),
                _ => await _media.TogglePlayPauseAsync()
            };
        }

        // Sin sesión SMTC (o control no soportado): teclas multimedia clásicas.
        if (!handled)
        {
            switch (tag)
            {
                case "prev": MediaKeys.PrevTrack(); break;
                case "next": MediaKeys.NextTrack(); break;
                default: MediaKeys.PlayPause(); break;
            }
        }

        await Task.Delay(180);
        await _media.RefreshAsync();
        UpdateMediaUi();
    }

    private void BtnRadioPower_Click(object sender, RoutedEventArgs e)
    {
        _ = ToggleRadioPowerAsync();
    }

    private async Task ToggleRadioPowerAsync()
    {
        if (!_radioPower.Supported || _radioPowerChanging)
            return;

        _radioPowerChanging = true;
        BtnRadioPower.IsEnabled = false;
        BtnRadioPower.Content = "Aplicando…";

        try
        {
            bool newValue = !_radioPower.PowerSavingEnabled;
            var (ok, error) = await BluetoothRadioPower.SetElevatedAsync(newValue);
            if (!ok)
            {
                _log.Add(LogLevel.Error, error);
                return;
            }

            if (newValue)
                _log.Add(LogLevel.Warn, "Ahorro de energía Bluetooth reactivado (puede causar microcortes).");
            else
                _log.Add(LogLevel.Good, "Ahorro de energía Bluetooth desactivado: el radio no se dormirá.");
        }
        finally
        {
            _radioPowerChanging = false;
            RefreshPowerUi();
        }
    }

    private void BtnUsbPower_Click(object sender, RoutedEventArgs e)
    {
        var current = PowerTweaks.IsUsbSelectiveSuspendEnabledAc();
        if (current is null) return;

        bool newValue = !current.Value;
        if (!PowerTweaks.SetUsbSelectiveSuspendAc(newValue))
        {
            _log.Add(LogLevel.Error, "Windows no permitió cambiar el plan de energía.");
            return;
        }

        if (newValue)
        {
            _log.Add(LogLevel.Warn, "Suspensión selectiva USB reactivada en el plan de energía.");
        }
        else
        {
            _log.Add(LogLevel.Good, "Suspensión selectiva USB desactivada en AC.");
            _log.Add(LogLevel.Info, "Si el enlace sigue inestable, reconecta el Z407 una vez.");
        }
        RefreshPowerUi();
    }

    // ── Diagnóstico / log ───────────────────────────────────────────────────
    private void RefreshRecentLogs()
    {
        _recentLogs.Clear();
        foreach (var entry in _log.Entries.Take(7))
            _recentLogs.Add(entry);
    }

    private void BtnCopyDiag_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Z407 Studio v{AppVersion()} — diagnóstico");
        sb.AppendLine($"Fecha: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Sistema: {RuntimeInformation.OSDescription}");
        sb.AppendLine($"BLE: estado={_ble.State} ready={_ble.IsReady} dir={_ble.CachedAddressHex ?? "—"} rssi={_ble.LastRssi}");
        sb.AppendLine($"A2DP activo={_snapshot.Z407Active} endpoint={_snapshot.Z407EndpointId ?? "—"}");
        sb.AppendLine($"Volumen real Z407 (AVRCP)={(_snapshot.Z407Active ? _snapshot.Z407Volume.ToString("0.000") + $" ({Math.Round(_snapshot.Z407Volume * 32)}/32 pasos)" : "sin lectura")}");
        sb.AppendLine($"Graves estimados={_selectedBass}/16 (el Z407 no informa graves por BLE)");
        sb.AppendLine($"Salida predeterminada: {_snapshot.DefaultName} ({( _snapshot.Z407IsDefault ? "Z407" : "otra")})");
        sb.AppendLine($"A2DP clásico: dir={_linkInfo.AddressHex} ConnectionCount={_linkInfo.ConnectionCount}");
        sb.AppendLine($"Caídas hoy: {_dropsToday}; última: {_lastDropAt?.ToString("HH:mm:ss") ?? "—"}");
        sb.AppendLine($"Desvío de salida predeterminada activo={_defaultDriftSince.HasValue}; enlace clásico={( _classicLink?.IsConnected?.ToString() ?? "sin lectura")}; enlace clásico caído desde={_classicLostSince?.ToString("HH:mm:ss") ?? "—"}");
        sb.AppendLine($"Suspensión selectiva USB AC: {PowerTweaks.IsUsbSelectiveSuspendEnabledAc()}");
        sb.AppendLine(_radioPower.Supported
            ? $"Ahorro de energía Bluetooth: {(_radioPower.PowerSavingEnabled ? "activado" : "desactivado")} ({_radioPower.DeviceName})"
            : "Ahorro de energía Bluetooth: no disponible");
        sb.AppendLine($"AutoHeal={_settings.AutoHeal} RestoreDefault={_settings.RestoreDefaultOutput}");
        var media = _media.Current;
        sb.AppendLine(media.HasSession
            ? $"Multimedia: '{media.Title}' — {media.Subtitle} ({(media.IsPlaying ? "reproduciendo" : "en pausa")})"
            : "Multimedia: sin sesión SMTC activa");
        sb.AppendLine($"Visualizador loopback: capturando={_spectrum.IsCapturing} formato={_spectrum.FormatInfo}");
        sb.AppendLine();
        sb.Append(_log.BuildPlainText());

        try
        {
            Clipboard.SetText(sb.ToString());
            _log.Add(LogLevel.Info, "Diagnóstico copiado al portapapeles.");
        }
        catch (Exception ex)
        {
            _log.Add(LogLevel.Warn, $"No se pudo copiar el diagnóstico: {ex.Message}");
        }
    }

    private void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ActivityLog.LogFolder,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _log.Add(LogLevel.Warn, $"No se pudo abrir la carpeta de registros: {ex.Message}");
        }
    }
}
