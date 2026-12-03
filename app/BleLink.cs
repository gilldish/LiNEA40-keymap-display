using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// BLE GATT client for the layer-probe service.
    ///   service 48cde4f1-f365-4d41-9c39-75699c509e5c
    ///   48cde4f2: layer (1 byte)                READ | NOTIFY (legacy)
    ///   48cde4f3: STATE [layer, battCentral, battPeripheral(0xFF=unknown)] READ | NOTIFY
    ///   48cde4f4: EVENT [0x03, position, state] NOTIFY
    /// Events are raised on thread-pool threads; the UI marshals them.
    /// Reconnect behaviour: an outer loop retries every 3 s forever (find the
    /// paired "LiNEA40", connect, serve until the link drops). Any failure —
    /// device absent, GATT error, access denied — is swallowed and retried.
    /// </summary>
    public sealed class BleLink : IDisposable
    {
        private static readonly Guid ServiceUuid = new Guid("48cde4f1-f365-4d41-9c39-75699c509e5c");
        private static readonly Guid LayerUuid = new Guid("48cde4f2-f365-4d41-9c39-75699c509e5c");
        private static readonly Guid StateUuid = new Guid("48cde4f3-f365-4d41-9c39-75699c509e5c");
        private static readonly Guid EventUuid = new Guid("48cde4f4-f365-4d41-9c39-75699c509e5c");
        private const string AddressProperty = "System.Devices.Aep.DeviceAddress";

        public event Action<int> LayerChanged;
        public event Action<int, int> BatteryChanged;
        public event Action<int, bool> HoldTapEvent;
        public event Action<bool> ConnectionChanged;

        private CancellationTokenSource _cts;

        public void Start()
        {
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => RunLoop(_cts.Token));
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            _cts?.Dispose();
        }

        private async Task RunLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ConnectAndServe(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Any failure: fall through and retry.
                }
                ConnectionChanged?.Invoke(false);
                try
                {
                    await Task.Delay(3000, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task ConnectAndServe(CancellationToken ct)
        {
            var device = await FindDevice();
            if (device == null)
            {
                return;
            }

            GattDeviceService service = null;
            GattCharacteristic layerChar = null, stateChar = null, eventChar = null;
            try
            {
                var svcResult = await device.GetGattServicesForUuidAsync(
                    ServiceUuid, BluetoothCacheMode.Uncached);
                if (svcResult.Status != GattCommunicationStatus.Success ||
                    svcResult.Services.Count == 0)
                {
                    return;
                }
                service = svcResult.Services[0];

                layerChar = await GetCharacteristic(service, LayerUuid);
                stateChar = await GetCharacteristic(service, StateUuid);
                eventChar = await GetCharacteristic(service, EventUuid);
                if (stateChar == null && layerChar == null)
                {
                    return;
                }

                if (stateChar != null)
                {
                    stateChar.ValueChanged += OnStateValueChanged;
                }
                if (layerChar != null)
                {
                    layerChar.ValueChanged += OnLayerValueChanged;
                }
                if (eventChar != null)
                {
                    eventChar.ValueChanged += OnEventValueChanged;
                }

                // Initial STATE read so the UI is correct before any change.
                if (stateChar != null)
                {
                    try
                    {
                        var read = await stateChar.ReadValueAsync(BluetoothCacheMode.Uncached);
                        if (read.Status == GattCommunicationStatus.Success && read.Value != null)
                        {
                            DecodeState(ToBytes(read.Value));
                        }
                    }
                    catch
                    {
                        // Non-fatal: notifications will fill the state in.
                    }
                }

                if (stateChar != null)
                {
                    await Subscribe(stateChar);
                }
                if (layerChar != null)
                {
                    await Subscribe(layerChar);
                }
                if (eventChar != null)
                {
                    await Subscribe(eventChar);
                }

                ConnectionChanged?.Invoke(true);

                // Wait until the link drops (or we are cancelled).
                var disconnected = new TaskCompletionSource<bool>();
                TypedEventHandler<BluetoothLEDevice, object> handler = (s, e) =>
                {
                    if (s.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                    {
                        disconnected.TrySetResult(true);
                    }
                };
                device.ConnectionStatusChanged += handler;
                try
                {
                    if (device.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                    {
                        return;
                    }
                    await Task.WhenAny(disconnected.Task, Task.Delay(Timeout.Infinite, ct));
                }
                finally
                {
                    device.ConnectionStatusChanged -= handler;
                }
            }
            finally
            {
                if (stateChar != null) stateChar.ValueChanged -= OnStateValueChanged;
                if (layerChar != null) layerChar.ValueChanged -= OnLayerValueChanged;
                if (eventChar != null) eventChar.ValueChanged -= OnEventValueChanged;
                service?.Dispose();
                device.Dispose();
            }
        }

        private static async Task<BluetoothLEDevice> FindDevice()
        {
            var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var infos = await DeviceInformation.FindAllAsync(
                selector, new[] { AddressProperty }, DeviceInformationKind.AssociationEndpoint);
            DeviceInformation match = null;
            foreach (var info in infos)
            {
                if (string.Equals(info.Name, "LiNEA40", StringComparison.OrdinalIgnoreCase))
                {
                    match = info;
                    break;
                }
            }
            if (match == null)
            {
                return null;
            }
            var device = await BluetoothLEDevice.FromIdAsync(match.Id);
            if (device != null)
            {
                return device;
            }
            // Fallback: parse the Bluetooth address out of the AEP property.
            if (match.Properties.TryGetValue(AddressProperty, out var raw) && raw is string addrText)
            {
                var hex = new string(Array.FindAll(addrText.ToCharArray(),
                    c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')));
                if (hex.Length == 12 && ulong.TryParse(hex,
                        System.Globalization.NumberStyles.HexNumber, null, out var addr))
                {
                    return await BluetoothLEDevice.FromBluetoothAddressAsync(addr);
                }
            }
            return null;
        }

        private static async Task<GattCharacteristic> GetCharacteristic(
            GattDeviceService service, Guid uuid)
        {
            try
            {
                var result = await service.GetCharacteristicsForUuidAsync(
                    uuid, BluetoothCacheMode.Uncached);
                if (result.Status == GattCommunicationStatus.Success &&
                    result.Characteristics.Count > 0)
                {
                    return result.Characteristics[0];
                }
            }
            catch
            {
                // Treated as "not present".
            }
            return null;
        }

        private static async Task Subscribe(GattCharacteristic characteristic)
        {
            try
            {
                await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
            }
            catch
            {
                // A failed CCC write surfaces later as "no data"; the outer
                // loop will reconnect and try again.
            }
        }

        private void OnStateValueChanged(GattCharacteristic sender,
            GattValueChangedEventArgs args)
        {
            DecodeState(ToBytes(args.CharacteristicValue));
        }

        private void OnLayerValueChanged(GattCharacteristic sender,
            GattValueChangedEventArgs args)
        {
            var bytes = ToBytes(args.CharacteristicValue);
            if (bytes.Length >= 1)
            {
                LayerChanged?.Invoke(bytes[0]);
            }
        }

        private void OnEventValueChanged(GattCharacteristic sender,
            GattValueChangedEventArgs args)
        {
            var bytes = ToBytes(args.CharacteristicValue);
            if (bytes.Length >= 3 && bytes[0] == 0x03)
            {
                HoldTapEvent?.Invoke(bytes[1], bytes[2] != 0);
            }
        }

        private void DecodeState(byte[] bytes)
        {
            if (bytes.Length >= 1)
            {
                LayerChanged?.Invoke(bytes[0]);
            }
            if (bytes.Length >= 3)
            {
                BatteryChanged?.Invoke(bytes[1], bytes[2]);
            }
        }

        private static byte[] ToBytes(Windows.Storage.Streams.IBuffer buffer)
        {
            if (buffer == null)
            {
                return Array.Empty<byte>();
            }
            var reader = DataReader.FromBuffer(buffer);
            var bytes = new byte[reader.UnconsumedBufferLength];
            reader.ReadBytes(bytes);
            return bytes;
        }
    }
}
