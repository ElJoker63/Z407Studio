using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace Z407Control.Services;

/// <summary>
/// Cliente GATT BLE para el servicio remoto propietario del Logitech Z407.
/// Mantiene un bucle de reconexión y expone comandos con el mismo protocolo
/// que usaba la app original de Flet/Bleak.
/// </summary>
public sealed class Z407BleClient : IDisposable
{
    public static readonly Guid ServiceUuid = new("0000fdc2-0000-1000-8000-00805f9b34fb");
    public static readonly Guid CommandUuid = new("c2e758b9-0e78-41e0-b0cb-98a593193fc5");
    public static readonly Guid ResponseUuid = new("b84ac9c6-29c5-46d4-bba1-9d534784330f");

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private BluetoothLEDevice? _device;
    private GattDeviceService? _service;
    private GattCharacteristic? _commandChar;
    private GattCharacteristic? _responseChar;
    private TaskCompletionSource<bool>? _handshakeTcs;
    private BleState _state = BleState.Disconnected;
    private long _lastAddress;
    private string _deviceName = "Logi Z407";
    private int _lastRssi;
    private bool _disposed;

    public BleState State => _state;
    public long LastAddress => _lastAddress;
    public string DeviceName => _deviceName;
    public int LastRssi => _lastRssi;

    /// <summary>Dirección BLE recordada (hex de 12 caracteres) para reconectar sin escanear.</summary>
    public string? CachedAddressHex
    {
        get => _lastAddress == 0 ? null : _lastAddress.ToString("X12");
        set
        {
            if (!string.IsNullOrWhiteSpace(value) &&
                long.TryParse(value.Trim(), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var addr))
            {
                _lastAddress = addr;
            }
        }
    }

    public bool IsReady =>
        _state == BleState.Ready &&
        _device is not null &&
        _device.ConnectionStatus == BluetoothConnectionStatus.Connected;

