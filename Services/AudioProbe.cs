using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Z407Control.Services;

/// <summary>Instantánea de diagnóstico del estado de audio actual (sin tocar BLE).</summary>
public static class AudioProbe
{
    public static void Run(string logPath)
    {
        var sb = new StringBuilder();
        void W(string s) => sb.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
        string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);

        var snap = CoreAudioService.GetSnapshot();
        W($"Z407Active={snap.Z407Active} Z407IsDefault={snap.Z407IsDefault} DefaultName='{snap.DefaultName}'");
        W($"DefaultEndpointId={snap.DefaultEndpointId}");
        W($"Z407EndpointId={snap.Z407EndpointId}");
        W($"MasterVolume={F(snap.MasterVolume)} Muted={snap.Muted}");
        W($"Z407Volume={F(snap.Z407Volume)} Z407Muted={snap.Z407Muted}");
        W($"DefaultEndpointRegistryState={CoreAudioService.GetEndpointRegistryState(snap.DefaultEndpointId)}");
        W($"Z407EndpointRegistryState={CoreAudioService.GetEndpointRegistryState(snap.Z407EndpointId)}");
        var radioPower = BluetoothRadioPower.Read();
        W($"BluetoothRadioPowerSaving supported={radioPower.Supported} enabled={radioPower.PowerSavingEnabled} device='{radioPower.DeviceName}'");

        // Muestreo de picos durante 3 s para ver si Windows está enviando audio.
        float peakDefault = 0f, peakZ407 = 0f;
        bool anyPeakDefault = false, anyPeakZ407 = false;
        for (int i = 0; i < 15; i++)
        {
            if (CoreAudioService.TryGetPeak(snap.DefaultEndpointId, out var p1))
            {
                anyPeakDefault = true;
                if (p1 > peakDefault) peakDefault = p1;
            }
            if (CoreAudioService.TryGetPeak(snap.Z407EndpointId, out var p2))
            {
                anyPeakZ407 = true;
                if (p2 > peakZ407) peakZ407 = p2;
            }
            Thread.Sleep(200);
        }
        W($"PeakDefault(3s max) ok={anyPeakDefault} peak={F(peakDefault)}");
        W($"PeakZ407(3s max) ok={anyPeakZ407} peak={F(peakZ407)}");
        W("done");
        File.WriteAllText(logPath, sb.ToString());
    }
}
