using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Z407Control.Services;

namespace Z407Control;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\Z407Studio_SingleInstance";
    private const string ShowEventName = @"Local\Z407Studio_ShowWindow";
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--probe", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await RunProbeAsync();
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--gatt", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await GattProbe.RunAsync(Path.Combine(AppContext.BaseDirectory, "gatt.log"));
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--audio", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            AudioProbe.Run(Path.Combine(AppContext.BaseDirectory, "audio.log"));
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--spectrum", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var text = await AudioSpectrumService.ProbeAsync();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "spectrum.log"), text);
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--media", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var text = await MediaSessionService.ProbeAsync();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "media.log"), text);
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--update-check", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var text = await UpdateService.ProbeAsync();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "update.log"), text);
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--classic", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var text = await ClassicLinkMonitor.ProbeAsync(0xEC8193945B4EUL);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "classic.log"), text);
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--set-default", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var idx = Array.FindIndex(e.Args, a => a.Equals("--set-default", StringComparison.OrdinalIgnoreCase));
            var ok = idx + 1 < e.Args.Length && CoreAudioService.TrySetDefaultOutputByName(e.Args[idx + 1]);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "setdefault.log"), $"ok={ok} name={(idx + 1 < e.Args.Length ? e.Args[idx + 1] : "")}");
            Shutdown(ok ? 0 : 1);
            return;
        }

        if (e.Args.Contains("--avrcp", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await AvrcpProbe.RunAsync(Path.Combine(AppContext.BaseDirectory, "avrcp.log"));
            Shutdown(0);
            return;
        }

        if (e.Args.Contains("--repair-a2dp", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var code = await RunRepairHelperAsync(e.Args);
            Shutdown(code);
            return;
        }

        if (e.Args.Contains("--bt-radio-power", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(RunRadioPowerHelper(e.Args));
            return;
        }

        var startInTray = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);

        // Una sola instancia: dos conexiones BLE simultáneas compiten por el Z407.
        _instanceMutex = new Mutex(true, InstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!startInTray)
            {
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                    ev.Set();
                }
                catch { }
            }
            Shutdown(0);
            return;
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _ = Task.Run(() =>
        {
            try
            {
                while (_showEvent.WaitOne())
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (MainWindow is MainWindow w)
                            w.ShowFromTray();
                    }));
                }
            }
            catch { }
        });

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        if (startInTray)
            window.HideToTray(showHint: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _showEvent?.Set(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }

    private static async Task<int> RunRepairHelperAsync(string[] args)
    {
        try
        {
            var index = Array.FindIndex(args, a => a.Equals("--repair-a2dp", StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= args.Length)
                return 2;

            if (!ulong.TryParse(args[index + 1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var address))
                return 3;

            uint disable = BluetoothAudioRepair.SetA2dpServiceState(address, false, out _, out _);
            await Task.Delay(1300);
            uint enable = BluetoothAudioRepair.SetA2dpServiceState(address, true, out _, out _);
            return enable == 0 ? 0 : (int)enable;
        }
        catch
        {
            return 4;
        }
    }

    private static int RunRadioPowerHelper(string[] args)
    {
        try
        {
            var index = Array.FindIndex(args, a => a.Equals("--bt-radio-power", StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= args.Length)
                return 2;

            if (!int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw) ||
                (raw != 0 && raw != 1))
                return 3;

            bool enabled = raw == 1;
            bool ok = BluetoothRadioPower.SetPowerSaving(enabled, out var error);
            try
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "radio-power.log"),
                    $"enabled={enabled} ok={ok} error={error}");
            }
            catch
            {
                // log de diagnóstico opcional
            }

            return ok ? 0 : 4;
        }
        catch
        {
            return 5;
        }
    }

    private static async Task RunProbeAsync()
    {
        var logPath = Path.Combine(AppContext.BaseDirectory, "probe.log");
        var sb = new StringBuilder();
        sb.AppendLine($"probe start {DateTime.Now:O}");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = new Z407BleClient();
        client.Log += (lvl, msg) =>
        {
            lock (sb) sb.AppendLine($"[{lvl}] {msg}");
        };
        client.StateChanged += () =>
        {
            lock (sb) sb.AppendLine($"state={client.State} addr={client.CachedAddressHex} rssi={client.LastRssi}");
        };
        try
        {
            var run = client.RunAsync(cts.Token);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!client.IsReady && DateTime.UtcNow < deadline)
                await Task.Delay(200);
            sb.AppendLine($"ready={client.IsReady} address={client.CachedAddressHex} rssi={client.LastRssi}");
            if (client.IsReady)
            {
                sb.AppendLine("sending 8002...");
                var ok = await client.VolumeUpAsync();
                sb.AppendLine($"volume up ok={ok}");
                await Task.Delay(300);
                var ok2 = await client.VolumeDownAsync();
                sb.AppendLine($"volume down ok={ok2}");
            }

            var link = BluetoothAudioRepair.ReadLinkInfo();
            sb.AppendLine($"classic A2DP addr={link.AddressHex} count={link.ConnectionCount}");
            if (link.Address != 0)
            {
                bool found = BluetoothAudioRepair.TryFindClassicDevice(link.Address, out var name, out var err);
                sb.AppendLine($"classic find={found} name={name} err={err}");
            }

            sb.AppendLine("audio snapshot:");
            var snap = CoreAudioService.GetSnapshot();
            sb.AppendLine($"  Z407Active={snap.Z407Active} Z407IsDefault={snap.Z407IsDefault} DefaultName={snap.DefaultName} Vol={snap.MasterVolume:0.00} Muted={snap.Muted}");
            sb.AppendLine($"  Z407EndpointId={snap.Z407EndpointId}");
            sb.AppendLine($"  DefaultEndpointId={snap.DefaultEndpointId}");
            sb.AppendLine($"USB selective suspend AC={PowerTweaks.IsUsbSelectiveSuspendEnabledAc()}");
            var radioPower = BluetoothRadioPower.Read();
            sb.AppendLine($"Bluetooth radio power saving supported={radioPower.Supported} enabled={radioPower.PowerSavingEnabled} device='{radioPower.DeviceName}'");

            cts.Cancel();
            try { await run; } catch { }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"EX {ex.GetType().Name}: {ex.Message}");
        }
        File.WriteAllText(logPath, sb.ToString());
    }
}
