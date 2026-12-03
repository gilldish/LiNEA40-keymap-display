using System;
using System.Drawing;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// Color set for one UI theme, based on design-spec-v04.md.
    /// The spec's structure (measured from the real conductor Studio UI) is
    /// "dark header band + contrasting case + caps with high-contrast
    /// legends"; every text/background pair is WCAG AA ≥ 4.5:1. Accent blue
    /// is Fluent #0F6CBD (conductor's orange is not used, per the user's
    /// instruction).
    ///
    /// v0.5 deviations (user-directed, from the v0.4 real-hardware test):
    ///  - LIGHT theme header band: the spec's dark slate band read as "not
    ///    cool" against the light case, so the band is now light (#EEF1F4)
    ///    with dark text (HeaderText 13.9:1, HeaderDim 8.5:1, BattLow
    ///    5.8:1 against the band; the dots are ≥ 3.2:1). The DARK theme
    ///    band is unchanged.
    ///  - DARK theme: the cap face is lightened one step (#30353D ->
    ///    #343B44) and the sub-label colour brightened (#B7C0CA ->
    ///    #C6D0DB, 7.3:1 against the new face; main label stays 10.6:1).
    ///
    /// <see cref="Get"/> returns a copy whose foreground colors have their
    /// alpha scaled by the foreground-transparency factor. Two colors are
    /// NOT scaled here: <see cref="Bg"/> (its alpha is governed by the
    /// background-transparency setting at draw time) and
    /// <see cref="HeaderBand"/> (returned raw; since v0.5.2 MainForm draws
    /// it with the FOREGROUND alpha, so the band fades together with the
    /// header text — it additionally keeps a minimum alpha floor so the
    /// strip stays hit-testable).
    /// </summary>
    public sealed class Palette
    {
        public Color Bg;           // window background (case)
        public Color HeaderBand;   // header strip (dark slate in the dark theme, light in the light theme)
        public Color Border;       // window frame
        public Color KeyFace;
        public Color KeyBorder;
        public Color KeyText;
        public Color KeySubText;
        public Color TransFace;
        public Color TransBorder;
        public Color TransText;
        public Color NoneFace;
        public Color NoneBorder;
        public Color NoneText;
        public Color Accent;       // lit key face
        public Color AccentBorder; // lit key border
        public Color AccentSub;    // sub label on a lit key
        public Color LitText;      // main label on a lit key
        public Color HeaderText;   // layer name in the header
        public Color HeaderDim;    // connection + battery in the header
        public Color BattLow;      // battery value below 20%
        public Color BallFace;
        public Color BallBorder;
        public Color BallLabel;
        public Color BallLabelDim;
        public Color EncFace;
        public Color EncBorder;
        public Color EncInner;
        public Color EncText;
        public Color DotOn;
        public Color DotOff;
        public Color TentDot;      // tentative-layer dot in the header band
        public Color TentBorder;   // frame of the key causing the tentative layer

        private Palette Clone() => (Palette)MemberwiseClone();

        private static Color Scale(Color c, int fgAlpha)
        {
            if (fgAlpha >= 255)
            {
                return c;
            }
            int a = (int)Math.Round(c.A * fgAlpha / 255.0);
            return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c);
        }

        private static Color Hex(int r, int g, int b) => Color.FromArgb(r, g, b);

        /// <summary>
        /// The palette for a theme with the foreground alpha applied.
        /// fgAlpha is 0–255 (255 = foreground fully opaque). Bg and
        /// HeaderBand are returned unscaled: Bg's alpha comes from the
        /// background setting at draw time, HeaderBand's from the
        /// foreground alpha at draw time (v0.5.2).
        /// </summary>
        public static Palette Get(bool light, int fgAlpha)
        {
            var p = (light ? LightRaw : DarkRaw).Clone();
            if (fgAlpha >= 255)
            {
                return p;
            }
            p.Border = Scale(p.Border, fgAlpha);
            p.KeyFace = Scale(p.KeyFace, fgAlpha);
            p.KeyBorder = Scale(p.KeyBorder, fgAlpha);
            p.KeyText = Scale(p.KeyText, fgAlpha);
            p.KeySubText = Scale(p.KeySubText, fgAlpha);
            p.TransFace = Scale(p.TransFace, fgAlpha);
            p.TransBorder = Scale(p.TransBorder, fgAlpha);
            p.TransText = Scale(p.TransText, fgAlpha);
            p.NoneFace = Scale(p.NoneFace, fgAlpha);
            p.NoneBorder = Scale(p.NoneBorder, fgAlpha);
            p.NoneText = Scale(p.NoneText, fgAlpha);
            p.Accent = Scale(p.Accent, fgAlpha);
            p.AccentBorder = Scale(p.AccentBorder, fgAlpha);
            p.AccentSub = Scale(p.AccentSub, fgAlpha);
            p.LitText = Scale(p.LitText, fgAlpha);
            p.HeaderText = Scale(p.HeaderText, fgAlpha);
            p.HeaderDim = Scale(p.HeaderDim, fgAlpha);
            p.BattLow = Scale(p.BattLow, fgAlpha);
            p.BallFace = Scale(p.BallFace, fgAlpha);
            p.BallBorder = Scale(p.BallBorder, fgAlpha);
            p.BallLabel = Scale(p.BallLabel, fgAlpha);
            p.BallLabelDim = Scale(p.BallLabelDim, fgAlpha);
            p.EncFace = Scale(p.EncFace, fgAlpha);
            p.EncBorder = Scale(p.EncBorder, fgAlpha);
            p.EncInner = Scale(p.EncInner, fgAlpha);
            p.EncText = Scale(p.EncText, fgAlpha);
            p.DotOn = Scale(p.DotOn, fgAlpha);
            p.DotOff = Scale(p.DotOff, fgAlpha);
            p.TentDot = Scale(p.TentDot, fgAlpha);
            p.TentBorder = Scale(p.TentBorder, fgAlpha);
            return p;
        }

        // ----- dark theme (design-spec-v04 §3; face/sub adjusted in v0.5) -----
        // Slots the spec does not enumerate are filled with the spec's own
        // cap-border value (#59626D) for borders / inner ring, and white for
        // the sub label on a lit key (the spec fixes the lit face and main
        // label; white keeps the sub legible on #0F6CBD).
        private static readonly Palette DarkRaw = new Palette
        {
            Bg = Hex(0x23, 0x26, 0x2C),
            HeaderBand = Hex(0x17, 0x19, 0x1D),
            Border = Hex(0x59, 0x62, 0x6D),
            KeyFace = Hex(0x34, 0x3B, 0x44),
            KeyBorder = Hex(0x59, 0x62, 0x6D),
            KeyText = Hex(0xF5, 0xF7, 0xFA),
            KeySubText = Hex(0xC6, 0xD0, 0xDB),
            TransFace = Hex(0x27, 0x2B, 0x31),
            TransBorder = Hex(0x59, 0x62, 0x6D),
            TransText = Hex(0x9B, 0xA6, 0xB2),
            NoneFace = Hex(0x23, 0x26, 0x2B),
            NoneBorder = Hex(0x59, 0x62, 0x6D),
            NoneText = Hex(0x8E, 0x99, 0xA5),
            Accent = Hex(0x0F, 0x6C, 0xBD),
            AccentBorder = Hex(0x6C, 0xB2, 0xEC),
            AccentSub = Hex(0xFF, 0xFF, 0xFF),
            LitText = Hex(0xFF, 0xFF, 0xFF),
            HeaderText = Hex(0xFF, 0xFF, 0xFF),
            HeaderDim = Hex(0xC9, 0xD2, 0xDC),
            BattLow = Hex(0xFF, 0xA1, 0x98),
            BallFace = Hex(0x30, 0x35, 0x3D),
            BallBorder = Hex(0x59, 0x62, 0x6D),
            BallLabel = Hex(0xF5, 0xF7, 0xFA),
            BallLabelDim = Hex(0xC6, 0xD0, 0xDB),
            EncFace = Hex(0x30, 0x35, 0x3D),
            EncBorder = Hex(0x59, 0x62, 0x6D),
            EncInner = Hex(0x59, 0x62, 0x6D),
            EncText = Hex(0xF5, 0xF7, 0xFA),
            DotOn = Hex(0x3F, 0xB9, 0x6B),
            DotOff = Hex(0x8A, 0x93, 0x9D),
            TentDot = Hex(0xF2, 0xB5, 0x44),
            TentBorder = Hex(0xF2, 0xB5, 0x44),
        };

        // ----- light theme (design-spec-v04 §4: conductor structure) -----
        // Light-gray case + near-white caps with dark legends. Same
        // border-fill rule as the dark theme.
        // v0.5: the header band is LIGHT (#EEF1F4, visibly lighter than the
        // #C6CAD0 case) with dark text — a user-directed deviation from the
        // spec's dark slate band. Ratios against the band: HeaderText
        // #1F2328 = 13.9:1, HeaderDim #3F454E = 8.5:1, BattLow #B3261E =
        // 5.8:1 (all ≥ 4.5:1); DotOn #2E8B57 = 3.7:1, DotOff #7A828C =
        // 3.4:1, TentDot #B97A0C = 3.2:1 (graphical dots, ≥ 3:1).
        private static readonly Palette LightRaw = new Palette
        {
            Bg = Hex(0xC6, 0xCA, 0xD0),
            HeaderBand = Hex(0xEE, 0xF1, 0xF4),
            Border = Hex(0x76, 0x7E, 0x88),
            KeyFace = Hex(0xF7, 0xF8, 0xFA),
            KeyBorder = Hex(0x84, 0x8C, 0x95),
            KeyText = Hex(0x22, 0x25, 0x2A),
            KeySubText = Hex(0x45, 0x4B, 0x53),
            TransFace = Hex(0xD9, 0xDC, 0xE0),
            TransBorder = Hex(0x84, 0x8C, 0x95),
            TransText = Hex(0x45, 0x4B, 0x53),
            NoneFace = Hex(0xD2, 0xD5, 0xDA),
            NoneBorder = Hex(0x84, 0x8C, 0x95),
            NoneText = Hex(0x4C, 0x54, 0x5D),
            Accent = Hex(0x0F, 0x6C, 0xBD),
            AccentBorder = Hex(0x0A, 0x4E, 0x8A),
            AccentSub = Hex(0xFF, 0xFF, 0xFF),
            LitText = Hex(0xFF, 0xFF, 0xFF),
            HeaderText = Hex(0x1F, 0x23, 0x28),
            HeaderDim = Hex(0x3F, 0x45, 0x4E),
            BattLow = Hex(0xB3, 0x26, 0x1E),
            BallFace = Hex(0xFF, 0xFF, 0xFF),
            BallBorder = Hex(0x84, 0x8C, 0x95),
            BallLabel = Hex(0x22, 0x25, 0x2A),
            BallLabelDim = Hex(0x45, 0x4B, 0x53),
            EncFace = Hex(0xF7, 0xF8, 0xFA),
            EncBorder = Hex(0x84, 0x8C, 0x95),
            EncInner = Hex(0x84, 0x8C, 0x95),
            EncText = Hex(0x22, 0x25, 0x2A),
            DotOn = Hex(0x2E, 0x8B, 0x57),
            DotOff = Hex(0x7A, 0x82, 0x8C),
            TentDot = Hex(0xB9, 0x7A, 0x0C),
            TentBorder = Hex(0xB9, 0x7A, 0x0C),
        };
    }
}
