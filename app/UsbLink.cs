using System;
using System.Collections.Generic;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;
using Windows.Storage;
using Windows.Storage.Streams;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// USB raw-HID client for the layer-probe channel (usage page 0xFF60,
    /// usage 0x61, 32-byte input reports). Message formats:
    ///   [0x01, layer]
    ///   [0x02, battCentral, battPeripheral(0xFF=unknown)]
    ///   [0x03, position, state]
    /// A DeviceWatcher handles plug/unplug; events fire on watcher threads
    /// and are marshalled by the UI. The channel-opening approach mirrors the
    /// hardware-verified ProbeCheck tool.
    /// </summary>
    public sealed class UsbLink : IDisposable
    {
        public event Action<int> LayerChanged;
        public event Action<int, int> BatteryChanged;
        public event Action<int, bool> HoldTapEvent;
        public event Action<bool> ConnectionChanged;

        private DeviceWatcher _watcher;
        private readonly object _gate = new object();
        private readonly Dictionary<string, HidDevice> _devices = new Dictionary<string, HidDevice>();

        public void Start()
        {
            string selector = HidDevice.GetDeviceSelector(0xFF60, 0x61);
            _watcher = DeviceInformation.CreateWatcher(selector);
            _watcher.Added += OnAdded;
            _watcher.Removed += OnRemoved;
            _watcher.Start();
        }

        public void Dispose()
        {
            try { _watcher?.Stop(); } catch { }
            lock (_gate)
            {
                foreach (var dev in _devices.Values)
                {
                    try
                    {
                        dev.InputReportReceived -= OnReport;
                        dev.Dispose();
                    }
                    catch { }
                }
                _devices.Clear();
            }
        }

        private async void OnAdded(DeviceWatcher sender, DeviceInformation info)
        {
            HidDevice dev = null;
            try
            {
                dev = await HidDevice.FromIdAsync(info.Id, FileAccessMode.Read);
            }
            catch
            {
                // Will be retried implicitly if the device re-enumerates.
            }
            if (dev == null)
            {
                return;
            }
            lock (_gate)
            {
                if (_devices.ContainsKey(info.Id))
                {
                    dev.Dispose();
                    return;
                }
                _devices[info.Id] = dev;
            }
            dev.InputReportReceived += OnReport;
            ConnectionChanged?.Invoke(true);
        }

        private void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
        {
            bool anyLeft;
            lock (_gate)
            {
                if (_devices.TryGetValue(update.Id, out var dev))
                {
                    _devices.Remove(update.Id);
                    try
                    {
                        dev.InputReportReceived -= OnReport;
                        dev.Dispose();
                    }
                    catch { }
                }
                anyLeft = _devices.Count > 0;
            }
            if (!anyLeft)
            {
                ConnectionChanged?.Invoke(false);
            }
        }

        private void OnReport(HidDevice sender, HidInputReportReceivedEventArgs args)
        {
            byte[] bytes;
            try
            {
                var reader = DataReader.FromBuffer(args.Report.Data);
                bytes = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(bytes);
            }
            catch
            {
                return;
            }
            if (bytes.Length < 2)
            {
                return;
            }
            // A leading report-ID byte (0x00) may precede the payload.
            int o = (bytes[0] == 0 && bytes.Length > 2) ? 1 : 0;
            switch (bytes[o])
            {
                case 0x01:
                    if (bytes.Length > o + 1)
                    {
                        LayerChanged?.Invoke(bytes[o + 1]);
                    }
                    break;
                case 0x02:
                    if (bytes.Length > o + 2)
                    {
                        BatteryChanged?.Invoke(bytes[o + 1], bytes[o + 2]);
                    }
                    break;
                case 0x03:
                    if (bytes.Length > o + 2)
                    {
                        HoldTapEvent?.Invoke(bytes[o + 1], bytes[o + 2] != 0);
                    }
                    break;
            }
        }
    }
}
