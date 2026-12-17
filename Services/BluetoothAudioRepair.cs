using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Z407Control.Services;

public sealed record Z407LinkInfo(ulong Address, string AddressHex, int ConnectionCount);

public sealed record RepairResult(bool Success, bool AccessDenied, string Message);

/// <summary>
/// Diagnóstico y reparación del perfil Bluetooth Classic A2DP del Z407.
/// Usa BluetoothSetServiceState (bthprops) para desactivar/activar el servicio
/// de audio A2DP sin desemparejar el altavoz.
/// </summary>
public static class BluetoothAudioRepair
{
    public static readonly Guid A2dpSourceService = new("0000110b-0000-1000-8000-00805f9b34fb");
    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint BluetoothServiceDisable = 0x00;
    private const uint BluetoothServiceEnable = 0x01;

    private const string A2dpKeyBase =
        @"SYSTEM\CurrentControlSet\Enum\BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&000103e0_PID&2835";

    public static Z407LinkInfo ReadLinkInfo()
    {
        try
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(A2dpKeyBase);
            if (baseKey is not null)
            {
                foreach (var childName in baseKey.GetSubKeyNames())
                {
                    var address = ParseAddressFromInstance(childName);
                    if (address == 0)
                        continue;

                    int count = 0;
                    using var child = baseKey.OpenSubKey(childName);
                    using var parameters = child?.OpenSubKey("Device Parameters");
                    if (parameters?.GetValue("ConnectionCount") is int c)
                        count = c;

                    return new Z407LinkInfo(address, address.ToString("X12"), count);
                }
            }
        }
        catch
        {
            // seguimos con la búsqueda alternativa
        }

