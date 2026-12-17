using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Z407Control.Services;

/// <summary>Prueba de sincronización AVRCP: volumen real del Z407 vía endpoint A2DP.</summary>
public static class AvrcpProbe
{
    public static async Task RunAsync(string logPath)
    {
        var sb = new StringBuilder();
        void W(string s)
        {
            lock (sb) sb.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
        }

        string F(float v) => v.ToString("0.000000", CultureInfo.InvariantCulture);

        void Read(string label)
        {
            bool ok = CoreAudioService.TryReadZ407Volume(out var v, out var m);
            W($"{label}: ok={ok} vol={F(v)} step={Math.Round(v * 32f, 3)} muted={m}");
        }

        Read("initial Z407");
        foreach (var target in new[] { 1f, 0.5f, 0.25f, 0f, 0.75f })
        {
            bool set = CoreAudioService.TrySetZ407Volume(target);
            await Task.Delay(450);
            W($"set target={F(target)} ok={set}");
            Read("  readback");
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        using var ble = new Z407BleClient();
        ble.Log += (lvl, msg) => W($"[{lvl}] {msg}");
        var run = ble.RunAsync(cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(18);
        while (!ble.IsReady && DateTime.UtcNow < deadline)
            await Task.Delay(150);
        W($"BLE ready={ble.IsReady}");

        if (ble.IsReady)
        {
            async Task Sample(string label, int ms)
            {
                var end = DateTime.UtcNow.AddMilliseconds(ms);
                var line = new StringBuilder();
                while (DateTime.UtcNow < end)
                {
                    CoreAudioService.TryReadZ407Volume(out var sv, out var sm);
                    line.Append($"{F(sv)}{(sm ? "m" : "")} ");
                    await Task.Delay(150);
                }
                W($"{label}: {line}");
            }

            for (int round = 0; round < 2; round++)
            {
                CoreAudioService.TrySetZ407Volume(0.5f);
                await Task.Delay(1500);
                await Sample($"r{round} after set 0.5", 600);
                await ble.VolumeUpAsync();
                await Sample($"r{round} after BLE 8002 x1", 2400);
                await ble.VolumeDownAsync();
                await Sample($"r{round} after BLE 8003 x1", 2400);
                CoreAudioService.TrySetZ407Volume(0.75f);
                await Task.Delay(1500);
                await Sample($"r{round} after set 0.75", 600);
                await ble.VolumeUpAsync();
                await Sample($"r{round} after BLE 8002 x1 (from .75)", 2400);
                await ble.VolumeDownAsync();
                await Sample($"r{round} after BLE 8003 x1 (from .75)", 2400);
            }
        }

        cts.Cancel();
        try { await run; } catch { }
        W("done");
        File.WriteAllText(logPath, sb.ToString());
    }
}