    public event Action? StateChanged;
    public event Action<byte[]>? ResponseReceived;
    public event Action<LogLevel, string>? Log;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (IsReady)
            {
                try { await Task.Delay(750, ct); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                await ConnectOnceAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                CleanupConnection();
                SetState(BleState.Disconnected);
                Log?.Invoke(LogLevel.Warn, $"BLE: {ShortError(ex)}");
                try { await Task.Delay(3000, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        CleanupConnection();
        SetState(BleState.Disconnected);
    }

    private async Task ConnectOnceAsync(CancellationToken ct)
    {
        CleanupConnection();
        SetState(BleState.Scanning);

        var scan = await DiscoverAsync(TimeSpan.FromSeconds(6), ct);
        ulong address = scan.Address;
        if (address == 0 && _lastAddress != 0)
        {
            // El altavoz ya está conectado por BLE a otro central o no está anunciando:
            // probamos la última dirección conocida antes de rendirnos.
            address = (ulong)_lastAddress;
            Log?.Invoke(LogLevel.Info, "BLE: sin anuncios, probando última dirección conocida...");
        }

        if (address == 0)
            throw new TimeoutException("Z407 no encontrado por BLE");

        _lastAddress = (long)address;
        if (!string.IsNullOrWhiteSpace(scan.Name))
            _deviceName = scan.Name!;
        if (scan.Rssi != 0)
            _lastRssi = scan.Rssi;

        SetState(BleState.Connecting);
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
        if (device is null)
            throw new InvalidOperationException("Windows no pudo abrir el dispositivo BLE");

        _device = device;
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;

        var serviceResult = await device
            .GetGattServicesForUuidAsync(ServiceUuid, BluetoothCacheMode.Uncached)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(8), ct);
        if (serviceResult.Status != GattCommunicationStatus.Success ||
            serviceResult.Services is null || serviceResult.Services.Count == 0)
            throw new InvalidOperationException($"Servicio GATT no disponible ({serviceResult.Status})");

        _service = serviceResult.Services[0];

        var cmdResult = await _service
            .GetCharacteristicsForUuidAsync(CommandUuid, BluetoothCacheMode.Uncached)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(6), ct);
        if (cmdResult.Status != GattCommunicationStatus.Success ||
            cmdResult.Characteristics is null || cmdResult.Characteristics.Count == 0)
            throw new InvalidOperationException($"Característica de comando no disponible ({cmdResult.Status})");

        var rspResult = await _service
            .GetCharacteristicsForUuidAsync(ResponseUuid, BluetoothCacheMode.Uncached)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(6), ct);
        if (rspResult.Status != GattCommunicationStatus.Success ||
            rspResult.Characteristics is null || rspResult.Characteristics.Count == 0)
            throw new InvalidOperationException($"Característica de respuesta no disponible ({rspResult.Status})");

        _commandChar = cmdResult.Characteristics[0];
        _responseChar = rspResult.Characteristics[0];
        _responseChar.ValueChanged += OnResponseValueChanged;

        try
        {
            var notifyStatus = await _responseChar
                .WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (notifyStatus != GattCommunicationStatus.Success)
                Log?.Invoke(LogLevel.Warn, $"BLE: notificaciones devolvieron {notifyStatus}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log?.Invoke(LogLevel.Warn, $"BLE: no se pudo suscribir CCCD ({ShortError(ex)})");
        }

        // Handshake del protocolo original: 8405 -> respuesta D4 05 01 -> 8400 -> D4 00 01
        SetState(BleState.Handshaking);
        var handshake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _handshakeTcs = handshake;

        var writeOk = await WriteRawAsync(Convert.FromHexString("8405"), ct);
        if (!writeOk)
            throw new InvalidOperationException("No se pudo enviar el handshake BLE");

        try
        {
            await handshake.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        catch (TimeoutException)
        {
            Log?.Invoke(LogLevel.Warn, "BLE: sin confirmación D4 00 01, continuando igualmente");
        }

        _handshakeTcs = null;
        if (_device is null || _device.ConnectionStatus != BluetoothConnectionStatus.Connected)
            throw new InvalidOperationException("La conexión BLE se perdió durante el handshake");

        SetState(BleState.Ready);
        Log?.Invoke(LogLevel.Good, $"BLE conectado con {_deviceName}");
    }

    private async Task<(ulong Address, string? Name, int Rssi)> DiscoverAsync(TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<(ulong, string?, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active
        };

        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            var name = args.Advertisement.LocalName;
            bool nameMatch = !string.IsNullOrEmpty(name) &&
                             name.Contains("Z407", StringComparison.OrdinalIgnoreCase);
            bool addressMatch = args.BluetoothAddress == (ulong)_lastAddress;
            bool serviceMatch = args.Advertisement.ServiceUuids is not null &&
                                args.Advertisement.ServiceUuids.Contains(ServiceUuid);

            if (!nameMatch && !addressMatch && !serviceMatch)
                return;

            // Preferimos coincidencia por nombre; una coincidencia por servicio sola
            // se acepta solo si no aparece nada mejor en el resto del escaneo.
            if (nameMatch || addressMatch)
            {
                tcs.TrySetResult((args.BluetoothAddress, name, args.RawSignalStrengthInDBm));
                sender.Stop();
            }
            else if (serviceMatch)
            {
                tcs.TrySetResult((args.BluetoothAddress, string.IsNullOrWhiteSpace(name) ? "Logi Z407" : name,
                    args.RawSignalStrengthInDBm));
                sender.Stop();
            }
        }

        watcher.Received += OnReceived;
        try
        {
            watcher.Start();
            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct));
            if (completed == tcs.Task)
                return await tcs.Task;
            return (0, null, 0);
        }
        finally
        {
            watcher.Received -= OnReceived;
            try
            {
                if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started ||
                    watcher.Status == BluetoothLEAdvertisementWatcherStatus.Aborted)
                    watcher.Stop();
            }
            catch { /* ignore */ }
        }
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
        {
            Log?.Invoke(LogLevel.Warn, "BLE: conexión perdida");
            if (_state == BleState.Ready)
                SetState(BleState.Disconnected);
        }
    }

    private void OnResponseValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        try
        {
            var reader = DataReader.FromBuffer(args.CharacteristicValue);
            var data = new byte[reader.UnconsumedBufferLength];
            reader.ReadBytes(data);

            ResponseReceived?.Invoke(data);

            if (data.Length >= 3 && data[0] == 0xD4 && data[2] == 0x01)
            {
                if (data[1] == 0x05)
                {
                    // 8405 respondido: pedir estado/activar remoto.
                    _ = SendRawSafeAsync("8400");
                }
                else if (data[1] == 0x00)
                {
                    _handshakeTcs?.TrySetResult(true);
                }
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke(LogLevel.Warn, $"BLE: respuesta inválida ({ShortError(ex)})");
        }
    }

    private async Task SendRawSafeAsync(string hex)
    {
        try { await WriteRawAsync(Convert.FromHexString(hex), CancellationToken.None); }
        catch (Exception ex) { Log?.Invoke(LogLevel.Warn, $"BLE: fallo escribiendo {hex} ({ShortError(ex)})"); }
    }

    public async Task<bool> SendCommandAsync(string hex, CancellationToken ct = default)
    {
        if (!IsReady)
            return false;

        await _writeLock.WaitAsync(ct);
        try
        {
            if (!IsReady)
                return false;
            var ok = await WriteRawAsync(Convert.FromHexString(hex), ct);
            if (!ok)
            {
                Log?.Invoke(LogLevel.Warn, $"BLE: comando {hex} rechazado");
                SetState(BleState.Disconnected);
            }
            // El Z407 puede perder escrituras muy seguidas si no se espacia un poco.
            await Task.Delay(45, ct);
            return ok;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log?.Invoke(LogLevel.Warn, $"BLE: error enviando {hex} ({ShortError(ex)})");
            SetState(BleState.Disconnected);
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> WriteRawAsync(byte[] bytes, CancellationToken ct)
    {
        var ch = _commandChar;
        if (ch is null)
            return false;

        var props = ch.CharacteristicProperties;
        var option = props.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
            ? GattWriteOption.WriteWithoutResponse
            : GattWriteOption.WriteWithResponse;

        var buffer = CryptographicBuffer.CreateFromByteArray(bytes);
        var status = await ch.WriteValueAsync(buffer, option).AsTask().WaitAsync(TimeSpan.FromSeconds(4), ct);
        if (status == GattCommunicationStatus.Success)
            return true;

        // Algunos firmwares aceptan solo el modo contrario.
        var other = option == GattWriteOption.WriteWithoutResponse
            ? GattWriteOption.WriteWithResponse
            : GattWriteOption.WriteWithoutResponse;
        try
        {
            status = await ch.WriteValueAsync(buffer, other).AsTask().WaitAsync(TimeSpan.FromSeconds(4), ct);
            return status == GattCommunicationStatus.Success;
        }
        catch
        {
            return false;
        }
    }

    // ── Comandos Z407 (mismos códigos que la app original) ──────────────────
    public Task<bool> VolumeUpAsync(CancellationToken ct = default) => SendCommandAsync("8002", ct);
    public Task<bool> VolumeDownAsync(CancellationToken ct = default) => SendCommandAsync("8003", ct);
    public Task<bool> PlayPauseAsync(CancellationToken ct = default) => SendCommandAsync("8004", ct);
    public Task<bool> BassUpAsync(CancellationToken ct = default) => SendCommandAsync("8000", ct);
    public Task<bool> BassDownAsync(CancellationToken ct = default) => SendCommandAsync("8001", ct);
    public Task<bool> InputBluetoothAsync(CancellationToken ct = default) => SendCommandAsync("8101", ct);
    public Task<bool> InputAuxAsync(CancellationToken ct = default) => SendCommandAsync("8102", ct);
    public Task<bool> InputUsbAsync(CancellationToken ct = default) => SendCommandAsync("8103", ct);
    public Task<bool> BluetoothPairAsync(CancellationToken ct = default) => SendCommandAsync("8200", ct);
    public Task<bool> FactoryResetAsync(CancellationToken ct = default) => SendCommandAsync("8300", ct);
    public Task<bool> NextTrackAsync(CancellationToken ct = default) => SendCommandAsync("8005", ct);
    public Task<bool> PrevTrackAsync(CancellationToken ct = default) => SendCommandAsync("8006", ct);

    private void SetState(BleState state)
    {
        if (_state == state)
            return;
        _state = state;
        StateChanged?.Invoke();
    }

    private void CleanupConnection()
    {
        _handshakeTcs?.TrySetCanceled();
        _handshakeTcs = null;

        if (_responseChar is not null)
        {
            try { _responseChar.ValueChanged -= OnResponseValueChanged; } catch { }
            _responseChar = null;
        }
        _commandChar = null;

        if (_service is not null)
        {
            try { _service.Dispose(); } catch { }
            _service = null;
        }

        if (_device is not null)
        {
            try { _device.ConnectionStatusChanged -= OnConnectionStatusChanged; } catch { }
            try { _device.Dispose(); } catch { }
            _device = null;
        }
    }

    private static string ShortError(Exception ex)
    {
        var msg = ex.InnerException?.Message ?? ex.Message;
        return msg.Length > 110 ? msg[..110] : msg;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupConnection();
        _writeLock.Dispose();
    }
}
