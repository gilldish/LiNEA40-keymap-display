using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// The overlay window. v0.2 renders through a per-pixel-alpha layered
    /// window (UpdateLayeredWindow): the window background alpha follows the
    /// "背景の透明度" setting while key caps, labels and header text are always
    /// drawn fully opaque, so text stays readable at any setting.
    ///
    /// v0.3: a light theme joins the dark one (see Palette); a third
    /// transparency control fades the foreground (caps, borders, labels,
    /// header) independently of the background, so the master slider in the
    /// settings can move both while preserving their contrast relationship;
    /// and resizing is locked to the design aspect ratio (520:212) via
    /// WM_SIZING / WM_GETMINMAXINFO.
    ///
    /// v0.4: colours and header/key typography follow design-spec-v04.md
    /// (conductor structure, AA contrast throughout; header
    /// connection/battery at 10.5pt SemiBold with a 9.5pt floor); a close
    /// (×) button at the header's top-right hides the window (HTCLIENT hit
    /// test, so it stays clickable in both click-through modes); the app
    /// now targets .NET Framework 4.8.
    ///
    /// v0.5 (v0.4 real-hardware feedback): the header battery values are
    /// laid out from their measured widths (v0.4's fixed "100%" slots
    /// overlapped); the LIGHT theme's header band is light with dark text
    /// (user-directed deviation from the spec); key labels are larger
    /// (12pt design size, whole-point fitting) and dark-theme subs are
    /// brighter; ALL text is measured and drawn with the same typographic
    /// StringFormat, so a fitted string can no longer clip wider than it
    /// measured (the "hift+Win+" centre-clip bug), with stronger sub
    /// compaction tiers before clipping is ever allowed; resizing works
    /// from all four corners and edges.
    ///
    /// Hit testing is fully app-controlled (WM_NCHITTEST):
    ///  - click-through OFF: drag anywhere (HTCAPTION), resize at all
    ///    four edges and corners (corner zones win over the header drag
    ///    and, in their small outer sliver, over the close button).
    ///  - click-through ON: the header strip still returns HTCAPTION, so
    ///    the window can be dragged by its header; right-clicks on the
    ///    header arrive as WM_NCRBUTTONUP and open the shared context menu.
    ///    The four corners stay resizable even in this mode.
    /// v0.5.1: HTTRANSPARENT by itself NEVER passed clicks to the windows
    /// below: it only forwards the hit test to windows in the SAME thread,
    /// and the apps below belong to other processes, so the overlay kept
    /// capturing every click (the user's v0.5 report). Click-through ON is
    /// therefore implemented with WS_EX_TRANSPARENT, toggled dynamically:
    /// a 20 ms cursor watch (SyncClickThrough) sets the style while the
    /// cursor is over the key area (real OS-level pass-through) and clears
    /// it over the header strip, the × button and the resize corners, so
    /// those stay interactive. The HitTest zones classify the cursor, so
    /// the two mechanisms can never disagree.
    /// To keep the header strip hit-testable even at 100% transparency
    /// of the group it belongs to (a fully transparent pixel is skipped
    /// by the window manager's own hit test), the header band is always
    /// painted with at least alpha 12 — visually negligible, but
    /// non-zero.
    ///
    /// v0.5.2: the header band moved from the background transparency
    /// group to the foreground ("キー・文字") group: its fill alpha is
    /// the foreground alpha, so the band fades together with the header
    /// text it carries. The background fill now paints only the case
    /// area below the band. The window frame (Palette.Border) was
    /// already a foreground element and is unchanged — there is no
    /// separate band outline. Also, the light theme is now the
    /// first-launch default (see AppSettings).
    ///
    /// The displayed layer is KeyboardState.DisplayLayer: the firmware layer,
    /// with an immediate tentative prediction while a layer-tap key is held
    /// (see KeyboardState).
    /// </summary>
    public sealed class MainForm : Form
    {
        // ----- palette: theme (dark/light) x foreground alpha, rebuilt per render -----
        private Palette _pal = Palette.Get(false, 255);
        private float _fgFactor = 1f; // foreground alpha multiplier for the current render

        private const float GridUnitsW = 13f;
        private const float GridUnitsH = 4f;
        private const float HeaderDesignH = 30f;   // at scale 1.0
        private const float DesignWidth = 520f;    // v0.1 default window width

        // ----- aspect-ratio lock: the design ratio 520:212 is preserved -----
        // for every resize (drag, corner, and programmatic restores alike).
        private const int RatioW = 520;
        private const int RatioH = 212;
        private const int MinWinWidth = 280;
        private const int MinWinHeight = 115; // ceil(280 * 212 / 520)

        private static int SnapHeightForWidth(int width) =>
            Math.Max(MinWinHeight, (int)Math.Round(width * (double)RatioH / RatioW));

        private readonly AppSettings _settings;
        private KeymapDefinition _definition;
        private readonly KeyboardState _state = new KeyboardState();
        private readonly Dictionary<int, LayerResolver> _resolvers = new Dictionary<int, LayerResolver>();
        private readonly Dictionary<int, List<int>> _momentaryOpeners = new Dictionary<int, List<int>>();
        private readonly HashSet<string> _downSources = new HashSet<string>();

        private RawInputProcessor _raw;
        private BleLink _ble;
        private UsbLink _usb;
        private NotifyIcon _tray;
        private ContextMenuStrip _menu;
        private ToolStripMenuItem _autoStartMenuItem;
        private ToolStripMenuItem _clickThroughMenuItem;
        private SettingsForm _settingsForm;
        private Timer _timer;
        private Timer _ctTimer;
        private bool _exTransparent;
        private bool _inSizeMove;
        private long _lastVersion = -1;
        private bool _lastEncGlow;
        private bool _lastTbGlow;
        private string _lastTrayText;
        private DateTime _boundsDirtySince = DateTime.MinValue;
        private bool _exiting;
        private bool _closeHover;

        /// <summary>
        /// The header's close (×) button: a square at the top-right of the
        /// header band. It hit-tests as HTCLIENT (real clicks) in both
        /// click-through modes; a left click hides the window, a right click
        /// opens the shared context menu (WinForms' WM_CONTEXTMENU handling).
        /// </summary>
        private RectangleF CloseButtonRect
        {
            get
            {
                float h = HeaderHeight;
                return new RectangleF(ClientSize.Width - h, 0, h, h);
            }
        }

        public AppSettings Settings => _settings;
        public KeymapDefinition Definition => _definition;
        public KeyboardState State => _state;

        public MainForm()
        {
            DebugLog.Init();
            _settings = AppSettings.Load();
            _definition = KeymapDefinition.Load(_settings);
            RebuildResolvers();
            DebugLog.Write($"settings: bgTransparency={_settings.BackgroundTransparency}% fgTransparency={_settings.ForegroundTransparency}% lightTheme={_settings.LightTheme} topMost={_settings.TopMost} clickThrough={_settings.ClickThrough} autoStart={_settings.AutoStart}");
            DebugLog.Write($"definition: origin={_definition.Origin} generated_at={_definition.GeneratedAtText} commit={_definition.Commit}");

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(MinWinWidth, MinWinHeight);
            BackColor = Palette.Get(_settings.LightTheme, 255).Bg;
            TopMost = _settings.TopMost;

            RestoreSavedBounds();

            if (_settings.IsFirstRunEver || _settings.FirstRun)
            {
                // First run: auto-start ON by default, position bottom-left.
                _settings.AutoStart = true;
                _settings.FirstRun = false;
                _settings.ApplyAutoStart();
                PlaceBottomLeft();
                _settings.Save();
            }

            BuildTrayAndMenu();

            _timer = new Timer { Interval = 50 };
            _timer.Tick += OnTimerTick;

            _ctTimer = new Timer { Interval = 20 };
            _ctTimer.Tick += OnClickThroughTick;
        }

        // ----- window plumbing -----

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000   // WS_EX_NOACTIVATE
                            | 0x00000080   // WS_EX_TOOLWINDOW (no Alt-Tab entry)
                            | 0x00080000;  // WS_EX_LAYERED (per-pixel alpha via UpdateLayeredWindow)
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            _raw = new RawInputProcessor(() => _state.BleConnected);
            _raw.KeyEvent += OnRawKey;
            _raw.MouseButtonEvent += OnRawMouseButton;
            _raw.WheelEvent += OnRawWheel;
            _raw.MouseMoveEvent += OnRawMouseMove;
            try
            {
                _raw.Register(this);
                _raw.EnumerateDevicesAndLog("起動時");
            }
            catch (Exception ex)
            {
                // Without raw input the layer display still works.
                DebugLog.Write("raw input register failed: " + ex.Message);
            }

            _ble = new BleLink();
            _ble.LayerChanged += v => Post(() => _state.SetLayer(v));
            _ble.BatteryChanged += (c, p) => Post(() => _state.SetBattery(c, p));
            _ble.HoldTapEvent += (pos, down) => Post(() => OnHoldTapEvent(pos, down));
            _ble.ConnectionChanged += connected => Post(() =>
            {
                _state.SetBleConnected(connected);
                DebugLog.Write("BLE link " + (connected ? "UP" : "DOWN"));
                if (connected)
                {
                    _raw?.EnumerateDevicesAndLog("BLE接続時");
                }
            });
            _ble.Start();

            _usb = new UsbLink();
            _usb.LayerChanged += v => Post(() => _state.SetLayer(v));
            _usb.BatteryChanged += (c, p) => Post(() => _state.SetBattery(c, p));
            _usb.HoldTapEvent += (pos, down) => Post(() => OnHoldTapEvent(pos, down));
            _usb.ConnectionChanged += connected => Post(() =>
            {
                _state.SetUsbConnected(connected);
                DebugLog.Write("USB raw-HID link " + (connected ? "UP" : "DOWN"));
            });
            _usb.Start();

            _timer.Start();
            Render();
            SyncClickThrough();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting)
            {
                // The overlay is closed from the tray menu only; anything else hides it.
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer?.Stop();
            _ble?.Dispose();
            _usb?.Dispose();
            _tray?.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible)
            {
                Render();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0024) // WM_GETMINMAXINFO: minimum size consistent with the locked ratio
            {
                var mmi = Marshal.PtrToStructure<MinMaxInfoNative>(m.LParam);
                mmi.MinTrackSize = new NativePoint { X = MinWinWidth, Y = MinWinHeight };
                mmi.MaxTrackSize = new NativePoint { X = 10000, Y = 10000 };
                Marshal.StructureToPtr(mmi, m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == 0x0214) // WM_SIZING: keep the design aspect ratio for every drag edge/corner
            {
                var rect = Marshal.PtrToStructure<NativeRect>(m.LParam);
                int edge = m.WParam.ToInt32();
                // WMSZ_LEFT=1 RIGHT=2 TOP=3 TOPLEFT=4 TOPRIGHT=5 BOTTOM=6 BOTTOMLEFT=7 BOTTOMRIGHT=8
                bool fromLeft = edge == 1 || edge == 4 || edge == 7;
                bool fromTop = edge == 3 || edge == 4 || edge == 5;
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (edge == 3 || edge == 6)
                {
                    // Top/bottom edge drags: the height drives, width follows.
                    if (h < MinWinHeight)
                    {
                        if (fromTop) rect.Top = rect.Bottom - MinWinHeight;
                        else rect.Bottom = rect.Top + MinWinHeight;
                        h = MinWinHeight;
                    }
                    int newW = (int)Math.Round(h * (double)RatioW / RatioH);
                    if (fromLeft) rect.Left = rect.Right - newW;
                    else rect.Right = rect.Left + newW;
                }
                else
                {
                    // Left/right edges and all corners: the width drives.
                    if (w < MinWinWidth)
                    {
                        if (fromLeft) rect.Left = rect.Right - MinWinWidth;
                        else rect.Right = rect.Left + MinWinWidth;
                        w = MinWinWidth;
                    }
                    int newH = SnapHeightForWidth(w);
                    if (fromTop) rect.Top = rect.Bottom - newH;
                    else rect.Bottom = rect.Top + newH;
                }
                Marshal.StructureToPtr(rect, m.LParam, false);
                m.Result = (IntPtr)1; // TRUE
                return;
            }
            if (m.Msg == RawInputProcessor.WmInput && _raw != null)
            {
                _raw.ProcessMessage(m);
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == 0x0231) // WM_ENTERSIZEMOVE: freeze click-through style flips during drags/resizes
            {
                _inSizeMove = true;
            }
            if (m.Msg == 0x0232) // WM_EXITSIZEMOVE
            {
                _inSizeMove = false;
                if (_settings.ClickThrough)
                {
                    UpdateClickThroughStyle();
                }
            }
            if (m.Msg == 0x0084) // WM_NCHITTEST
            {
                base.WndProc(ref m);
                if ((int)m.Result == 1) // HTCLIENT: apply our own rules
                {
                    int x = unchecked((short)(m.LParam.ToInt32() & 0xFFFF));
                    int y = unchecked((short)((m.LParam.ToInt32() >> 16) & 0xFFFF));
                    var p = PointToClient(new Point(x, y));
                    m.Result = (IntPtr)HitTest(p);
                }
                return;
            }
            if (m.Msg == 0x0202) // WM_LBUTTONUP (client area = the close button)
            {
                int x = unchecked((short)(m.LParam.ToInt32() & 0xFFFF));
                int y = unchecked((short)((m.LParam.ToInt32() >> 16) & 0xFFFF));
                if (CloseButtonRect.Contains(new Point(x, y)))
                {
                    // × hides the window; the app keeps running in the tray
                    // (full exit is tray-menu only).
                    Hide();
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            if (m.Msg == 0x00A5) // WM_NCRBUTTONUP: right-click on a caption area
            {
                // The header strip (and, with click-through off, most of the
                // window) is HTCAPTION, so right-clicks arrive here rather
                // than as client messages. Show the shared context menu.
                _menu?.Show(Cursor.Position);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// Hit-test rules.
        /// Both modes: the four corner zones resize (they are checked
        /// first; a corner zone is ~12px at scale 1.0, so it only overlaps
        /// the outer sliver of the close button — the × glyph's centre
        /// stays clickable), then the close button takes real clicks
        /// (HTCLIENT).
        /// Click-through ON: the header strip is HTCAPTION (draggable, and
        /// right-clickable via WM_NCRBUTTONUP); everything else is
        /// HTTRANSPARENT, except the corner zones above. The HTTRANSPARENT
        /// result only classifies zones here — the actual cross-process
        /// pass-through is done by the WS_EX_TRANSPARENT watch, which uses
        /// this same classification (see SyncClickThrough).
        /// Click-through OFF: all four edge strips resize, the rest drags
        /// (HTCAPTION). WM_SIZING keeps the aspect ratio for every edge,
        /// anchoring the opposite side.
        /// </summary>
        private int HitTest(Point p)
        {
            const int HTCLIENT = 1, HTCAPTION = 2, HTTRANSPARENT = -1;
            const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTBOTTOM = 15;
            const int HTTOPLEFT = 4, HTTOPRIGHT = 5, HTBOTTOMLEFT = 7, HTBOTTOMRIGHT = 17;

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            int corner = Math.Max(9, (int)(12 * ScaleFactor));
            bool left = p.X < corner;
            bool right = p.X >= w - corner;
            bool top = p.Y < corner;
            bool bottom = p.Y >= h - corner;
            if (top && left)
            {
                return HTTOPLEFT;
            }
            if (top && right)
            {
                return HTTOPRIGHT;
            }
            if (bottom && left)
            {
                return HTBOTTOMLEFT;
            }
            if (bottom && right)
            {
                return HTBOTTOMRIGHT;
            }

            // The close button takes real mouse clicks in BOTH click-through
            // modes: it lives in the header strip, which stays interactive.
            if (CloseButtonRect.Contains(p))
            {
                return HTCLIENT;
            }
            if (_settings.ClickThrough)
            {
                return p.Y < HeaderHeight ? HTCAPTION : HTTRANSPARENT;
            }
            int edge = Math.Max(4, (int)(6 * ScaleFactor));
            if (p.X < edge)
            {
                return HTLEFT;
            }
            if (p.X >= w - edge)
            {
                return HTRIGHT;
            }
            if (p.Y < edge)
            {
                return HTTOP;
            }
            if (p.Y >= h - edge)
            {
                return HTBOTTOM;
            }
            return HTCAPTION;
        }

        private void Post(Action action)
        {
            if (IsDisposed || Disposing)
            {
                return;
            }
            try
            {
                if (IsHandleCreated)
                {
                    BeginInvoke(action);
                }
            }
            catch (InvalidOperationException)
            {
                // Handle disappeared mid-shutdown; drop the update.
            }
        }

        // ----- scale -----

        /// <summary>Uniform scale factor: client width relative to the design width.</summary>
        private float ScaleFactor => Math.Max(0.4f, ClientSize.Width / DesignWidth);

        private float HeaderHeight => Math.Max(20f, HeaderDesignH * ScaleFactor);

        // ----- bounds / settings -----

        private void RestoreSavedBounds()
        {
            // Snap restored sizes to the locked aspect ratio as well.
            int w = Math.Max(MinWinWidth, _settings.Width);
            int h = SnapHeightForWidth(w);
            Size = new Size(w, h);
            if (_settings.X.HasValue && _settings.Y.HasValue)
            {
                var saved = new Rectangle(_settings.X.Value, _settings.Y.Value, w, h);
                foreach (var screen in Screen.AllScreens)
                {
                    if (screen.WorkingArea.IntersectsWith(saved))
                    {
                        Location = saved.Location;
                        return;
                    }
                }
            }
            PlaceBottomLeft();
        }

        private void PlaceBottomLeft()
        {
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(wa.Left + 12, wa.Bottom - Size.Height - 12);
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            MarkBoundsDirty();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            MarkBoundsDirty();
            // Full re-render at the new size: the layered surface is replaced
            // wholesale, so no stale strips can remain (v0.1 smearing bug).
            Render();
        }

        private void MarkBoundsDirty()
        {
            if (WindowState == FormWindowState.Normal && Visible)
            {
                _boundsDirtySince = DateTime.Now;
            }
        }

        private void SaveBoundsIfDirty()
        {
            if (_boundsDirtySince != DateTime.MinValue &&
                (DateTime.Now - _boundsDirtySince).TotalMilliseconds > 700)
            {
                _boundsDirtySince = DateTime.MinValue;
                _settings.X = Location.X;
                _settings.Y = Location.Y;
                _settings.Width = Size.Width;
                _settings.Height = Size.Height;
                _settings.Save();
            }
        }

        /// <summary>Apply transparency / theme / topmost / click-through from settings, live, and persist.</summary>
        public void ApplyWindowSettings()
        {
            TopMost = _settings.TopMost;
            BackColor = Palette.Get(_settings.LightTheme, 255).Bg;
            _settings.Save();
            Render();
            SyncClickThrough();
        }

        // ----- click-through: WS_EX_TRANSPARENT dynamic toggling (v0.5.1) -----

        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;

        /// <summary>
        /// Keep the WS_EX_TRANSPARENT watch in step with the setting: while
        /// click-through is ON the watch timer runs and the style follows
        /// the cursor; while OFF the timer stops and the style is cleared,
        /// so the window is fully interactive. Also syncs the menu check.
        /// </summary>
        private void SyncClickThrough()
        {
            if (_clickThroughMenuItem != null)
            {
                _clickThroughMenuItem.Checked = _settings.ClickThrough;
            }
            if (_settings.ClickThrough)
            {
                _ctTimer?.Start();
                UpdateClickThroughStyle();
            }
            else
            {
                _ctTimer?.Stop();
                SetExTransparent(false);
            }
        }

        private void OnClickThroughTick(object sender, EventArgs e)
        {
            if (!_settings.ClickThrough || !Visible)
            {
                SetExTransparent(false);
                return;
            }
            UpdateClickThroughStyle();
        }

        /// <summary>
        /// Classify the cursor with the same HitTest rules as WM_NCHITTEST:
        /// over the key area (HitTest == HTTRANSPARENT) or outside the
        /// window, the window must be click-transparent; over the header
        /// strip, the × button or a resize corner it must be interactive.
        /// Never flips mid-drag: size/move loops and an in-progress left
        /// press on the window itself freeze the current state.
        /// </summary>
        private void UpdateClickThroughStyle()
        {
            if (_inSizeMove || !IsHandleCreated)
            {
                return;
            }
            var p = PointToClient(Cursor.Position);
            bool interactive = ClientRectangle.Contains(p) && HitTest(p) != -1; // -1 == HTTRANSPARENT
            if (interactive && (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                return; // a press/drag on this window is in progress
            }
            SetExTransparent(!interactive);
        }

        private void SetExTransparent(bool on)
        {
            if (on == _exTransparent || !IsHandleCreated)
            {
                return;
            }
            int ex = GetWindowLong(Handle, GwlExStyle).ToInt32();
            int next = on ? ex | WsExTransparent : ex & ~WsExTransparent;
            if (next != ex)
            {
                SetWindowLong(Handle, GwlExStyle, (IntPtr)next);
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            _exTransparent = on;
            DebugLog.Write("click-through: WS_EX_TRANSPARENT " +
                (on ? "ON (clicks pass through)" : "OFF (window interactive)"));
        }

        // ----- tray + shared context menu -----

        private void BuildTrayAndMenu()
        {
            // One shared menu: the tray icon and a right-click on the window
            // itself show exactly the same items.
            _menu = new ContextMenuStrip();
            var toggleItem = new ToolStripMenuItem("表示 / 非表示");
            toggleItem.Click += (s, e) => ToggleVisible();
            var settingsItem = new ToolStripMenuItem("設定...");
            settingsItem.Click += (s, e) => OpenSettings();
            var updateItem = new ToolStripMenuItem("定義を更新");
            updateItem.Click += (s, e) => RunDefinitionUpdate();
            _autoStartMenuItem = new ToolStripMenuItem("自動起動") { Checked = _settings.AutoStart, CheckOnClick = false };
            _autoStartMenuItem.Click += (s, e) =>
            {
                _settings.AutoStart = !_settings.AutoStart;
                _autoStartMenuItem.Checked = _settings.AutoStart;
                _settings.ApplyAutoStart();
                _settings.Save();
                _settingsForm?.RefreshFromSettings();
            };
            _clickThroughMenuItem = new ToolStripMenuItem("クリック透過") { Checked = _settings.ClickThrough, CheckOnClick = false };
            _clickThroughMenuItem.Click += (s, e) =>
            {
                _settings.ClickThrough = !_settings.ClickThrough;
                ApplyWindowSettings();
                _settingsForm?.RefreshFromSettings();
            };
            var exitItem = new ToolStripMenuItem("終了");
            exitItem.Click += (s, e) =>
            {
                _exiting = true;
                Close();
                Application.Exit();
            };
            _menu.Items.Add(toggleItem);
            _menu.Items.Add(settingsItem);
            _menu.Items.Add(updateItem);
            _menu.Items.Add(_autoStartMenuItem);
            _menu.Items.Add(_clickThroughMenuItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exitItem);

            ContextMenuStrip = _menu;

            _tray = new NotifyIcon
            {
                Icon = AppIcon.Create(),
                Text = "LiNEA40 キーマップ表示",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ToggleVisible();
                }
            };
        }

        private void ToggleVisible()
        {
            if (Visible)
            {
                Hide();
            }
            else
            {
                Show();
            }
        }

        public void OpenSettings()
        {
            if (_settingsForm == null || _settingsForm.IsDisposed)
            {
                _settingsForm = new SettingsForm(this);
            }
            _settingsForm.Show();
            _settingsForm.Activate();
        }

        // ----- definition update -----

        public async void RunDefinitionUpdate()
        {
            KeymapDefinition.UpdateResult result;
            try
            {
                result = await _definition.CheckUpdateAsync(_settings);
            }
            catch (Exception ex)
            {
                result = new KeymapDefinition.UpdateResult
                {
                    Outcome = KeymapDefinition.UpdateOutcome.Error,
                    Message = "定義の更新中にエラーが発生しました。\n" + ex.Message,
                };
            }

            if (result.Outcome == KeymapDefinition.UpdateOutcome.Updated &&
                result.NewDefinition != null)
            {
                _definition = result.NewDefinition;
                RebuildResolvers();
                Render();
                _settingsForm?.RefreshDefinitionInfo();
            }

            _tray?.ShowBalloonTip(6000, "LiNEA40 キーマップ表示", result.Message,
                result.Outcome == KeymapDefinition.UpdateOutcome.Error
                    ? ToolTipIcon.Error
                    : ToolTipIcon.Info);
            MessageBox.Show(result.Message, "定義の更新",
                MessageBoxButtons.OK,
                result.Outcome == KeymapDefinition.UpdateOutcome.Error
                    ? MessageBoxIcon.Error
                    : MessageBoxIcon.Information);
        }

        private void RebuildResolvers()
        {
            _resolvers.Clear();
            _momentaryOpeners.Clear();
            if (_definition?.Root?.Layers == null)
            {
                return;
            }
            foreach (var layer in _definition.Root.Layers)
            {
                _resolvers[layer.Index] = new LayerResolver(layer);
                if (layer.Keys == null)
                {
                    continue;
                }
                foreach (var key in layer.Keys)
                {
                    if (key.Kind == "momentary" && key.Layer.HasValue)
                    {
                        if (!_momentaryOpeners.TryGetValue(key.Layer.Value, out var list))
                        {
                            list = new List<int>();
                            _momentaryOpeners[key.Layer.Value] = list;
                        }
                        if (!list.Contains(key.Pos))
                        {
                            list.Add(key.Pos);
                        }
                    }
                }
            }
        }

        // ----- input handling -----

        /// <summary>The definition of the layer currently shown (tentative prediction included).</summary>
        private DefinitionLayer CurrentLayerDef() => _definition?.GetLayer(_state.DisplayLayer);

        private LayerResolver ResolverFor(DefinitionLayer layer)
        {
            if (layer == null)
            {
                return null;
            }
            return _resolvers.TryGetValue(layer.Index, out var r) ? r : null;
        }

        private void OnRawKey(int vkey, int makeCode, bool e0, bool down)
        {
            var resolver = ResolverFor(CurrentLayerDef());
            var mod = KeycodeMap.ModifierFromRaw(vkey, makeCode, e0);
            if (mod != null)
            {
                string modSource = "mod:" + mod;
                if (down)
                {
                    bool already = _state.ModsDownSnapshot().Contains(mod);
                    _state.SetModifier(mod, true);
                    if (!already && resolver != null)
                    {
                        var positions = resolver.ResolveModifier(mod);
                        if (positions.Count > 0)
                        {
                            _state.AddLitSource(modSource, positions);
                            _downSources.Add(modSource);
                        }
                    }
                    else
                    {
                        _state.RefreshLitSource(modSource);
                    }
                }
                else
                {
                    _state.SetModifier(mod, false);
                    _state.RemoveLitSource(modSource);
                    _downSources.Remove(modSource);
                }
                return;
            }

            var baseToken = KeycodeMap.BaseFromRaw(vkey, makeCode, e0);
            if (baseToken == null)
            {
                return;
            }
            string sourceId = "key:" + vkey + ":" + makeCode + ":" + (e0 ? 1 : 0);
            if (down)
            {
                if (_downSources.Contains(sourceId))
                {
                    _state.RefreshLitSource(sourceId);
                    return;
                }
                _downSources.Add(sourceId);
                if (resolver != null)
                {
                    var positions = resolver.ResolveKey(baseToken, _state.ModsDownSnapshot());
                    if (positions.Count > 0)
                    {
                        _state.AddLitSource(sourceId, positions);
                    }
                }
                if (baseToken == "C_VOLUME_UP" || baseToken == "C_VOLUME_DOWN" ||
                    baseToken == "C_VOLUME_MUTE")
                {
                    _state.GlowEncoder();
                }
            }
            else
            {
                _downSources.Remove(sourceId);
                _state.RemoveLitSource(sourceId);
            }
        }

        private void OnRawMouseButton(int button, bool down)
        {
            string sourceId = "mb:" + button;
            if (down)
            {
                var resolver = ResolverFor(CurrentLayerDef());
                if (resolver != null)
                {
                    var positions = resolver.ResolveKey("MB" + button, new HashSet<string>());
                    if (positions.Count > 0)
                    {
                        _state.AddLitSource(sourceId, positions);
                        _downSources.Add(sourceId);
                    }
                }
            }
            else
            {
                _downSources.Remove(sourceId);
                _state.RemoveLitSource(sourceId);
            }
        }

        private void OnRawWheel(int delta, bool horizontal)
        {
            var layer = CurrentLayerDef();
            if (layer == null)
            {
                return;
            }
            if (layer.EncoderLeft?.Role == "scroll")
            {
                _state.GlowEncoder();
            }
            if (layer.Trackball?.Role == "scroll")
            {
                _state.GlowTrackball();
            }
        }

        private void OnRawMouseMove()
        {
            var layer = CurrentLayerDef();
            if (layer?.Trackball != null && layer.Trackball.Role != "blocked")
            {
                _state.GlowTrackball();
            }
        }

        /// <summary>
        /// Resolve a position's key definition for EVENT handling: prefer the
        /// displayed layer, then the firmware layer, then any layer.
        /// </summary>
        private LayerKeyDef ResolveKeyDef(int pos)
        {
            var display = CurrentLayerDef();
            if (display != null && display.KeysByPos.TryGetValue(pos, out var def))
            {
                return def;
            }
            var firmware = _definition?.GetLayer(_state.Layer);
            if (firmware != null && !ReferenceEquals(firmware, display) &&
                firmware.KeysByPos.TryGetValue(pos, out var def2))
            {
                return def2;
            }
            if (_definition?.Root?.Layers != null)
            {
                foreach (var l in _definition.Root.Layers)
                {
                    if (l.KeysByPos != null && l.KeysByPos.TryGetValue(pos, out var kk))
                    {
                        return kk;
                    }
                }
            }
            return null;
        }

        private void OnHoldTapEvent(int pos, bool down)
        {
            if (down)
            {
                var def = ResolveKeyDef(pos);
                _state.SetEventKey(pos, true, def?.Hold);
                // Display prediction: a layer-tap switches the shown layer
                // immediately; the firmware catches up after its hold-tap
                // resolution and confirms (or the release reverts) it.
                if (def != null && def.Kind == "layertap" && def.Layer.HasValue)
                {
                    _state.SetTentativeLayer(pos, def.Layer.Value);
                }
            }
            else
            {
                _state.SetEventKey(pos, false, null);
                _state.ClearTentativeLayer(pos);
            }
        }

        // ----- periodic UI refresh -----

        private void OnTimerTick(object sender, EventArgs e)
        {
            _state.PurgeStale();
            SaveBoundsIfDirty();
            // Close-button hover state. The window is NOACTIVATE, so polling
            // the cursor position on the UI timer is the simplest reliable
            // tracking (mouse-move messages are not guaranteed to arrive).
            bool hov = Visible && CloseButtonRect.Contains(PointToClient(Cursor.Position));
            if (hov != _closeHover)
            {
                _closeHover = hov;
                Render();
            }
            bool encGlow = _state.EncoderGlowing;
            bool tbGlow = _state.TrackballGlowing;
            if (_state.Version != _lastVersion || encGlow != _lastEncGlow || tbGlow != _lastTbGlow)
            {
                _lastVersion = _state.Version;
                Render();
                UpdateTrayText();
            }
        }

        private void UpdateTrayText()
        {
            if (_tray == null)
            {
                return;
            }
            var layer = CurrentLayerDef();
            string layerText = layer != null ? $"{layer.Index:D2} {layer.Name}" : "--";
            // Screen order is left half -> right half; the left half is the
            // peripheral, the right half is the central.
            string batt = $"{PercentText(_state.BattPeripheral)} {PercentText(_state.BattCentral)}";
            string text = $"LiNEA40 {layerText} / {batt}";
            if (text.Length > 63)
            {
                text = text.Substring(0, 63);
            }
            if (text != _lastTrayText)
            {
                _lastTrayText = text;
                try { _tray.Text = text; } catch { }
            }
        }

        private static string PercentText(int? value) =>
            value.HasValue ? value.Value + "%" : "--%";

        // ----- layered-window rendering -----

        /// <summary>
        /// Re-render the whole window surface and present it with
        /// UpdateLayeredWindow (per-pixel alpha). The surface is replaced
        /// wholesale every time, so resizes cannot leave stale strips.
        /// </summary>
        private void Render()
        {
            if (!IsHandleCreated || !Visible ||
                ClientSize.Width <= 0 || ClientSize.Height <= 0 ||
                WindowState == FormWindowState.Minimized)
            {
                return;
            }
            using (var bmp = new Bitmap(ClientSize.Width, ClientSize.Height,
                       PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    DrawScene(g);
                }
                PresentBitmap(bmp);
            }
            _lastEncGlow = _state.EncoderGlowing;
            _lastTbGlow = _state.TrackballGlowing;
        }

        private void PresentBitmap(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero;
            IntPtr old = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memDc, hBmp);
                var dst = Location;
                var size = bmp.Size;
                var src = Point.Empty;
                var blend = new BlendFunction
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA,
                };
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size,
                    memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                if (old != IntPtr.Zero)
                {
                    SelectObject(memDc, old);
                }
                if (hBmp != IntPtr.Zero)
                {
                    DeleteObject(hBmp);
                }
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // Painting goes through Render(); the form surface itself stays unused.
        protected override void OnPaint(PaintEventArgs e)
        {
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        private void DrawScene(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Grayscale AA: ClearType would bake opaque colour fringes into
            // the alpha channel of a per-pixel-alpha window.
            g.TextRenderingHint = TextRenderingHint.AntiAlias;

            // Theme + foreground alpha for this frame: every non-background
            // element (caps, borders, labels, header) is drawn with the
            // palette colors, whose alpha already carries the foreground
            // transparency factor.
            int fgTransparency = Math.Max(0, Math.Min(100, _settings.ForegroundTransparency));
            _fgFactor = (100 - fgTransparency) / 100f;
            int fgAlpha = (int)Math.Round(_fgFactor * 255);
            _pal = Palette.Get(_settings.LightTheme, fgAlpha);

            int transparency = Math.Max(0, Math.Min(100, _settings.BackgroundTransparency));
            int bgAlpha = (int)Math.Round((100 - transparency) / 100.0 * 255);

            // Background: only this fill follows the background setting,
            // and since v0.5.2 it covers ONLY the area below the header
            // band (the case behind the keys).
            using (var bg = new SolidBrush(Color.FromArgb(bgAlpha, _pal.Bg)))
            {
                g.FillRectangle(bg, 0, HeaderHeight, ClientSize.Width,
                    ClientSize.Height - HeaderHeight);
            }
            // Header band: the palette's band colour (dark slate in the
            // dark theme, light in the light theme since v0.5). v0.5.2:
            // the band belongs to the FOREGROUND group — its alpha is the
            // foreground alpha, the same factor the palette applied to
            // the header text, so band and text always fade together and
            // keep their contrast relationship. The minimum alpha of 12
            // is unchanged, so the strip stays hit-testable
            // (drag / right-click / close button) even at 100% foreground
            // transparency.
            int headerAlpha = Math.Max(fgAlpha, 12);
            using (var bg = new SolidBrush(Color.FromArgb(headerAlpha, _pal.HeaderBand)))
            {
                g.FillRectangle(bg, 0, 0, ClientSize.Width, HeaderHeight);
            }
            // Window frame: a foreground element, so it fades with the
            // foreground factor (already in the palette alpha).
            if (_pal.Border.A > 0)
            {
                using (var pen = new Pen(_pal.Border))
                {
                    g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                }
            }

            var layer = CurrentLayerDef();
            DrawHeader(g, layer);
            if (layer == null || _definition?.Root?.Layout == null)
            {
                return;
            }

            ComputeGrid(out float ox, out float oy, out float unit);
            var lit = _state.LitPositions;
            var tentative = _state.TentativePositions;
            int displayLayer = _state.DisplayLayer;
            if (displayLayer != 0 &&
                _momentaryOpeners.TryGetValue(displayLayer, out var openers))
            {
                lit.UnionWith(openers);
            }
            bool shift = _state.ShiftActive;

            foreach (var layoutKey in _definition.Root.Layout.Keys)
            {
                var rect = new RectangleF(
                    ox + (float)layoutKey.X * unit, oy + (float)layoutKey.Y * unit,
                    (float)layoutKey.W * unit, (float)layoutKey.H * unit);
                layer.KeysByPos.TryGetValue(layoutKey.Pos, out var def);
                DrawKey(g, rect, def, lit.Contains(layoutKey.Pos),
                    tentative.Contains(layoutKey.Pos), shift, unit);
            }

            var encoders = _definition.Root.Layout.Encoders;
            if (encoders != null && encoders.Count > 0)
            {
                var enc = encoders[0];
                var slot = new RectangleF(ox + (float)enc.X * unit, oy + (float)enc.Y * unit, unit, unit);
                DrawEncoder(g, slot, layer.EncoderLeft, _state.EncoderGlowing, unit);
            }

            var tb = _definition.Root.Layout.Trackball;
            if (tb != null)
            {
                var slot = new RectangleF(ox + (float)tb.X * unit, oy + (float)tb.Y * unit, unit, unit);
                DrawTrackball(g, slot, layer.Trackball, _state.TrackballGlowing, unit);
            }
        }

        private void DrawHeader(Graphics g, DefinitionLayer layer)
        {
            float scale = ScaleFactor;
            float h = HeaderHeight;
            float pad = Math.Max(6f, 10f * scale);
            var closeRect = CloseButtonRect;

            // ----- right-hand group: [dot] [BLE/USB]   [peripheral]  [central] -----
            // Typography per design-spec-v04 §5: the layer name is 13pt Bold
            // at scale 1.0; connection and battery are 10.5pt SemiBold with a
            // hard floor of 9.5pt — they never auto-shrink; instead the layer
            // label (left) yields space.
            // v0.5: every element is laid out from its MEASURED width,
            // sequentially, with explicit scaled gaps, and the group is
            // right-aligned so it ends before the close button. (v0.4 used
            // fixed "100%" slots whose origins overlapped, so the two
            // percentages collided — "46%9%".) All strings are measured and
            // drawn with the same typographic format family.
            string battP = PercentText(_state.BattPeripheral);
            string battC = PercentText(_state.BattCentral);
            var connParts = new List<string>();
            if (_state.BleConnected)
            {
                connParts.Add("BLE");
            }
            if (_state.UsbConnected)
            {
                connParts.Add("USB");
            }
            bool connected = connParts.Count > 0;
            string connText = connected ? string.Join("+", connParts) : "未接続";

            float headerTextSize = Math.Max(9.5f, 10.5f * scale);
            float dotD = Math.Max(4f, 9f * scale);
            float dotGap = Math.Max(3f, 4f * scale);     // dot -> connection text
            float groupGap = Math.Max(6f, 10f * scale);  // connection text -> battery group
            float battGap = Math.Max(4f, 6f * scale);    // between the two percentages
            float labelGap = Math.Max(4f, 8f * scale);   // layer label -> right group
            float connW, battPW, battCW;
            using (var battFont = MakeFont(headerTextSize, FontStyle.Regular, true))
            {
                connW = g.MeasureString(connText, battFont, int.MaxValue, MeasureFormat).Width;
                battPW = g.MeasureString(battP, battFont, int.MaxValue, MeasureFormat).Width;
                battCW = g.MeasureString(battC, battFont, int.MaxValue, MeasureFormat).Width;
            }
            float groupW = dotD + dotGap + connW + groupGap + battPW + battGap + battCW;
            float battRight = closeRect.Left - Math.Max(3f, 4f * scale);
            float groupX = battRight - groupW;
            float connX = groupX + dotD + dotGap;
            float battPX = connX + connW + groupGap;
            float battCX = battPX + battPW + battGap;

            // ----- layer label (left), fitted into the remaining space -----
            string layerText = layer != null ? $"{layer.Index:D2} {layer.Name}" : "-- ------";
            float layerAvail = Math.Max(10f, groupX - pad - labelGap);
            float layerSize = FitFontSize(g, layerText, 13f * scale, layerAvail, 6.5f, FontStyle.Bold);
            float layerTextW = 0f;
            using (var font = MakeFont(layerSize, FontStyle.Bold, false))
            using (var brush = new SolidBrush(_pal.HeaderText))
            using (var fmt = TextFormat(StringAlignment.Near))
            {
                layerTextW = g.MeasureString(layerText, font, int.MaxValue, MeasureFormat).Width;
                g.DrawString(layerText, font, brush,
                    new RectangleF(pad, 0, layerAvail, h), fmt);
            }

            // Tentative (predicted) layer: amber dot right after the name.
            if (_state.HasTentative)
            {
                float td = dotD * 0.85f;
                float tx = pad + layerTextW + Math.Max(3f, 5f * scale);
                if (tx + td < groupX)
                {
                    using (var dot = new SolidBrush(_pal.TentDot))
                    {
                        g.FillEllipse(dot, tx, (h - td) / 2f, td, td);
                    }
                }
            }

            // ----- connection dot + text -----
            float dotY = (h - dotD) / 2f;
            using (var dot = new SolidBrush(connected ? _pal.DotOn : _pal.DotOff))
            {
                g.FillEllipse(dot, groupX, dotY, dotD, dotD);
            }
            using (var font = MakeFont(headerTextSize, FontStyle.Regular, true))
            using (var brush = new SolidBrush(_pal.HeaderDim))
            using (var fmt = TextFormat(StringAlignment.Near))
            {
                g.DrawString(connText, font, brush,
                    new RectangleF(connX, 0, connW + 2, h), fmt);
            }

            // ----- battery: peripheral (left half) then central (right) -----
            // Each value starts exactly where the previous element ended
            // (plus its gap), so values of any width (0%..100%, "--%") can
            // never overlap.
            using (var font = MakeFont(headerTextSize, FontStyle.Regular, true))
            using (var fmt = TextFormat(StringAlignment.Near))
            {
                DrawBatteryValue(g, font, fmt, battP, _state.BattPeripheral,
                    battPX, battPW + 2, h);
                DrawBatteryValue(g, font, fmt, battC, _state.BattCentral,
                    battCX, battCW + 2, h);
            }

            // ----- close (×) button -----
            DrawCloseButton(g, closeRect);

            // Subtle separator under the header strip (fades with the
            // foreground, like the frame).
            using (var pen = new Pen(Color.FromArgb(Math.Min(70, (int)_pal.Border.A), _pal.Border)))
            {
                g.DrawLine(pen, pad, h - 0.5f, ClientSize.Width - pad, h - 0.5f);
            }
        }

        /// <summary>One header battery value; values below 20% take the spec's low-battery tint.</summary>
        private void DrawBatteryValue(Graphics g, Font font, StringFormat fmt,
            string text, int? value, float x, float w, float h)
        {
            var color = (value.HasValue && value.Value < 20) ? _pal.BattLow : _pal.HeaderDim;
            using (var brush = new SolidBrush(color))
            {
                g.DrawString(text, font, brush, new RectangleF(x, 0, w, h), fmt);
            }
        }

        private void DrawCloseButton(Graphics g, RectangleF rect)
        {
            if (_closeHover)
            {
                // Hover wash in the header text colour: white on the dark
                // band (dark theme), dark on the light band (light theme).
                int a = Math.Max(50, (int)Math.Round(70 * _fgFactor));
                using (var bg = new SolidBrush(Color.FromArgb(a, _pal.HeaderText)))
                {
                    g.FillRectangle(bg, rect);
                }
            }
            // The glyph keeps a minimum alpha so the button never fully
            // vanishes, even at 100% foreground transparency.
            int glyphAlpha = Math.Max(_pal.HeaderText.A, _closeHover ? 255 : 150);
            float size = Math.Max(9f, 12f * ScaleFactor);
            using (var font = MakeFont(size, FontStyle.Bold, false))
            using (var brush = new SolidBrush(Color.FromArgb(glyphAlpha, _pal.HeaderText)))
            using (var fmt = TextFormat(StringAlignment.Center))
            {
                g.DrawString("×", font, brush, rect, fmt);
            }
        }

        private void ComputeGrid(out float ox, out float oy, out float unit)
        {
            float pad = Math.Max(4f, 10f * ScaleFactor);
            float availW = ClientSize.Width - pad * 2;
            float availH = ClientSize.Height - HeaderHeight - pad;
            unit = Math.Min(availW / GridUnitsW, availH / GridUnitsH);
            if (unit < 4)
            {
                unit = 4;
            }
            float gridW = unit * GridUnitsW;
            float gridH = unit * GridUnitsH;
            ox = (ClientSize.Width - gridW) / 2f;
            oy = HeaderHeight + (ClientSize.Height - HeaderHeight - gridH) / 2f;
        }

        private static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ----- text fitting -----

        /// <summary>Grid unit (px) at the design size 520×212; key text sizes are specified relative to it.</summary>
        private const float DesignUnit = 500f / 13f;

        private static readonly StringFormat MeasureFormat = CreateMeasureFormat();

        // "Segoe UI Semibold" is a separate family on Windows 10/11; resolve
        // it once. When it is missing, semibold requests fall back to Bold.
        private static readonly string SemiboldFamily = ResolveSemiboldFamily();

        private static string ResolveSemiboldFamily()
        {
            try
            {
                using (var fc = new InstalledFontCollection())
                {
                    foreach (var f in fc.Families)
                    {
                        if (string.Equals(f.Name, "Segoe UI Semibold", StringComparison.OrdinalIgnoreCase))
                        {
                            return "Segoe UI Semibold";
                        }
                    }
                }
            }
            catch
            {
                // Fall through to the Bold fallback.
            }
            return null;
        }

        private static Font MakeFont(float size, FontStyle style, bool semibold)
        {
            if (semibold)
            {
                if (SemiboldFamily != null)
                {
                    return new Font(SemiboldFamily, size, FontStyle.Regular);
                }
                return new Font("Segoe UI", size, FontStyle.Bold);
            }
            return new Font("Segoe UI", size, style);
        }

        private static StringFormat CreateMeasureFormat()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            return f;
        }

        /// <summary>
        /// The format ALL overlay text is drawn with. It is built from the
        /// same GenericTypographic base as <see cref="MeasureFormat"/>:
        /// v0.4 measured with the typographic format but drew with the
        /// default StringFormat, whose glyph runs render wider than the
        /// typographic measure — centred strings were clipped on both ends
        /// ("Shift+Win+" showed as "hift+Win+"). Measuring and drawing with
        /// one format family makes a fitted string fit when drawn, too.
        /// </summary>
        private static StringFormat TextFormat(StringAlignment align)
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.Alignment = align;
            f.LineAlignment = StringAlignment.Center;
            f.Trimming = StringTrimming.None;
            f.FormatFlags |= StringFormatFlags.NoWrap;
            return f;
        }

        private static float MeasureWidth(Graphics g, string text, float size,
            FontStyle style = FontStyle.Regular, bool semibold = false)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0f;
            }
            using (var font = MakeFont(size, style, semibold))
            {
                return g.MeasureString(text, font, int.MaxValue, MeasureFormat).Width;
            }
        }

        /// <summary>
        /// Shrink a font size in 0.5pt steps until the text fits maxWidth
        /// (never below minSize). Used for key labels, sub labels and the
        /// header so long text scales down instead of being ellipsised.
        /// </summary>
        private static float FitFontSize(Graphics g, string text, float startSize,
            float maxWidth, float minSize, FontStyle style, bool semibold = false)
        {
            if (string.IsNullOrEmpty(text))
            {
                return startSize;
            }
            float size = startSize;
            while (size > minSize)
            {
                using (var font = MakeFont(size, style, semibold))
                {
                    if (g.MeasureString(text, font, int.MaxValue, MeasureFormat).Width <= maxWidth)
                    {
                        break;
                    }
                }
                size -= 0.5f;
            }
            return Math.Max(minSize, size);
        }

        private void DrawKey(Graphics g, RectangleF cell, LayerKeyDef def, bool lit, bool tentative, bool shift, float unit)
        {
            float gap = unit * 0.07f;
            var rect = new RectangleF(
                cell.X + gap / 2, cell.Y + gap / 2,
                cell.Width - gap, cell.Height - gap);
            string kind = def?.Kind ?? "none";

            Color face, border, text, sub;
            if (lit)
            {
                face = _pal.Accent; border = _pal.AccentBorder;
                text = _pal.LitText; sub = _pal.AccentSub;
            }
            else if (kind == "trans")
            {
                face = _pal.TransFace; border = _pal.TransBorder; text = _pal.TransText; sub = _pal.TransText;
            }
            else if (kind == "none")
            {
                face = _pal.NoneFace; border = _pal.NoneBorder; text = _pal.NoneText; sub = _pal.NoneText;
            }
            else
            {
                face = _pal.KeyFace; border = _pal.KeyBorder; text = _pal.KeyText; sub = _pal.KeySubText;
            }
            if (!lit && tentative)
            {
                // This held layer-tap is causing the predicted layer display:
                // mark its frame with the spec's tentative colour.
                border = _pal.TentBorder;
            }

            using (var path = RoundedRect(rect, unit * 0.14f))
            using (var brush = new SolidBrush(face))
            using (var pen = new Pen(border))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            // Display transforms: letters are lowercase normally and become
            // uppercase (and symbols shift) only while Shift is active; the
            // sub label loses redundant modifier prefixes ("Ctrl: Ctrl+V"
            // becomes "Ctrl+V").
            string rawLabel = def?.Label ?? "";
            string label = shift ? KeycodeMap.ShiftedLabel(rawLabel)
                                 : KeycodeMap.UnshiftedLabel(rawLabel);
            string subLabel = KeycodeMap.CompactSub(def?.Sub);

            // Key text: main label 12pt SemiBold, sub label 8pt Regular at
            // the design unit (v0.5: raised from the spec's 10.5pt / 7.5pt
            // for legibility). Auto-fit may only shrink down to the v0.2
            // floors (5.5pt / 4.5pt). The main label's fitted size is
            // quantized DOWN to whole points, so neighbouring keys share a
            // small set of sizes instead of a ragged mix of half points
            // (flooring can only shrink, so the fit still holds).
            float textW = rect.Width - 2f;
            const float labelMin = 5.5f;
            float labelBase = 12f * unit / DesignUnit;
            float labelSize = FitFontSize(g, label,
                labelBase, textW, labelMin, FontStyle.Regular, true);
            labelSize = Math.Max(labelMin, (float)Math.Floor(labelSize));
            if (labelSize <= labelMin + 0.01f)
            {
                // Last resort: try the shortened form ("Backspace" -> "Bs").
                string shorter = KeycodeMap.ShortenLabel(label);
                if (!string.Equals(shorter, label, StringComparison.Ordinal))
                {
                    label = shorter;
                    labelSize = FitFontSize(g, label,
                        labelBase, textW, labelMin, FontStyle.Regular, true);
                    labelSize = Math.Max(labelMin, (float)Math.Floor(labelSize));
                }
            }
            float subSize = 0f;
            if (!string.IsNullOrEmpty(subLabel))
            {
                float subBase = 8f * unit / DesignUnit;
                const float subMin = 4.5f;
                subSize = FitFontSize(g, subLabel, subBase, textW, subMin, FontStyle.Regular);
                if (MeasureWidth(g, subLabel, subSize) > textW)
                {
                    // Still too wide at the minimum size: apply progressively
                    // stronger compaction tiers (see KeycodeMap.CompactSubMore)
                    // until it fits; clipping is only the final fallback.
                    foreach (int tier in new[] { 2, 3, 4, 5, 6 })
                    {
                        string compacted = KeycodeMap.CompactSubMore(subLabel, tier);
                        if (string.Equals(compacted, subLabel, StringComparison.Ordinal))
                        {
                            continue;
                        }
                        subLabel = compacted;
                        subSize = FitFontSize(g, subLabel, subBase, textW, subMin, FontStyle.Regular);
                        if (MeasureWidth(g, subLabel, subSize) <= textW)
                        {
                            break;
                        }
                    }
                }
            }

            using (var labelFont = MakeFont(labelSize, FontStyle.Regular, true))
            using (var subFont = string.IsNullOrEmpty(subLabel) ? null : MakeFont(subSize, FontStyle.Regular, false))
            using (var textBrush = new SolidBrush(text))
            using (var subBrush = new SolidBrush(sub))
            using (var center = TextFormat(StringAlignment.Center))
            {
                // Clip to the key so an over-long string can never spill onto
                // neighbouring keys (ellipsis is not used at all). The draw
                // format is the same typographic family as the measure
                // format, so a string that measured as fitting draws as
                // fitting (v0.4's default-format drawing clipped centred
                // subs on both ends).
                var clipState = g.Save();
                g.SetClip(rect);
                if (subFont != null)
                {
                    var labelRect = new RectangleF(rect.X, rect.Y + rect.Height * 0.10f,
                        rect.Width, rect.Height * 0.48f);
                    var subRect = new RectangleF(rect.X, rect.Y + rect.Height * 0.56f,
                        rect.Width, rect.Height * 0.36f);
                    g.DrawString(label, labelFont, textBrush, labelRect, center);
                    g.DrawString(subLabel, subFont, subBrush, subRect, center);
                }
                else
                {
                    g.DrawString(label, labelFont, textBrush, rect, center);
                }
                g.Restore(clipState);
            }
        }

        private void DrawEncoder(Graphics g, RectangleF slot, EncoderRoleDef role, bool glow, float unit)
        {
            float d = Math.Min(slot.Width, slot.Height) * 0.94f;
            var rect = new RectangleF(
                slot.X + (slot.Width - d) / 2f, slot.Y + (slot.Height - d) / 2f, d, d);
            using (var brush = new SolidBrush(glow ? _pal.Accent : _pal.EncFace))
            using (var pen = new Pen(glow ? _pal.AccentBorder : _pal.EncBorder, 1.2f))
            {
                g.FillEllipse(brush, rect);
                g.DrawEllipse(pen, rect);
            }
            var inner = new RectangleF(rect.X + d * 0.22f, rect.Y + d * 0.22f, d * 0.56f, d * 0.56f);
            using (var pen = new Pen(_pal.EncInner))
            {
                g.DrawEllipse(pen, inner);
            }
            string text = EncoderShortText(role);
            float size = FitFontSize(g, text,
                Math.Max(6f, Math.Min(11f, unit * 0.20f)), d * 0.86f, 5f, FontStyle.Bold);
            using (var font = MakeFont(size, FontStyle.Bold, false))
            using (var brush = new SolidBrush(glow ? _pal.LitText : _pal.EncText))
            using (var fmt = TextFormat(StringAlignment.Center))
            {
                g.DrawString(text, font, brush, rect, fmt);
            }
        }

        private static string EncoderShortText(EncoderRoleDef role)
        {
            if (role == null)
            {
                return "ENC";
            }
            if (role.Role == "volume")
            {
                return "VOL";
            }
            // Extract direction arrows (counter-clockwise first, then clockwise).
            string arrows = "";
            foreach (var s in new[] { role.Ccw, role.Cw })
            {
                if (s == null)
                {
                    continue;
                }
                foreach (char c in s)
                {
                    if (c == '↑' || c == '↓' || c == '←' || c == '→')
                    {
                        if (!arrows.Contains(c.ToString()))
                        {
                            arrows += c;
                        }
                    }
                }
            }
            return arrows.Length > 0 ? arrows : "ENC";
        }

        private void DrawTrackball(Graphics g, RectangleF slot, TrackballRoleDef tb, bool glow, float unit)
        {
            float d = Math.Min(slot.Width, slot.Height) * 0.98f;
            var rect = new RectangleF(
                slot.X + (slot.Width - d) / 2f, slot.Y + (slot.Height - d) / 2f, d, d);
            bool blocked = tb?.Role == "blocked";
            using (var brush = new SolidBrush(glow ? _pal.Accent : _pal.BallFace))
            using (var pen = new Pen(glow ? _pal.AccentBorder : _pal.BallBorder, 1.2f))
            {
                g.FillEllipse(brush, rect);
                g.DrawEllipse(pen, rect);
            }
            // Highlight for a ball-like feel (also fades with the foreground).
            var hl = new RectangleF(rect.X + d * 0.24f, rect.Y + d * 0.14f, d * 0.34f, d * 0.22f);
            using (var brush = new SolidBrush(Color.FromArgb((int)Math.Round(70 * _fgFactor), 255, 255, 255)))
            {
                g.FillEllipse(brush, hl);
            }
            string label = tb?.Label ?? "";
            if (!string.IsNullOrEmpty(label))
            {
                // Fit to the circle's chord at the label's height (~0.88d)
                // and clip to the slot, so the role label stays inside its
                // cell (v0.4's wider default-format drawing let it spill
                // outside the ball area).
                float size = FitFontSize(g, label,
                    Math.Max(5.5f, Math.Min(10f, unit * 0.155f)), d * 0.88f, 4.5f, FontStyle.Regular);
                var labelRect = new RectangleF(rect.X, rect.Y + d * 0.58f, d, d * 0.30f);
                using (var font = MakeFont(size, FontStyle.Regular, false))
                using (var brush = new SolidBrush(blocked && !glow
                    ? _pal.BallLabelDim
                    : _pal.BallLabel))
                using (var fmt = TextFormat(StringAlignment.Center))
                {
                    var clipState = g.Save();
                    g.SetClip(slot);
                    g.DrawString(label, font, brush, labelRect, fmt);
                    g.Restore(clipState);
                }
            }
        }

        // ----- UpdateLayeredWindow plumbing -----

        private const uint ULW_ALPHA = 0x00000002;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfoNative
        {
            public NativePoint Reserved;
            public NativePoint MaxSize;
            public NativePoint MaxPosition;
            public NativePoint MinTrackSize;
            public NativePoint MaxTrackSize;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
            ref Point pptDst, ref Size psize, IntPtr hdcSrc, ref Point pptSrc,
            uint crKey, ref BlendFunction pblend, uint dwFlags);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowLong(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
