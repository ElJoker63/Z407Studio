using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Z407Control.Services;

namespace Z407Control;

public partial class UpdateDialog : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly UpdateInfo _info;
    private bool _busy;
    private bool _completed;

    /// <summary>El usuario eligió "Más tarde" o cerró el aviso sin instalar.</summary>
    public event Action<UpdateInfo>? Postponed;

    /// <summary>La actualización está verificada y el script de reemplazo ya está lanzado.</summary>
    public event Action? RestartRequested;

    public UpdateDialog(UpdateInfo info)
    {
        _info = info;
        InitializeComponent();

        var current = UpdateService.CurrentVersion;
        VersionText.Text = $"v{current.Major}.{current.Minor}.{current.Build}  →  {info.Tag}";
        MetaText.Text = info.Size > 0
            ? $"{FormatSize(info.Size)} · {info.PublishedAtUtc.ToLocalTime():dd/MM/yyyy}"
            : $"Publicada el {info.PublishedAtUtc.ToLocalTime():dd/MM/yyyy}";
        NotesText.Text = string.IsNullOrWhiteSpace(info.Notes)
            ? "Esta versión no incluye notas de cambios."
            : info.Notes.Trim();
        StatusText.Text = $"Se descargará Z407Studio.exe ({FormatSize(info.Size)}) y se verificará su SHA-256 antes de instalar.";

        SourceInitialized += OnSourceInitialized;
        PreviewKeyDown += OnPreviewKeyDown;
        Closing += OnClosing;
        Loaded += (_, __) =>
        {
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
        }
        catch
        {
            // estética opcional
        }
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private static string FormatSize(long bytes)
    {
        return bytes > 0 ? $"{bytes / (1024.0 * 1024.0):0.0} MB" : "tamaño desconocido";
    }

    private void SetStatus(string text, string colorKey = "MutedBrush")
    {
        StatusText.Text = text;
        StatusText.Foreground = Res(colorKey);
    }

    private void SetProgress(double fraction)
    {
        ProgressScale.ScaleX = Math.Clamp(fraction, 0d, 1d);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        InstallButton.IsEnabled = !busy;
        LaterButton.IsEnabled = !busy;
        CloseBtn.IsEnabled = !busy;
        ReleaseButton.IsEnabled = !busy;
        InstallButton.Content = busy ? "Actualizando…" : "Actualizar ahora";
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        SetBusy(true);
        SetProgress(0);
        SetStatus("Conectando con GitHub…");

        using var cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<double>(p =>
            {
                SetProgress(p);
                SetStatus($"Descargando actualización… {p * 100:0} %");
            });

            var exePath = await UpdateService.DownloadAndVerifyAsync(
                _info,
                progress,
                stage => Dispatcher.BeginInvoke(new Action(() => SetStatus(stage))),
                cts.Token);

            SetProgress(1);
            SetStatus("Actualización verificada. Reiniciando Z407 Studio…", "GoodBrush");
            UpdateService.StartApplyAndRestart(exePath);

            _completed = true;
            Close();
            RestartRequested?.Invoke();
        }
        catch (Exception ex)
        {
            SetBusy(false);
            SetProgress(0);
            SetStatus($"No se pudo actualizar: {ex.Message} Puedes reintentar o descargarla desde GitHub.", "DangerBrush");
        }
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy)
            Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy)
            Close();
    }

    private void Release_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_info.HtmlUrl))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(_info.HtmlUrl) { UseShellExecute = true });
        }
        catch
        {
            // sin navegador disponible
        }
    }

    private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_busy)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_busy && !_completed)
        {
            e.Cancel = true;
            return;
        }

        if (!_completed)
            Postponed?.Invoke(_info);
    }
}
