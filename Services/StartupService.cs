using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Z407Control.Services;

public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Z407Studio";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return false;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe) || !exe.EndsWith("Z407Studio.exe", StringComparison.OrdinalIgnoreCase))
                    return false;
                key.SetValue(ValueName, $"\"{exe}\" --tray");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Ajuste de energía responsable de que el radio Bluetooth USB de Intel
/// entre en suspensión selectiva y el enlace A2DP se caiga.
/// </summary>
public static class PowerTweaks
{
    private const string UsbSubgroup = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSelectiveSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    public static bool? IsUsbSelectiveSuspendEnabledAc()
    {
        try
        {
            using var schemes = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
            if (schemes?.GetValue("ActivePowerScheme") is not string active || active.Length == 0)
                return null;

            using var setting = schemes.OpenSubKey($@"{active}\{UsbSubgroup}\{UsbSelectiveSuspend}");
            if (setting?.GetValue("ACSettingIndex") is int ac)
                return ac != 0;

            // Si no existe el valor específico, aplica el valor por defecto del esquema (1 = habilitado).
            return true;
        }
        catch
        {
            return null;
        }
    }

    public static bool SetUsbSelectiveSuspendAc(bool enabled)
    {
        try
        {
            var value = enabled ? "1" : "0";
            Run("powercfg", $"/setacvalueindex SCHEME_CURRENT {UsbSubgroup} {UsbSelectiveSuspend} {value}");
            Run("powercfg", "/setactive SCHEME_CURRENT");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void Run(string file, string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi);
        p?.WaitForExit(4000);
    }
}
