using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace LiNEA40KeymapDisplay
{
    /// <summary>Runtime-generated tray icon (no external .ico asset needed).</summary>
    public static class AppIcon
    {
        private static Icon _icon;

        public static Icon Create()
        {
            if (_icon != null)
            {
                return _icon;
            }
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var path = RoundedRect(new RectangleF(1, 1, 30, 30), 7))
                using (var bg = new SolidBrush(Color.FromArgb(38, 42, 48)))
                {
                    g.FillPath(bg, path);
                }
                // Two rows of key squares.
                using (var keyBrush = new SolidBrush(Color.FromArgb(148, 178, 224)))
                {
                    for (int row = 0; row < 2; row++)
                    {
                        for (int col = 0; col < 3; col++)
                        {
                            var r = new RectangleF(6 + col * 6.5f, 7 + row * 6.5f, 4.6f, 4.6f);
                            using (var p = RoundedRect(r, 1.6f))
                            {
                                g.FillPath(keyBrush, p);
                            }
                        }
                    }
                }
                // Trackball dot.
                using (var ball = new SolidBrush(Color.FromArgb(226, 232, 238)))
                {
                    g.FillEllipse(ball, 12.5f, 21.5f, 7f, 7f);
                }
                _icon = Icon.FromHandle(bmp.GetHicon());
                return _icon;
            }
        }

        public static GraphicsPath RoundedRect(RectangleF rect, float radius)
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
    }
}
