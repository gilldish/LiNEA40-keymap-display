using System;
using System.IO;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// Best-effort diagnostic log (debug.log next to the exe, falling back to
    /// %AppData%\LiNEA40KeymapDisplay). Used mainly to diagnose raw-input
    /// device acceptance: at startup every raw input device is enumerated
    /// with its name, type and accept/reject decision, and the first keyboard
    /// events (accepted and rejected) are recorded. Logging must never break
    /// the app, so every failure is swallowed.
    /// </summary>
    public static class DebugLog
    {
        private static readonly object Gate = new object();
        private static string _path;
        private static bool _initialized;

        public static string FilePath => _path;

        public static void Init()
        {
            lock (Gate)
            {
                if (_initialized)
                {
                    return;
                }
                _initialized = true;
                _path = PickPath();
                if (_path != null)
                {
                    try
                    {
                        var info = new FileInfo(_path);
                        if (info.Exists && info.Length > 1024 * 1024)
                        {
                            // Rotate once so the log cannot grow unbounded.
                            var old = _path + ".old";
                            try { File.Delete(old); } catch { }
                            try { File.Move(_path, old); } catch { }
                        }
                    }
                    catch
                    {
                        // Non-fatal.
                    }
                }
            }
            Write("=== LiNEA40KeymapDisplay start ===");
        }

        private static string PickPath()
        {
            var exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debug.log");
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                }
                return exePath;
            }
            catch
            {
                // Exe folder not writable: fall back to %AppData%.
            }
            try
            {
                Directory.CreateDirectory(SettingsStore.AppDataDir);
                return Path.Combine(SettingsStore.AppDataDir, "debug.log");
            }
            catch
            {
                return null;
            }
        }

        public static void Write(string message)
        {
            if (!_initialized || _path == null)
            {
                return;
            }
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(_path,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine);
                }
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }
}