        // Alternativa: recorrer todas las claves A2DP y quedarnos con la que tenga
        // nombre amistoso Z407 en sus propiedades.
        try
        {
            using var enumBase = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Enum\BTHENUM");
            if (enumBase is not null)
            {
                foreach (var serviceKeyName in enumBase.GetSubKeyNames())
                {
                    if (!serviceKeyName.StartsWith("{0000110b-0000-1000-8000-00805f9b34fb}",
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    using var serviceKey = enumBase.OpenSubKey(serviceKeyName);
                    if (serviceKey is null) continue;

                    foreach (var instance in serviceKey.GetSubKeyNames())
                    {
                        using var inst = serviceKey.OpenSubKey(instance);
                        using var props = inst?.OpenSubKey("Properties");
                        var desc = props?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
                        if (string.IsNullOrEmpty(desc) ||
                            !desc.Contains("Z407", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var address = ParseAddressFromInstance(instance);
                        if (address == 0) continue;

                        int count = 0;
                        using var parameters = inst?.OpenSubKey("Device Parameters");
                        if (parameters?.GetValue("ConnectionCount") is int c)
                            count = c;

                        return new Z407LinkInfo(address, address.ToString("X12"), count);
                    }
                }
            }
        }
        catch
        {
            // sin datos
        }

        return new Z407LinkInfo(0, string.Empty, 0);
    }

    private static ulong ParseAddressFromInstance(string instanceName)
    {
        // Ejemplo: 8&1e573001&0&ec8193945b4e_c00000000
        var underscore = instanceName.LastIndexOf('_');
        var candidate = underscore > 0 ? instanceName[..underscore] : instanceName;
        var amp = candidate.LastIndexOf('&');
        if (amp >= 0)
            candidate = candidate[(amp + 1)..];
        candidate = candidate.Trim();

        if (candidate.Length != 12)
            return 0;

        return ulong.TryParse(candidate, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    public static bool TryFindClassicDevice(ulong address, out string deviceName, out int errorCode)
    {
        deviceName = string.Empty;
        errorCode = 0;

        var radioParams = new BluetoothFindRadioParams { dwSize = (uint)Marshal.SizeOf<BluetoothFindRadioParams>() };
        IntPtr radioFind = IntPtr.Zero;
        IntPtr hRadio = IntPtr.Zero;
        IntPtr deviceFind = IntPtr.Zero;

        try
        {
            radioFind = BluetoothFindFirstRadio(ref radioParams, out hRadio);
            if (radioFind == IntPtr.Zero || hRadio == IntPtr.Zero)
            {
                errorCode = Marshal.GetLastWin32Error();
                return false;
            }

            var search = new BluetoothDeviceSearchParams
            {
                dwSize = (uint)Marshal.SizeOf<BluetoothDeviceSearchParams>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = hRadio
            };

            var info = new BluetoothDeviceInfo
            {
                dwSize = (uint)Marshal.SizeOf<BluetoothDeviceInfo>()
            };

            deviceFind = BluetoothFindFirstDevice(ref search, ref info);
            if (deviceFind == IntPtr.Zero)
            {
                errorCode = Marshal.GetLastWin32Error();
                return false;
            }

            while (true)
            {
                if (info.Address == address)
                {
                    deviceName = info.szName ?? string.Empty;
                    return true;
                }

                info = new BluetoothDeviceInfo { dwSize = (uint)Marshal.SizeOf<BluetoothDeviceInfo>() };
                if (!BluetoothFindNextDevice(deviceFind, ref info))
                    break;
            }

            errorCode = Marshal.GetLastWin32Error();
            return false;
        }
        finally
        {
            if (deviceFind != IntPtr.Zero) BluetoothFindDeviceClose(deviceFind);
            if (radioFind != IntPtr.Zero) BluetoothFindRadioClose(radioFind);
            if (hRadio != IntPtr.Zero) CloseHandle(hRadio);
        }
    }

    /// <summary>Cambia el estado del servicio A2DP del dispositivo clásico.</summary>
    public static uint SetA2dpServiceState(ulong address, bool enable, out string deviceName, out int errorCode)
    {
        deviceName = string.Empty;
        errorCode = 0;

        var radioParams = new BluetoothFindRadioParams { dwSize = (uint)Marshal.SizeOf<BluetoothFindRadioParams>() };
        IntPtr radioFind = IntPtr.Zero;
        IntPtr hRadio = IntPtr.Zero;
        IntPtr deviceFind = IntPtr.Zero;

        try
        {
            radioFind = BluetoothFindFirstRadio(ref radioParams, out hRadio);
            if (radioFind == IntPtr.Zero || hRadio == IntPtr.Zero)
            {
                errorCode = Marshal.GetLastWin32Error();
                return (uint)errorCode;
            }

            var search = new BluetoothDeviceSearchParams
            {
                dwSize = (uint)Marshal.SizeOf<BluetoothDeviceSearchParams>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = hRadio
            };

            var info = new BluetoothDeviceInfo { dwSize = (uint)Marshal.SizeOf<BluetoothDeviceInfo>() };
            deviceFind = BluetoothFindFirstDevice(ref search, ref info);
            if (deviceFind == IntPtr.Zero)
            {
                errorCode = Marshal.GetLastWin32Error();
                return (uint)errorCode;
            }

            bool found = false;
            while (true)
            {
                if (info.Address == address)
                {
                    found = true;
                    break;
                }

                info = new BluetoothDeviceInfo { dwSize = (uint)Marshal.SizeOf<BluetoothDeviceInfo>() };
                if (!BluetoothFindNextDevice(deviceFind, ref info))
                    break;
            }

            if (!found)
            {
                errorCode = Marshal.GetLastWin32Error();
                return errorCode == 0 ? 1168u : (uint)errorCode; // 1168 = ERROR_NOT_FOUND
            }

            deviceName = info.szName ?? string.Empty;
            var service = A2dpSourceService;
            uint result = BluetoothSetServiceState(hRadio, ref info, ref service,
                enable ? BluetoothServiceEnable : BluetoothServiceDisable);
            if (result != ErrorSuccess)
                errorCode = (int)result;
            return result;
        }
        finally
        {
            if (deviceFind != IntPtr.Zero) BluetoothFindDeviceClose(deviceFind);
            if (radioFind != IntPtr.Zero) BluetoothFindRadioClose(radioFind);
            if (hRadio != IntPtr.Zero) CloseHandle(hRadio);
        }
    }

    /// <summary>
    /// Desactiva y reactiva el perfil A2DP. Si Windows niega el acceso y
    /// allowElevation es true, lanza el helper elevado de la misma app.
    /// </summary>
    public static async Task<RepairResult> CycleA2dpAsync(ulong address, bool allowElevation,
        Action<string>? status = null)
    {
        if (address == 0)
            return new RepairResult(false, false, "No se encontró la dirección Bluetooth clásica del Z407.");

        status?.Invoke("Desactivando perfil A2DP...");
        uint disableResult = SetA2dpServiceState(address, false, out _, out int disableError);

        if (disableResult == ErrorAccessDenied)
        {
            if (!allowElevation)
                return new RepairResult(false, true, "Windows requiere permisos de administrador para tocar el perfil A2DP.");
            return await RunElevatedRepairAsync(address);
        }

        await Task.Delay(1300);

        status?.Invoke("Reactivando perfil A2DP...");
        uint enableResult = SetA2dpServiceState(address, true, out var name, out int enableError);

        if (enableResult == ErrorAccessDenied)
        {
            if (!allowElevation)
                return new RepairResult(false, true, "Windows requiere permisos de administrador para reactivar A2DP.");
            return await RunElevatedRepairAsync(address);
        }

        if (enableResult != ErrorSuccess)
            return new RepairResult(false, false,
                $"No se pudo reactivar A2DP (código {enableResult}).");

        var friendly = string.IsNullOrWhiteSpace(name) ? "Z407" : name;
        var note = disableResult == ErrorSuccess
            ? $"Perfil A2DP de {friendly} reiniciado."
            : $"A2DP reactivado en {friendly} (desactivar devolvió {disableResult}).";
        return new RepairResult(true, false, note);
    }

    private static async Task<RepairResult> RunElevatedRepairAsync(ulong address)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
                return new RepairResult(false, true, "No se pudo localizar el ejecutable para elevar permisos.");

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--repair-a2dp {address:X12}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var process = Process.Start(psi);
            if (process is null)
                return new RepairResult(false, true, "No se pudo iniciar el proceso elevado.");

            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? new RepairResult(true, false, "Perfil A2DP reiniciado con permisos de administrador.")
                : new RepairResult(false, true, "La reparación elevada no pudo completarse.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new RepairResult(false, true, "Permiso de administrador cancelado.");
        }
        catch (Exception ex)
        {
            return new RepairResult(false, true, $"No se pudo elevar la reparación: {ex.Message}");
        }
    }

    // ── Interop bthprops / kernel32 ─────────────────────────────────────────
    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothFindRadioParams
    {
        public uint dwSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothDeviceSearchParams
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BluetoothDeviceInfo
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SystemTime stLastSeen;
        public SystemTime stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BluetoothFindRadioParams p, out IntPtr phRadio);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BluetoothDeviceSearchParams p,
        ref BluetoothDeviceInfo pbtdi);

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BluetoothDeviceInfo pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BluetoothDeviceInfo pbtdi,
        ref Guid pGuidService, uint dwServiceFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
