using System;
using System.Drawing;
using System.Windows.Forms;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// Settings dialog. Every control applies LIVE to the overlay window
    /// (no OK button). Opened from the tray menu — also the only place to
    /// change settings while click-through is enabled.
    ///
    /// v0.3: three linked transparency sliders. "全体" (master) is a
    /// relative control: dragging it shifts "背景" (background) and
    /// "キー・文字" (foreground) by the same delta, strictly preserving
    /// their difference (when either one reaches 0 or 100, both stop).
    /// The master's thumb position simply tracks the background value —
    /// it has no absolute meaning of its own, and only the background and
    /// foreground values are persisted.
    ///
    /// v0.5.2: the theme combo lists ライト first (the first-launch
    /// default is now light). The slider labels spell out the v0.5.2
    /// grouping: "背景（下部）" fades only the case below the header
    /// band, while "キー・文字・帯" fades the caps/labels AND the header
    /// band together with the header text.
    /// </summary>
    public sealed class SettingsForm : Form
    {
        private readonly MainForm _main;
        private bool _loading = true;

        private TrackBar _masterBar;
        private Label _masterValue;
        private TrackBar _bgBar;
        private Label _bgValue;
        private TrackBar _fgBar;
        private Label _fgValue;
        private int _masterPrev; // last master position (= background value at that time)
        private ComboBox _themeCombo;
        private CheckBox _topMostBox;
        private CheckBox _clickThroughBox;
        private CheckBox _autoStartBox;
        private Label _definitionInfo;
        private Label _statusLabel;
        private Timer _timer;

        public SettingsForm(MainForm main)
        {
            _main = main;

            Text = "LiNEA40 キーマップ表示 - 設定";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(368, 408);
            Font = new Font("Segoe UI", 9f);

            BuildControls();
            RefreshFromSettings();
            RefreshDefinitionInfo();
            _loading = false;

            _timer = new Timer { Interval = 500 };
            _timer.Tick += (s, e) =>
            {
                if (Visible)
                {
                    UpdateStatus();
                }
            };
            _timer.Start();
        }

        private TrackBar MakeSlider(int y)
        {
            return new TrackBar
            {
                Location = new Point(104, y),
                Size = new Size(196, 32),
                Minimum = 0,
                Maximum = 100,
                TickFrequency = 10,
                SmallChange = 1,
                LargeChange = 5,
            };
        }

        private Label MakeRowLabel(string text, int y)
        {
            return new Label
            {
                Text = text,
                Location = new Point(16, y + 6),
                Size = new Size(88, 20),
            };
        }

        private Label MakeValueLabel(int y)
        {
            return new Label
            {
                Location = new Point(304, y + 6),
                Size = new Size(48, 20),
            };
        }

        private void BuildControls()
        {
            // --- three linked transparency sliders ---
            Controls.Add(MakeRowLabel("全体（連動）", 14));
            _masterBar = MakeSlider(14);
            _masterValue = MakeValueLabel(14);
            _masterBar.ValueChanged += (s, e) => OnMasterChanged();
            Controls.Add(_masterBar);
            Controls.Add(_masterValue);

            Controls.Add(MakeRowLabel("背景（下部）", 50));
            _bgBar = MakeSlider(50);
            _bgValue = MakeValueLabel(50);
            _bgBar.ValueChanged += (s, e) =>
            {
                _bgValue.Text = _bgBar.Value + "%";
                if (_loading) return;
                _main.Settings.BackgroundTransparency = _bgBar.Value;
                // The master thumb tracks the background value.
                SetMasterPosition(_bgBar.Value);
                _main.ApplyWindowSettings();
            };
            Controls.Add(_bgBar);
            Controls.Add(_bgValue);

            Controls.Add(MakeRowLabel("キー・文字・帯", 86));
            _fgBar = MakeSlider(86);
            _fgValue = MakeValueLabel(86);
            _fgBar.ValueChanged += (s, e) =>
            {
                _fgValue.Text = _fgBar.Value + "%";
                if (_loading) return;
                _main.Settings.ForegroundTransparency = _fgBar.Value;
                _main.ApplyWindowSettings();
            };
            Controls.Add(_fgBar);
            Controls.Add(_fgValue);

            // --- theme ---
            var themeLabel = new Label
            {
                Text = "テーマ",
                Location = new Point(16, 130),
                Size = new Size(88, 20),
            };
            _themeCombo = new ComboBox
            {
                Location = new Point(104, 126),
                Size = new Size(120, 24),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            // v0.5.2: light is listed first (it is also the first-launch
            // default). Index 0 = light, index 1 = dark.
            _themeCombo.Items.Add("ライト");
            _themeCombo.Items.Add("ダーク");
            _themeCombo.SelectedIndexChanged += (s, e) =>
            {
                if (_loading) return;
                _main.Settings.LightTheme = _themeCombo.SelectedIndex == 0;
                _main.ApplyWindowSettings();
            };
            Controls.Add(themeLabel);
            Controls.Add(_themeCombo);

            _topMostBox = new CheckBox
            {
                Text = "常に最前面に表示",
                Location = new Point(16, 160),
                Size = new Size(220, 22),
            };
            _topMostBox.CheckedChanged += (s, e) =>
            {
                if (_loading) return;
                _main.Settings.TopMost = _topMostBox.Checked;
                _main.ApplyWindowSettings();
            };

            _clickThroughBox = new CheckBox
            {
                Text = "クリック透過（キー部分は透過、ヘッダーは操作可能）",
                Location = new Point(16, 186),
                Size = new Size(336, 22),
            };
            _clickThroughBox.CheckedChanged += (s, e) =>
            {
                if (_loading) return;
                _main.Settings.ClickThrough = _clickThroughBox.Checked;
                _main.ApplyWindowSettings();
            };

            _autoStartBox = new CheckBox
            {
                Text = "Windows 起動時に自動起動",
                Location = new Point(16, 212),
                Size = new Size(260, 22),
            };
            _autoStartBox.CheckedChanged += (s, e) =>
            {
                if (_loading) return;
                _main.Settings.AutoStart = _autoStartBox.Checked;
                _main.Settings.ApplyAutoStart();
                _main.Settings.Save();
            };

            var defTitle = new Label
            {
                Text = "定義ファイル",
                Font = new Font(Font, FontStyle.Bold),
                Location = new Point(16, 246),
                Size = new Size(160, 20),
            };
            _definitionInfo = new Label
            {
                Location = new Point(16, 268),
                Size = new Size(336, 44),
            };
            var updateButton = new Button
            {
                Text = "定義を更新",
                Location = new Point(16, 316),
                Size = new Size(120, 28),
            };
            updateButton.Click += (s, e) => _main.RunDefinitionUpdate();

            _statusLabel = new Label
            {
                Location = new Point(16, 356),
                Size = new Size(336, 44),
                ForeColor = Color.FromArgb(96, 101, 110),
            };

            Controls.Add(_topMostBox);
            Controls.Add(_clickThroughBox);
            Controls.Add(_autoStartBox);
            Controls.Add(defTitle);
            Controls.Add(_definitionInfo);
            Controls.Add(updateButton);
            Controls.Add(_statusLabel);
        }

        /// <summary>
        /// Move the master thumb (and its reference point) without firing
        /// the master logic: the master position simply mirrors the
        /// background transparency value.
        /// </summary>
        private void SetMasterPosition(int value)
        {
            bool wasLoading = _loading;
            _loading = true;
            _masterBar.Value = Math.Max(0, Math.Min(100, value));
            _loading = wasLoading;
            _masterValue.Text = _masterBar.Value + "%";
            _masterPrev = _masterBar.Value;
        }

        /// <summary>
        /// Master slider: apply the drag delta to BOTH the background and
        /// the foreground, preserving their difference exactly. If one of
        /// them would leave 0–100, the delta is clamped so both stop
        /// together. Afterwards the thumb snaps back to the background
        /// value, which is the position it tracks.
        /// </summary>
        private void OnMasterChanged()
        {
            _masterValue.Text = _masterBar.Value + "%";
            if (_loading) return;
            int delta = _masterBar.Value - _masterPrev;
            if (delta == 0)
            {
                return;
            }
            int b = _main.Settings.BackgroundTransparency;
            int c = _main.Settings.ForegroundTransparency;
            int allowed = delta;
            if (allowed > 0)
            {
                allowed = Math.Min(allowed, Math.Min(100 - b, 100 - c));
            }
            else
            {
                allowed = Math.Max(allowed, Math.Max(-b, -c));
            }
            if (allowed != 0)
            {
                b += allowed;
                c += allowed;
                _main.Settings.BackgroundTransparency = b;
                _main.Settings.ForegroundTransparency = c;
                _loading = true;
                _bgBar.Value = b;
                _bgValue.Text = b + "%";
                _fgBar.Value = c;
                _fgValue.Text = c + "%";
                _loading = false;
                _main.ApplyWindowSettings();
            }
            // Whether the full delta applied or it clamped, the thumb
            // returns to tracking the background value.
            SetMasterPosition(_main.Settings.BackgroundTransparency);
        }

        /// <summary>Sync the controls from the current settings (e.g. after the tray menu toggled auto-start).</summary>
        public void RefreshFromSettings()
        {
            _loading = true;
            var s = _main.Settings;
            _bgBar.Value = Math.Max(0, Math.Min(100, s.BackgroundTransparency));
            _bgValue.Text = _bgBar.Value + "%";
            _fgBar.Value = Math.Max(0, Math.Min(100, s.ForegroundTransparency));
            _fgValue.Text = _fgBar.Value + "%";
            _themeCombo.SelectedIndex = s.LightTheme ? 0 : 1;
            _topMostBox.Checked = s.TopMost;
            _clickThroughBox.Checked = s.ClickThrough;
            _autoStartBox.Checked = s.AutoStart;
            _loading = false;
            SetMasterPosition(_bgBar.Value);
        }

        public void RefreshDefinitionInfo()
        {
            var def = _main.Definition;
            if (def == null)
            {
                _definitionInfo.Text = "定義が読み込まれていません。";
                return;
            }
            _definitionInfo.Text =
                $"生成日時: {def.GeneratedAtText}\n" +
                $"元コミット: {def.Commit}（{def.Origin}）";
        }

        private void UpdateStatus()
        {
            var state = _main.State;
            var def = _main.Definition;
            var layer = def?.GetLayer(state.DisplayLayer);
            string layerText = layer != null ? $"{layer.Index:D2} {layer.Name}" : "--";
            if (state.HasTentative)
            {
                layerText += "（予測表示中）";
            }
            string conn = state.BleConnected && state.UsbConnected ? "BLE + USB"
                : state.BleConnected ? "BLE"
                : state.UsbConnected ? "USB" : "未接続";
            string battC = state.BattCentral.HasValue ? state.BattCentral + "%" : "--%";
            string battP = state.BattPeripheral.HasValue ? state.BattPeripheral + "%" : "--%";
            _statusLabel.Text =
                $"現在のレイヤー: {layerText}（{conn}）\n" +
                $"バッテリー: 左 {battP} / 右 {battC}";
        }

        // The settings window is a singleton for the app's lifetime: the X
        // button hides it instead of destroying it.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer?.Stop();
                _timer?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
