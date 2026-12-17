using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace Z407Control.Services;

/// <summary>Diagnóstico: enumera todo lo que expone el GATT del Z407 y registra notificaciones.</summary>
public static class GattProbe
{
    public static async Task RunAsync(string logPath)
    {
        var sb = new StringBuilder();
        void W(string s)
        {
            lock (sb) sb.AppendLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
        }

        var tcs = new TaskCompletionSource<(ulong, string?, short)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (s, a) =>
        {
            var name = a.Advertisement.LocalName;
            bool svc = a.Advertisement.ServiceUuids?.Contains(Z407BleClient.ServiceUuid) == true;
            if (!svc && (string.IsNullOrEmpty(name) || !name.Contains("Z407", StringComparison.OrdinalIgnoreCase)))
                return;
            var mfg = string.Join(",", a.Advertisement.ManufacturerData.Select(m =>
            {
                CryptographicBuffer.CopyToByteArray(m.Data, out byte[] bytes);
                return $"{m.CompanyId:X4}:{Convert.ToHexString(bytes)}";
            }));
            var uuids = string.Join(",", a.Advertisement.ServiceUuids?.Select(u => u.ToString()) ?? Array.Empty<string>());
            W($"ADV addr={a.BluetoothAddress:X12} name='{name}' rssi={a.RawSignalStrengthInDBm} svc=[{uuids}] mfg=[{mfg}]");
            tcs.TrySetResult((a.BluetoothAddress, name, a.RawSignalStrengthInDBm));
        };
        watcher.Start();
        var adv = await Task.WhenAny(tcs.Task, Task.Delay(8000)) == tcs.Task ? await tcs.Task : (0UL, null, (short)0);
        watcher.Stop();
        W($"picked addr={adv.Item1:X12} name='{adv.Item2}'");
        if (adv.Item1 == 0) { File.WriteAllText(logPath, sb.ToString()); return; }

        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(adv.Item1);
        W($"device name={device?.Name} status={device?.ConnectionStatus}");
        if (device is null) { File.WriteAllText(logPath, sb.ToString()); return; }

        var subs = new List<GattCharacteristic>();
        try
        {
            var svcResult = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached);
            W($"services status={svcResult.Status} count={svcResult.Services?.Count}");
            foreach (var svc in svcResult.Services ?? new List<GattDeviceService>())
            {
                W($"SERVICE {svc.Uuid} (handle {svc.AttributeHandle})");
                var chResult = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                W($"  chars status={chResult.Status} count={chResult.Characteristics?.Count}");
                foreach (var ch in chResult.Characteristics ?? new List<GattCharacteristic>())
                {
                    string readVal = "";
                    if (ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Read))
                    {
                        try
                        {
                            var rr = await ch.ReadValueAsync(BluetoothCacheMode.Uncached);
                            if (rr.Status == GattCommunicationStatus.Success)
                            {
                                CryptographicBuffer.CopyToByteArray(rr.Value, out byte[] rb);
                                readVal = " read=" + Convert.ToHexString(rb);
                            }
                            else readVal = $" readStatus={rr.Status}";
                        }
                        catch (Exception ex) { readVal = $" readEx={ex.Message}"; }
                    }
                    string udesc = "";
                    try
                    {
                        var d = await ch.GetDescriptorsAsync(BluetoothCacheMode.Uncached);
                        udesc = " desc=" + string.Join(",", d.Descriptors.Select(x => x.Uuid.ToString()));
                    }
                    catch { }
                    W($"  CHAR {ch.Uuid} props={ch.CharacteristicProperties}{readVal}{udesc}");
                    if (ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify) ||
                        ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Indicate))
                    {
                        ch.ValueChanged += (c, args) =>
                        {
                            CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out byte[] b);
                            W($"NOTIFY {c.Uuid} {Convert.ToHexString(b)}");
                        };
                        var st = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                            ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)
                                ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                                : GattClientCharacteristicConfigurationDescriptorValue.Indicate).AsTask();
                        W($"    subscribe {ch.Uuid} -> {st}");
                        subs.Add(ch);
                    }
                }
            }
        }
        catch (Exception ex) { W("EX services " + ex); }

        // Esperar avisos espontáneos
        await Task.Delay(1500);

        async Task Write(string hex)
        {
            var cmd = device.GetGattServicesAsync(BluetoothCacheMode.Cached).AsTask().Result.Services
                .FirstOrDefault(s => s.Uuid == Z407BleClient.ServiceUuid);
            if (cmd is null) { W("no service cached"); return; }
            var ch = cmd.GetCharacteristicsForUuidAsync(Z407BleClient.CommandUuid, BluetoothCacheMode.Cached).AsTask().Result.Characteristics.First();
            var buf = CryptographicBuffer.CreateFromByteArray(Convert.FromHexString(hex));
            var st = await ch.WriteValueAsync(buf, GattWriteOption.WriteWithoutResponse).AsTask();
            W($"WRITE {hex} -> {st}");
        }

        W("-- handshake 8405");
        await Write("8405");
        await Task.Delay(700);
        W("-- handshake 8400");
        await Write("8400");
        await Task.Delay(1000);

        async Task Seq(string label, string hex, int count)
        {
            W($"-- seq {label} {hex} x{count}");
            for (int i = 0; i < count; i++)
            {
                await Write(hex);
                await Task.Delay(140);
            }
            await Task.Delay(600);
        }

        await Seq("vol down to min", "8003", 22);
        await Seq("vol up", "8002", 44);
        await Seq("vol back down", "8003", 22);

        var s1 = CoreAudioService.GetSnapshot();
        W($"AVRCP test before: default={s1.DefaultName} vol={s1.MasterVolume:0.000} muted={s1.Muted}");
        await Seq("avrcp probe up", "8002", 4);
        await Task.Delay(1200);
        var s2 = CoreAudioService.GetSnapshot();
        W($"AVRCP test after up x4: default={s2.DefaultName} vol={s2.MasterVolume:0.000} muted={s2.Muted}");
        await Seq("avrcp probe down", "8003", 4);
        await Task.Delay(1200);
        var s3 = CoreAudioService.GetSnapshot();
        W($"AVRCP test after down x4: default={s3.DefaultName} vol={s3.MasterVolume:0.000} muted={s3.Muted}");
        await Seq("bass down to min", "8001", 15);
        await Seq("bass up", "8000", 30);
        await Seq("bass back down", "8001", 15);
        await Task.Delay(1000);
        W("done");
        File.WriteAllText(logPath, sb.ToString());
    }
}
