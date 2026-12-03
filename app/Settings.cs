using System;
using System.IO;
using Newtonsoft.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LiNEA40KeymapDisplay
{
    public sealed class AppSettings
    {
        public int? X { get; set; }
        public int? Y { get; set; }
        public int Width { get; set; } = 520;
        public int Height { get; set; } = 212;

        /// <summary>
        /// v0.1 legacy field: whole-window opacity (0.2–1.0). Kept only so old
        /// settings.json files still deserialize; migrated into
        /// <see cref="BackgroundTransparency"/> on load and written back as null.
        /// </summary>
        public double? Opacity { get; set; }

        /// <summary>
        /// v0.2: background-only transparency, in percent (0 = opaque
        /// background, 100 = background fully gone, keys/text stay opaque).
        /// -1 is the "not set yet" sentinel resolved by <see cref="Normalize"/>.
        /// </summary>
        public int BackgroundTransparency { get; set; } = -1;

        /// <summary>
        /// v0.3: foreground transparency, in percent (0 = key caps, borders,
        /// labels and header text fully opaque, 100 = foreground invisible).
        /// Applied as an alpha multiplier over every non-background element.
        /// </summary>
        public int ForegroundTransparency { get; set; } = 0;

        /// <summary>
        /// v0.3: false = dark theme, true = light theme.
        /// v0.5.2: the first-launch default is the LIGHT theme. This
        /// initializer only fills in the value when no settings file (or no
        /// LightTheme entry in it) exists; a theme the user already saved
        /// is loaded as-is and never overridden.
        /// </summary>
        public bool LightTheme { get; set; } = true;

        public bool TopMost { get; set; } = true;
        public bool ClickThrough { get; set; } = false;
        public bool AutoStart { get; set; } = true;
        public bool FirstRun { get; set; } = true;
        public string DefinitionPath { get; set; }

        [JsonIgnore]
        public bool IsFirstRunEver { get; private set; }

        public static AppSettings Load()
        {
            foreach (var path in SettingsStore.CandidatePaths())
            {
                try
                {
                    if (File.Exists(path))
                    {
                        var s = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(path));
                        if (s != null)
                        {
                            s.IsFirstRunEver = false;
                            s.Normalize();
                            return s;
                        }
                    }
                }
                catch
                {
                    // Ignore corrupt settings and fall through to defaults.
                }
            }
            var fresh = new AppSettings { IsFirstRunEver = true };
            fresh.Normalize();
            return fresh;
        }

        /// <summary>
        /// Resolve the BackgroundTransparency sentinel: migrate from the v0.1
        /// whole-window Opacity when present (transparency% = (1-opacity)*100,
        /// so the old default 0.95 becomes 5%), otherwise default to 5%.
        /// </summary>
        public void Normalize()
        {
            if (BackgroundTransparency < 0)
            {
                double old = Opacity ?? 0.95;
                old = Math.Max(0.2, Math.Min(1.0, old));
                BackgroundTransparency = (int)Math.Round((1.0 - old) * 100);
            }
            BackgroundTransparency = Math.Max(0, Math.Min(100, BackgroundTransparency));
            ForegroundTransparency = Math.Max(0, Math.Min(100, ForegroundTransparency));
        }

        public void Save()
        {
            Normalize();
            // The legacy field has been migrated; stop writing it so new
            // settings files carry only the v0.2 semantics.
            Opacity = null;
            SettingsStore.Save(this);
        }

        /// <summary>Apply the auto-start preference to HKCU\...\Run.</summary>
        public void ApplyAutoStart()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                           @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
                {
                    if (key == null)
                    {
                        return;
                    }
                    if (AutoStart)
                    {
                        key.SetValue("LiNEA40KeymapDisplay",
                            "\"" + Application.ExecutablePath + "\"");
                    }
                    else
                    {
                        key.DeleteValue("LiNEA40KeymapDisplay", throwOnMissingValue: false);
                    }
                }
            }
            catch
            {
                // Registry failures must never crash the overlay.
            }
        }
    }

    public static class SettingsStore
    {
        public static string AppDataDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LiNEA40KeymapDisplay");

        private const string SettingsFileName = "settings.json";

        public static string[] CandidatePaths()
        {
            return new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, SettingsFileName),
                Path.Combine(AppDataDir, SettingsFileName),
            };
        }

        public static void Save(AppSettings settings)
        {
            var json = JsonConvert.SerializeObject(settings, Formatting.Indented);

            // Prefer the exe folder (portable install); fall back to %AppData%.
            var exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, SettingsFileName);
            try
            {
                File.WriteAllText(exePath, json);
                return;
            }
            catch
            {
                // fall through
            }
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(Path.Combine(AppDataDir, SettingsFileName), json);
            }
            catch
            {
                // Last resort: give up silently; settings just won't persist.
            }
        }
    }
}
