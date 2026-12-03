using System;
using System.Collections.Generic;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// Live keyboard state shared by the links (BLE / USB), the raw-input hook
    /// and the renderer. All access happens on the UI thread: the links raise
    /// events that MainForm marshals with BeginInvoke before touching this.
    /// </summary>
    public sealed class KeyboardState
    {
        /// <summary>The layer last reported by the firmware (STATE / raw HID).</summary>
        public int Layer { get; private set; }

        // ----- tentative (predicted) layer for layer-tap keys -----
        // A layer-tap only reaches the firmware's layer state after the
        // hold-tap resolution (tapping term), which feels slow on the
        // display. The firmware EVENT channel, however, reports the physical
        // press immediately, so while a layertap position is held we predict
        // its target layer for display purposes. The prediction is dropped
        // when the firmware confirms that layer (SetLayer) or when the key
        // is released without confirmation (it resolved as a tap).
        private readonly Dictionary<int, int> _tentativeByPos = new Dictionary<int, int>();
        private readonly List<int> _tentativeOrder = new List<int>(); // press order

        /// <summary>The layer to display: latest tentative prediction if any, else the firmware layer.</summary>
        public int DisplayLayer
        {
            get
            {
                for (int i = _tentativeOrder.Count - 1; i >= 0; i--)
                {
                    if (_tentativeByPos.TryGetValue(_tentativeOrder[i], out var target))
                    {
                        return target;
                    }
                }
                return Layer;
            }
        }

        public bool HasTentative => _tentativeByPos.Count > 0;

        /// <summary>Physical positions whose held layer-tap is causing a tentative prediction.</summary>
        public HashSet<int> TentativePositions => new HashSet<int>(_tentativeByPos.Keys);

        public void SetTentativeLayer(int pos, int targetLayer)
        {
            if (_tentativeByPos.TryGetValue(pos, out var existing) && existing == targetLayer)
            {
                // Already predicted; just make it the most recent.
                _tentativeOrder.Remove(pos);
                _tentativeOrder.Add(pos);
                return;
            }
            _tentativeByPos[pos] = targetLayer;
            _tentativeOrder.Remove(pos);
            _tentativeOrder.Add(pos);
            Touch();
        }

        public void ClearTentativeLayer(int pos)
        {
            if (_tentativeByPos.Remove(pos))
            {
                _tentativeOrder.Remove(pos);
                Touch();
            }
        }

        public int? BattCentral { get; private set; }
        public int? BattPeripheral { get; private set; }
        public bool BleConnected { get; private set; }
        public bool UsbConnected { get; private set; }

        /// <summary>Incremented on every visible change; the UI polls it.</summary>
        public long Version { get; private set; }

        private readonly Dictionary<string, HashSet<int>> _litSources =
            new Dictionary<string, HashSet<int>>();
        private readonly Dictionary<string, DateTime> _sourceSeen =
            new Dictionary<string, DateTime>();
        private readonly Dictionary<int, string> _eventHolds = new Dictionary<int, string>();
        private readonly HashSet<string> _modsDown = new HashSet<string>();
        private readonly Dictionary<string, DateTime> _modSeen = new Dictionary<string, DateTime>();

        private DateTime _encoderGlowUntil = DateTime.MinValue;
        private DateTime _trackballGlowUntil = DateTime.MinValue;

        private void Touch() => Version++;

        public void SetLayer(int layer)
        {
            // A firmware report of a layer confirms (and thereby retires) any
            // tentative prediction targeting that same layer: from now on the
            // firmware state itself drives the display, including the return
            // to the base layer when the key is released.
            var confirmed = new List<int>();
            foreach (var kv in _tentativeByPos)
            {
                if (kv.Value == layer)
                {
                    confirmed.Add(kv.Key);
                }
            }
            foreach (var pos in confirmed)
            {
                _tentativeByPos.Remove(pos);
                _tentativeOrder.Remove(pos);
            }
            if (confirmed.Count > 0)
            {
                Touch();
            }
            if (Layer != layer)
            {
                Layer = layer;
                Touch();
            }
        }

        public void SetBattery(int central, int peripheral)
        {
            int? c = central >= 0 && central <= 100 ? central : (int?)null;
            int? p = peripheral >= 0 && peripheral <= 100 ? peripheral : (int?)null;
            if (BattCentral != c || BattPeripheral != p)
            {
                BattCentral = c;
                BattPeripheral = p;
                Touch();
            }
        }

        public void SetBleConnected(bool connected)
        {
            if (BleConnected != connected)
            {
                BleConnected = connected;
                Touch();
            }
        }

        public void SetUsbConnected(bool connected)
        {
            if (UsbConnected != connected)
            {
                UsbConnected = connected;
                Touch();
            }
        }

        // ----- lit sources (raw-input hook) -----

        public void AddLitSource(string sourceId, IEnumerable<int> positions)
        {
            _litSources[sourceId] = new HashSet<int>(positions);
            _sourceSeen[sourceId] = DateTime.Now;
            Touch();
        }

        public void RefreshLitSource(string sourceId)
        {
            if (_litSources.ContainsKey(sourceId))
            {
                _sourceSeen[sourceId] = DateTime.Now;
            }
        }

        public void RemoveLitSource(string sourceId)
        {
            if (_litSources.Remove(sourceId))
            {
                _sourceSeen.Remove(sourceId);
                Touch();
            }
        }

        // ----- firmware hold-tap events -----

        public void SetEventKey(int pos, bool down, string hold)
        {
            if (down)
            {
                _eventHolds[pos] = hold;
            }
            else
            {
                _eventHolds.Remove(pos);
            }
            Touch();
        }

        public bool IsEventDown(int pos) => _eventHolds.ContainsKey(pos);

        // ----- modifiers -----

        public void SetModifier(string token, bool down)
        {
            if (token == null)
            {
                return;
            }
            if (down)
            {
                _modsDown.Add(token);
                _modSeen[token] = DateTime.Now;
            }
            else
            {
                _modsDown.Remove(token);
                _modSeen.Remove(token);
            }
            Touch();
        }

        public void RefreshModifier(string token)
        {
            if (_modsDown.Contains(token))
            {
                _modSeen[token] = DateTime.Now;
            }
        }

        public HashSet<string> ModsDownSnapshot() => new HashSet<string>(_modsDown);

        public bool ShiftActive
        {
            get
            {
                if (_modsDown.Contains("LSHIFT") || _modsDown.Contains("RSHIFT"))
                {
                    return true;
                }
                foreach (var hold in _eventHolds.Values)
                {
                    if (hold == "LEFT_SHIFT" || hold == "RIGHT_SHIFT" ||
                        hold == "LSHIFT" || hold == "RSHIFT")
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        // ----- glows -----

        public void GlowEncoder() => _encoderGlowUntil = DateTime.Now.AddMilliseconds(300);
        public void GlowTrackball() => _trackballGlowUntil = DateTime.Now.AddMilliseconds(250);

        public bool EncoderGlowing => DateTime.Now < _encoderGlowUntil;
        public bool TrackballGlowing => DateTime.Now < _trackballGlowUntil;
        public bool AnyGlow => EncoderGlowing || TrackballGlowing;

        // ----- computed view -----

        public HashSet<int> LitPositions
        {
            get
            {
                var set = new HashSet<int>();
                foreach (var positions in _litSources.Values)
                {
                    set.UnionWith(positions);
                }
                foreach (var pos in _eventHolds.Keys)
                {
                    set.Add(pos);
                }
                return set;
            }
        }

        /// <summary>
        /// Drop hook sources whose keyup was never seen (e.g. focus loss), so a
        /// key cannot stay lit forever. Auto-repeat refreshes the timestamps,
        /// so genuinely held keys survive.
        /// </summary>
        public void PurgeStale()
        {
            var now = DateTime.Now;
            var stale = new List<string>();
            foreach (var kv in _sourceSeen)
            {
                if ((now - kv.Value).TotalSeconds > 4)
                {
                    stale.Add(kv.Key);
                }
            }
            foreach (var id in stale)
            {
                _litSources.Remove(id);
                _sourceSeen.Remove(id);
                Touch();
            }
            var staleMods = new List<string>();
            foreach (var kv in _modSeen)
            {
                if ((now - kv.Value).TotalSeconds > 4)
                {
                    staleMods.Add(kv.Key);
                }
            }
            foreach (var mod in staleMods)
            {
                _modsDown.Remove(mod);
                _modSeen.Remove(mod);
                Touch();
            }
        }
    }
}
