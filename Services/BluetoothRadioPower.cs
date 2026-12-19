using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Security.Principal;
using System.Threading.Tasks;

namespace Z407Control.Services;

public sealed record RadioPowerInfo(bool Supported, bool PowerSavingEnabled, string DeviceName, string InstanceName);

/// <summary>
/// Ahorro de energía del radio Bluetooth («Permitir que el equipo apague este
/// dispositivo para ahorrar energía»). Se lee y escribe vía WMI
/// (root\wmi:MSPower_DeviceEnable). Escribir requiere administrador.
/// </summary>
public static class BluetoothRadioPower
{
    private const string WmiScope = @"root\wmi";

    public static RadioPowerInfo Read()
    {
        try
        {
            var radio = FindRadio();
            if (radio is null)
                return new RadioPowerInfo(false, false, string.Empty, string.Empty);

            var (deviceId, name) = radio.Value;
            using var searcher = new ManagementObjectSearcher(WmiScope,
                "SELECT InstanceName, Enable FROM MSPower_DeviceEnable");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    var instance = obj["InstanceName"] as string ?? string.Empty;
                    if (!instance.StartsWith(deviceId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    return new RadioPowerInfo(true, ToBool(obj["Enable"]), name, instance);
                }
            }

            return new RadioPowerInfo(false, false, name, string.Empty);
        }
        catch
        {
            return new RadioPowerInfo(false, false, string.Empty, string.Empty);
        }
    }

    public static bool SetPowerSaving(bool enabled, out string error)
    {
        error = string.Empty;
        try
        {
            var radio = FindRadio();
            if (radio is null)
            {
                error = "No se encontró el radio Bluetooth.";
                return false;
            }

            var (deviceId, _) = radio.Value;
            bool found = false;
            var scope = new ManagementScope(WmiScope);
            scope.Connect();

            using var searcher = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT InstanceName, Enable FROM MSPower_DeviceEnable"));
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    var instance = obj["InstanceName"] as string ?? string.Empty;
                    if (!instance.StartsWith(deviceId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    found = true;
                    using var fresh = new ManagementObject(scope, obj.Path, null);
                    fresh.Get();
                    fresh["Enable"] = enabled;
                    fresh.Put(new PutOptions { Type = PutType.UpdateOnly });
                }
            }

            if (!found)
            {
                error = "Windows no expone el ahorro de energía de este radio.";
                return false;
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "Se requieren permisos de administrador.";
            return false;
        }
        catch (ManagementException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Aplica el cambio: directo si la app ya es administrador; si no, lanza el
    /// helper de la misma app con UAC (--bt-radio-power 0|1).
    /// </summary>
    public static async Task<(bool Ok, string Error)> SetElevatedAsync(bool enabled)
    {
        if (IsAdministrator())
        {
            return SetPowerSaving(enabled, out var error)
                ? (true, string.Empty)
                : (false, error);
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
                return (false, "No se pudo localizar el ejecutable para elevar permisos.");

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--bt-radio-power {(enabled ? 1 : 0)}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var process = Process.Start(psi);
            if (process is null)
                return (false, "No se pudo iniciar el proceso elevado.");

            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? (true, string.Empty)
                : (false, $"Windows no permitió cambiar el ahorro de energía (código {process.ExitCode}).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Permiso de administrador cancelado.");
        }
        catch (Exception ex)
        {
            return (false, $"No se pudo elevar el cambio: {ex.Message}");
        }
    }

    private static (string DeviceId, string Name)? FindRadio()
    {
        using var searcher = new ManagementObjectSearcher(
            "SELECT DeviceID, Name FROM Win32_PnPEntity WHERE PNPClass = 'Bluetooth'");
        foreach (ManagementObject obj in searcher.Get())
        {
            using (obj)
            {
                var id = obj["DeviceID"] as string ?? string.Empty;
                if (!id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) &&
                    !id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = obj["Name"] as string;
                return (id, string.IsNullOrWhiteSpace(name) ? "Radio Bluetooth" : name);
            }
        }

        return null;
    }

    private static bool ToBool(object? value)
    {
        if (value is bool b) return b;
        if (value is null) return false;
        try { return Convert.ToBoolean(value); }
        catch { return false; }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
