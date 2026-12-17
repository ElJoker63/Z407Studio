using System;
using System.Runtime.InteropServices;

namespace Z407Control.Services;

/// <summary>
/// Acceso a Windows Core Audio: endpoints de reproducción, volumen real del
/// dispositivo predeterminado y cambio de salida predeterminada (IPolicyConfig).
/// </summary>
public static class CoreAudioService
{
    private const uint DeviceStateActive = 0x1;
    private const uint ClsCtxAll = 23;
    private const int StgmRead = 0;

    private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant pv);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
        [PreserveSig] int GetMeteringChannelCount(out uint pnChannelCount);
        [PreserveSig] int GetChannelsPeakValues(uint u32ChannelCount, [Out] float[] afPeakValues);
        [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bDefault, IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, uint role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, bool bVisible);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    // x64: 24 bytes; el valor LPWSTR vive en el offset 8.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    private static readonly PropertyKey FriendlyNameKey =
        new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    private static readonly Guid IidAudioEndpointVolume =
        new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static AudioSnapshot GetSnapshot()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        IMMDevice? defaultDevice = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

            string defaultId = string.Empty;
            string defaultName = "Sin salida";
            float volume = 0f;
            bool muted = false;

            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out defaultDevice);
            if (hr == 0 && defaultDevice is not null)
            {
                if (defaultDevice.GetId(out var id) == 0 && id is not null)
                    defaultId = id;

                var name = GetFriendlyName(defaultDevice);
                if (!string.IsNullOrWhiteSpace(name))
                    defaultName = name;

                ReadVolume(defaultDevice, out volume, out muted);
            }

            string? z407Id = null;
            string? z407Name = null;
            float z407Volume = 0f;
            bool z407Muted = false;

            if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceStateActive, out collection) == 0 &&
                collection is not null)
            {
                collection.GetCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice? dev = null;
                    try
                    {
                        if (collection.Item(i, out dev) != 0 || dev is null)
                            continue;

                        dev.GetId(out var devId);
                        var devName = GetFriendlyName(dev);
                        if (!string.IsNullOrEmpty(devId) &&
                            devName.Contains("Z407", StringComparison.OrdinalIgnoreCase))
                        {
                            z407Id = devId;
                            z407Name = devName;
                            // El volumen de este endpoint es el volumen real del altavoz:
                            // el Z407 expone AVRCP Absolute Volume y Windows lo refleja aquí.
                            ReadVolume(dev, out z407Volume, out z407Muted);
                        }
                    }
                    finally
                    {
                        Release(dev);
                    }
                }
            }

            return new AudioSnapshot(
                Z407Active: z407Id is not null,
                Z407EndpointId: z407Id,
                Z407Name: z407Name,
                DefaultEndpointId: defaultId.Length > 0 ? defaultId : null,
                DefaultName: defaultName,
                MasterVolume: volume,
                Muted: muted,
                Z407Volume: z407Volume,
                Z407Muted: z407Muted);
        }
        catch
        {
            return new AudioSnapshot(false, null, null, null, "Sin salida", 0f, false, 0f, false);
        }
        finally
        {
            Release(defaultDevice);
            Release(collection);
            Release(enumerator);
        }
    }

    public static bool TrySetMasterVolume(float scalar)
    {
        scalar = Math.Clamp(scalar, 0f, 1f);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? volObject = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device) != 0 ||
                device is null)
                return false;

            var iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out volObject) != 0 || volObject is null)
                return false;

            var vol = (IAudioEndpointVolume)volObject;
            return vol.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(volObject);
            Release(device);
            Release(enumerator);
        }
    }

    public static bool TrySetMute(bool muted)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? volObject = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device) != 0 ||
                device is null)
                return false;

            var iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out volObject) != 0 || volObject is null)
                return false;

            var vol = (IAudioEndpointVolume)volObject;
            return vol.SetMute(muted, IntPtr.Zero) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(volObject);
            Release(device);
            Release(enumerator);
        }
    }

    public static bool TrySetDefaultOutput(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return false;

        object? policyObject = null;
        try
        {
            policyObject = new PolicyConfigClient();
            var policy = (IPolicyConfig)policyObject;
            // eConsole (apps) y eMultimedia (medios). No tocamos eCommunications.
            int hr1 = policy.SetDefaultEndpoint(endpointId, (uint)ERole.eConsole);
            int hr2 = policy.SetDefaultEndpoint(endpointId, (uint)ERole.eMultimedia);
            return hr1 == 0 && hr2 == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(policyObject);
        }
    }

    /// <summary>Fija como predeterminada la primera salida activa cuyo nombre contenga el texto dado.</summary>
    public static bool TrySetDefaultOutputByName(string nameContains)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceStateActive, out collection) != 0 ||
                collection is null)
                return false;

            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                try
                {
                    if (collection.Item(i, out dev) != 0 || dev is null)
                        continue;
                    var n = GetFriendlyName(dev);
                    if (!n.Contains(nameContains, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (dev.GetId(out var id) != 0 || string.IsNullOrEmpty(id))
                        continue;
                    return TrySetDefaultOutput(id);
                }
                finally
                {
                    Release(dev);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
    }

    public static string? GetZ407EndpointId()
    {
        var snap = GetSnapshot();
        return snap.Z407Active ? snap.Z407EndpointId : null;
    }

    // ── Volumen real del Z407 (endpoint A2DP, vía AVRCP Absolute Volume) ────

    private static IMMDevice? FindZ407Device(IMMDeviceEnumerator enumerator)
    {
        if (enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceStateActive, out var collection) != 0 ||
            collection is null)
            return null;

        IMMDevice? found = null;
        try
        {
            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var dev) != 0 || dev is null)
                    continue;

                var name = GetFriendlyName(dev);
                if (name.Contains("Z407", StringComparison.OrdinalIgnoreCase))
                {
                    if (found is null)
                        found = dev;
                    else
                        Release(dev);
                }
                else
                {
                    Release(dev);
                }
                if (found is not null)
                    break;
            }
        }
        finally
        {
            Release(collection);
        }
        return found;
    }

    public static bool TryReadZ407Volume(out float scalar, out bool muted)
    {
        scalar = 0f;
        muted = false;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            device = FindZ407Device(enumerator);
            if (device is null)
                return false;
            ReadVolume(device, out scalar, out muted);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(device);
            Release(enumerator);
        }
    }

    public static bool TrySetZ407Volume(float scalar)
    {
        scalar = Math.Clamp(scalar, 0f, 1f);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? volObject = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            device = FindZ407Device(enumerator);
            if (device is null)
                return false;

            var iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out volObject) != 0 || volObject is null)
                return false;

            var vol = (IAudioEndpointVolume)volObject;
            return vol.SetMasterVolumeLevelScalar(scalar, IntPtr.Zero) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(volObject);
            Release(device);
            Release(enumerator);
        }
    }

    public static bool TrySetZ407Mute(bool muted)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? volObject = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            device = FindZ407Device(enumerator);
            if (device is null)
                return false;

            var iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out volObject) != 0 || volObject is null)
                return false;

            var vol = (IAudioEndpointVolume)volObject;
            return vol.SetMute(muted, IntPtr.Zero) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(volObject);
            Release(device);
            Release(enumerator);
        }
    }

    private static readonly Guid IidAudioMeterInformation =
        new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    /// <summary>Pico de audio actual (0..1) que Windows está mezclando hacia el endpoint.</summary>
    public static bool TryGetPeak(string? endpointId, out float peak)
    {
        peak = 0f;
        if (string.IsNullOrWhiteSpace(endpointId))
            return false;

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? meterObject = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDevice(endpointId, out device) != 0 || device is null)
                return false;

            var iid = IidAudioMeterInformation;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out meterObject) != 0 || meterObject is null)
                return false;

            var meter = (IAudioMeterInformation)meterObject;
            return meter.GetPeakValue(out peak) == 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(meterObject);
            Release(device);
            Release(enumerator);
        }
    }

    /// <summary>Estado del endpoint en el registro (1=activo, 4=no presente, 8=desconectado).</summary>
    public static int GetEndpointRegistryState(string? endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return -1;
        try
        {
            // {0.0.0.00000000}.{guid}  ->  HKLM\...\MMDevices\Audio\Render\{guid}
            int start = endpointId.LastIndexOf('{');
            if (start < 0)
                return -1;
            var guid = endpointId.Substring(start).Trim('{', '}');
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\{{{guid}}}");
            if (key?.GetValue("DeviceState") is int state)
                return state;
            return -1;
        }
        catch
        {
            return -1;
        }
    }

    private static void ReadVolume(IMMDevice device, out float volume, out bool muted)
    {
        volume = 0f;
        muted = false;
        object? volObject = null;
        try
        {
            var iid = IidAudioEndpointVolume;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out volObject) != 0 || volObject is null)
                return;

            var vol = (IAudioEndpointVolume)volObject;
            if (vol.GetMasterVolumeLevelScalar(out var scalar) == 0)
                volume = scalar;
            if (vol.GetMute(out var m) == 0)
                muted = m;
        }
        catch
        {
            // sin volumen disponible
        }
        finally
        {
            Release(volObject);
        }
    }

    private static string GetFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) != 0 || store is null)
                return string.Empty;

            var key = FriendlyNameKey;
            if (store.GetValue(ref key, out var pv) != 0)
                return string.Empty;

            try
            {
                // VT_LPWSTR = 31
                if (pv.vt == 31 && pv.ptr != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pv.ptr) ?? string.Empty;
                return string.Empty;
            }
            finally
            {
                PropVariantClear(ref pv);
            }
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            Release(store);
        }
    }

    private static void Release(object? comObject)
    {
        if (comObject is null) return;
        try { Marshal.ReleaseComObject(comObject); } catch { }
    }
}
