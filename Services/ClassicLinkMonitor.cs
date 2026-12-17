using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;

namespace Z407Control.Services;

/// <summary>
/// Vigila el enlace Bluetooth clásico (A2DP/AVRCP) del Z407 mediante WinRT,
/// sin enviar ningún comando al altavoz ni tocar el volumen.
/// </summary>
public sealed class ClassicLinkMonitor : IDisposable
{
    private BluetoothDevice? _device;
    private bool _disposed;

    /// <summary>Null si aún no hay lectura; true/false según el stack clásico.</summary>
    public bool? IsConnected { get; private set; }
    public string? DeviceName { get; private set; }
    public bool Available => _device is not null;
    public event Action? Changed;

    public async Task<bool> StartAsync(ulong address)
    {
        try
        {
            _device = await BluetoothDevice.FromBluetoothAddressAsync(address);
            if (_device is null)
                return false;
            DeviceName = _device.Name;
            _device.ConnectionStatusChanged += OnConnectionStatusChanged;
            Refresh();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Relee el estado (algunos stacks no elevan el evento para clásico).</summary>
    public void Refresh()
    {
        if (_disposed || _device is null)
            return;
        try
        {
            bool now = _device.ConnectionStatus == BluetoothConnectionStatus.Connected;
            if (IsConnected != now)
            {
                IsConnected = now;
                Changed?.Invoke();
            }
        }
        catch
        {
            // sin lectura
        }
    }

    private void OnConnectionStatusChanged(BluetoothDevice sender, object args) => Refresh();

    public static async Task<string> ProbeAsync(ulong classicAddress)
    {
        var sb = new StringBuilder();
        try
        {
            var dev = await BluetoothDevice.FromBluetoothAddressAsync(classicAddress);
            sb.AppendLine(dev is null
                ? "classic device=null"
                : $"classic name='{dev.Name}' id={dev.DeviceId} status={dev.ConnectionStatus} connected={dev.ConnectionStatus == BluetoothConnectionStatus.Connected}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"classic EX {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            var dev2 = await BluetoothLEDevice.FromBluetoothAddressAsync(0xD38193945B4EUL);
            sb.AppendLine(dev2 is null
                ? "le device=null"
                : $"le name='{dev2.Name}' status={dev2.ConnectionStatus}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"le EX {ex.GetType().Name}: {ex.Message}");
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device is not null)
        {
            try { _device.ConnectionStatusChanged -= OnConnectionStatusChanged; } catch { }
            try { _device.Dispose(); } catch { }
            _device = null;
        }
    }
}
