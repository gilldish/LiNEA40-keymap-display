using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// Raw Input (WM_INPUT) receiver for keyboard + mouse, registered with
    /// RIDEV_INPUTSINK so events arrive even while the overlay is not focused.
    ///
    /// Device filtering:
    ///  - USB: the raw device name contains VID_1D50 &amp; PID_615E (the
    ///    LiNEA40's USB IDs, confirmed on hardware).
    ///  - BLE: while the BLE probe link is up, a device is accepted when its
    ///    name indicates Bluetooth HID: it contains "BTHLE", "Bluetooth",
    ///    "BTHENUM", the HID-over-GATT service UUID fragment "00001812", or
    ///    the Bluetooth HID service UUID fragment "00001124". (v0.1 checked
    ///    only BTHENUM/BTHLE/00001124; HID-over-GATT devices on Windows 11
    ///    commonly enumerate as HID#{00001812-...}, which matched none of
    ///    them — that is why BLE lighting never fired.)
    ///
    /// Diagnostics: every raw input device is enumerated at startup (and on
    /// request) into debug.log with its name, type and accept/reject
    /// decision; per-device decisions are logged when first seen and when
    /// they change (e.g. the BLE link comes up); the first 50 accepted and
    /// the first 50 rejected keyboard events are logged too.
    /// </summary>
    public sealed class RawInputProcessor
    {
        public const int WmInput = 0x00FF;

        public event Action<int, int, bool, bool> KeyEvent;       // vkey, makeCode, e0, down
        public event Action<int, bool> MouseButtonEvent;          // button 1..5, down
        public event Action<int, bool> WheelEvent;                // delta, horizontal
        public event Action MouseMoveEvent;

        private const int MaxLoggedKbEvents = 50;

        private readonly Func<bool> _bleConnected;
        private readonly Dictionary<IntPtr, string> _deviceNames = new Dictionary<IntPtr, string>();
        private readonly Dictionary<IntPtr, bool> _deviceDecisions = new Dictionary<IntPtr, bool>();
        private int _loggedAcceptedKb;
        private int _loggedRejectedKb;

        public RawInputProcessor(Func<bool> bleConnected)
        {
            _bleConnected = bleConnected;
        }

        public void Register(Form form)
        {
            var devices = new[]
            {
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_INPUTSINK, hwndTarget = form.Handle },
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_INPUTSINK, hwndTarget = form.Handle },
            };
            if (!RegisterRawInputDevices(devices, (uint)devices.Length,
                    (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
            {
                throw new InvalidOperationException("RegisterRawInputDevices failed: " +
                    Marshal.GetLastWin32Error());
            }
        }

        // ---------- device acceptance ----------

        private string NameFor(IntPtr hDevice)
        {
            if (hDevice == IntPtr.Zero)
            {
                return "(null device)";
            }
            if (!_deviceNames.TryGetValue(hDevice, out var name))
            {
                name = QueryDeviceName(hDevice) ?? string.Empty;
                _deviceNames[hDevice] = name;
            }
            return name;
        }

        /// <summary>Accept/reject decision for a raw device name, with the reason.</summary>
        public (bool Accept, string Reason) Evaluate(string name)
        {
            name = name ?? string.Empty;
            if (name.IndexOf("VID_1D50", StringComparison.OrdinalIgnoreCase) >= 0 &&
                name.IndexOf("PID_615E", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return (true, "USB VID_1D50/PID_615E");
            }
            if (_bleConnected())
            {
                foreach (var token in new[] { "BTHLE", "Bluetooth", "BTHENUM", "00001812", "00001124" })
                {
                    if (name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return (true, "BLE接続中 + Bluetooth HID マーカー '" + token + "'");
                    }
                }
                return (false, "BLE接続中だが名前に Bluetooth HID マーカーなし");
            }
            return (false, "USB ID 不一致かつ BLE 未接続");
        }

        private bool IsTargetDevice(IntPtr hDevice)
        {
            var name = NameFor(hDevice);
            var (accept, reason) = Evaluate(name);
            if (hDevice != IntPtr.Zero)
            {
                if (!_deviceDecisions.TryGetValue(hDevice, out var prev) || prev != accept)
                {
                    _deviceDecisions[hDevice] = accept;
                    DebugLog.Write($"DEVICE {(accept ? "ACCEPT" : "REJECT")} [{reason}] name={name}");
                }
            }
            return accept;
        }

        /// <summary>
        /// Enumerate all raw input devices into debug.log with name, type and
        /// the current accept/reject decision. Called at startup and whenever
        /// the BLE link comes up (device set / decisions may have changed).
        /// </summary>
        public void EnumerateDevicesAndLog(string reason)
        {
            DebugLog.Write($"--- raw input devices ({reason}) ---");
            try
            {
                uint count = 0;
                uint cbSize = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
                if (GetRawInputDeviceList(IntPtr.Zero, ref count, cbSize) == unchecked((uint)-1) || count == 0)
                {
                    DebugLog.Write("ENUM: no devices (or GetRawInputDeviceList failed)");
                    return;
                }
                IntPtr buffer = Marshal.AllocHGlobal((int)(cbSize * count));
                try
                {
                    uint got = count;
                    if (GetRawInputDeviceList(buffer, ref got, cbSize) == unchecked((uint)-1))
                    {
                        DebugLog.Write("ENUM: GetRawInputDeviceList failed");
                        return;
                    }
                    for (int i = 0; i < got; i++)
                    {
                        var entry = Marshal.PtrToStructure<RAWINPUTDEVICELIST>(
                            buffer + (int)(cbSize * i));
                        string type = entry.dwType == RIM_TYPEMOUSE ? "mouse"
                            : entry.dwType == RIM_TYPEKEYBOARD ? "keyboard" : "hid";
                        string name = NameFor(entry.hDevice);
                        var (accept, why) = Evaluate(name);
                        DebugLog.Write($"ENUM type={type} {(accept ? "ACCEPT" : "REJECT")} [{why}] name={name}");
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write("ENUM exception: " + ex.Message);
            }
        }

        /// <summary>Call from WndProc when msg == WM_INPUT. Returns true if consumed.</summary>
        public bool ProcessMessage(Message m)
        {
            if (m.Msg != WmInput)
            {
                return false;
            }
            uint size = 0;
            GetRawInputData(m.LParam, RID_INPUT, IntPtr.Zero, ref size,
                (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER)));
            if (size == 0)
            {
                return true;
            }
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(m.LParam, RID_INPUT, buffer, ref size,
                        (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER))) != size)
                {
                    return true;
                }
                var raw = Marshal.PtrToStructure<RAWINPUT>(buffer);
                bool accepted = IsTargetDevice(raw.header.hDevice);
                if (raw.header.dwType == RIM_TYPEKEYBOARD)
                {
                    var kb = raw.keyboard;
                    // Log the first keyboard events either way, so a future
                    // diagnosis can see exactly what arrived and its fate.
                    if (accepted && _loggedAcceptedKb < MaxLoggedKbEvents)
                    {
                        _loggedAcceptedKb++;
                        DebugLog.Write($"KB ACCEPTED dev={NameFor(raw.header.hDevice)} vkey=0x{kb.VKey:X2} make=0x{kb.MakeCode:X2} flags=0x{kb.Flags:X2}");
                    }
                    else if (!accepted && _loggedRejectedKb < MaxLoggedKbEvents)
                    {
                        _loggedRejectedKb++;
                        DebugLog.Write($"KB REJECTED dev={NameFor(raw.header.hDevice)} vkey=0x{kb.VKey:X2} make=0x{kb.MakeCode:X2} flags=0x{kb.Flags:X2}");
                    }
                    if (!accepted)
                    {
                        return true;
                    }
                    if (kb.VKey == 0 || kb.VKey == 0xFF)
                    {
                        return true;
                    }
                    bool down = (kb.Flags & RI_KEY_BREAK) == 0;
                    bool e0 = (kb.Flags & RI_KEY_E0) != 0;
                    KeyEvent?.Invoke(kb.VKey, kb.MakeCode, e0, down);
                }
                else if (raw.header.dwType == RIM_TYPEMOUSE)
                {
                    if (!accepted)
                    {
                        return true;
                    }
                    var mouse = raw.mouse;
                    ushort flags = (ushort)(mouse.ulButtons & 0xFFFF);
                    short data = (short)((mouse.ulButtons >> 16) & 0xFFFF);
                    if ((flags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) MouseButtonEvent?.Invoke(1, true);
                    if ((flags & RI_MOUSE_LEFT_BUTTON_UP) != 0) MouseButtonEvent?.Invoke(1, false);
                    if ((flags & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0) MouseButtonEvent?.Invoke(2, true);
                    if ((flags & RI_MOUSE_RIGHT_BUTTON_UP) != 0) MouseButtonEvent?.Invoke(2, false);
                    if ((flags & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) MouseButtonEvent?.Invoke(3, true);
                    if ((flags & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) MouseButtonEvent?.Invoke(3, false);
                    if ((flags & RI_MOUSE_BUTTON_4_DOWN) != 0) MouseButtonEvent?.Invoke(4, true);
                    if ((flags & RI_MOUSE_BUTTON_4_UP) != 0) MouseButtonEvent?.Invoke(4, false);
                    if ((flags & RI_MOUSE_BUTTON_5_DOWN) != 0) MouseButtonEvent?.Invoke(5, true);
                    if ((flags & RI_MOUSE_BUTTON_5_UP) != 0) MouseButtonEvent?.Invoke(5, false);
                    if ((flags & RI_MOUSE_WHEEL) != 0) WheelEvent?.Invoke(data, false);
                    if ((flags & RI_MOUSE_HWHEEL) != 0) WheelEvent?.Invoke(data, true);
                    if (mouse.lLastX != 0 || mouse.lLastY != 0) MouseMoveEvent?.Invoke();
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return true;
        }

        private static string QueryDeviceName(IntPtr hDevice)
        {
            uint size = 0;
            GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, null, ref size);
            if (size == 0)
            {
                return null;
            }
            var sb = new StringBuilder((int)size);
            if (GetRawInputDeviceInfo(hDevice, RIDI_DEVICENAME, sb, ref size) == unchecked((uint)-1))
            {
                return null;
            }
            return sb.ToString();
        }

        // ---------- P/Invoke ----------

        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIM_TYPEMOUSE = 0;
        private const uint RIM_TYPEKEYBOARD = 1;
        private const ushort RI_KEY_BREAK = 0x0001;
        private const ushort RI_KEY_E0 = 0x0002;
        private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
        private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
        private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
        private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
        private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
        private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;
        private const ushort RI_MOUSE_BUTTON_4_DOWN = 0x0040;
        private const ushort RI_MOUSE_BUTTON_4_UP = 0x0080;
        private const ushort RI_MOUSE_BUTTON_5_DOWN = 0x0100;
        private const ushort RI_MOUSE_BUTTON_5_UP = 0x0200;
        private const ushort RI_MOUSE_WHEEL = 0x0400;
        private const ushort RI_MOUSE_HWHEEL = 0x0800;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICELIST
        {
            public IntPtr hDevice;
            public uint dwType;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWMOUSE
        {
            public ushort usFlags;
            // Union: low ushort = usButtonFlags, high ushort = usButtonData.
            public uint ulButtons;
            public uint ulRawButtons;
            public int lLastX;
            public int lLastY;
            public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct RAWINPUT
        {
            [FieldOffset(0)] public RAWINPUTHEADER header;
            [FieldOffset(24)] public RAWMOUSE mouse;      // header is 24 bytes on x64
            [FieldOffset(24)] public RAWKEYBOARD keyboard;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(
            RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetRawInputDeviceInfo(
            IntPtr hDevice, uint uiCommand, StringBuilder pData, ref uint pcbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputDeviceList(
            IntPtr pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);
    }
}
