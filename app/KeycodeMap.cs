using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace LiNEA40KeymapDisplay
{
    /// <summary>
    /// Maps between Windows raw-input key events and the ZMK keycode names used
    /// in the definition file, and resolves a received keycode to physical
    /// positions on a given layer.
    ///
    /// Canonical modifier tokens: LCTRL/RCTRL/LALT/RALT/LGUI/RGUI/LSHIFT/RSHIFT.
    /// A tap requirement may also contain the generic token "SHIFT", which is
    /// satisfied by either physical shift (used for shifted-symbol keycodes
    /// such as EXCLAMATION, which ZMK sends as Shift+NUMBER_1).
    /// </summary>
    public static class KeycodeMap
    {
        private static readonly Dictionary<string, string> ChordMods = new Dictionary<string, string>
        {
            ["LC"] = "LCTRL", ["RC"] = "RCTRL",
            ["LA"] = "LALT", ["RA"] = "RALT",
            ["LG"] = "LGUI", ["RG"] = "RGUI",
            ["LS"] = "LSHIFT", ["RS"] = "RSHIFT",
        };

        private static readonly Dictionary<string, string> NameAliases = new Dictionary<string, string>
        {
            ["LEFT"] = "LEFT_ARROW", ["RIGHT"] = "RIGHT_ARROW",
            ["UP"] = "UP_ARROW", ["DOWN"] = "DOWN_ARROW",
            ["ESCAPE"] = "ESC",
            ["LEFT_CTRL"] = "LCTRL", ["RIGHT_CTRL"] = "RCTRL",
            ["LEFT_ALT"] = "LALT", ["RIGHT_ALT"] = "RALT",
            ["LEFT_GUI"] = "LGUI", ["RIGHT_GUI"] = "RGUI",
            ["LEFT_WIN"] = "LGUI", ["RIGHT_WIN"] = "RGUI", ["LWIN"] = "LGUI", ["RWIN"] = "RGUI",
            ["LEFT_SHIFT"] = "LSHIFT", ["RIGHT_SHIFT"] = "RSHIFT",
            ["DEL"] = "DELETE", ["BKSP"] = "BACKSPACE",
            ["PRINT_SCREEN"] = "PRINTSCREEN", ["PSCRN"] = "PRINTSCREEN",
        };

        private static readonly Dictionary<string, string> ShiftedSymbols = new Dictionary<string, string>
        {
            ["EXCLAMATION"] = "NUMBER_1", ["AT_SIGN"] = "NUMBER_2", ["HASH"] = "NUMBER_3",
            ["DOLLAR"] = "NUMBER_4", ["PERCENT"] = "NUMBER_5", ["CARET"] = "NUMBER_6",
            ["AMPERSAND"] = "NUMBER_7", ["ASTERISK"] = "NUMBER_8",
            ["LEFT_PARENTHESIS"] = "NUMBER_9", ["RIGHT_PARENTHESIS"] = "NUMBER_0",
            ["UNDER"] = "MINUS", ["PLUS"] = "EQUAL",
            ["LEFT_BRACE"] = "LEFT_BRACKET", ["RIGHT_BRACE"] = "RIGHT_BRACKET",
            ["PIPE"] = "BACKSLASH", ["COLON"] = "SEMI", ["DOUBLE_QUOTES"] = "SINGLE_QUOTE",
            ["TILDE"] = "GRAVE", ["QMARK"] = "SLASH",
            ["LESS_THAN"] = "COMMA", ["GREATER_THAN"] = "DOT",
        };

        public static bool IsModifierToken(string token) =>
            token == "LCTRL" || token == "RCTRL" || token == "LALT" || token == "RALT" ||
            token == "LGUI" || token == "RGUI" || token == "LSHIFT" || token == "RSHIFT";

        /// <summary>Normalize a plain (non-chord) definition keycode name.</summary>
        public static string NormalizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            var n = name.Trim().ToUpperInvariant();
            return NameAliases.TryGetValue(n, out var alias) ? alias : n;
        }

        private static readonly Regex ChordRegex =
            new Regex(@"^(LC|RC|LA|RA|LG|RG|LS|RS)\((.*)\)$", RegexOptions.Compiled);

        /// <summary>
        /// Parse a definition "tap" string such as "LC(LA(LG(UP)))", "EXCLAMATION"
        /// or "LCTRL" into (baseToken, requiredMods). baseToken is null when the
        /// tap is itself a modifier.
        /// </summary>
        public static (string Base, HashSet<string> Mods) ParseTap(string tap)
        {
            var mods = new HashSet<string>();
            if (string.IsNullOrWhiteSpace(tap))
            {
                return (null, mods);
            }
            var s = tap.Trim();
            while (true)
            {
                var m = ChordRegex.Match(s);
                if (!m.Success)
                {
                    break;
                }
                mods.Add(ChordMods[m.Groups[1].Value]);
                s = m.Groups[2].Value.Trim();
            }
            var norm = NormalizeName(s);
            if (norm == null)
            {
                return (null, mods);
            }
            if (IsModifierToken(norm) && mods.Count == 0)
            {
                return (null, new HashSet<string> { norm });
            }
            if (ShiftedSymbols.TryGetValue(norm, out var baseName))
            {
                mods.Add("SHIFT");
                return (baseName, mods);
            }
            return (norm, mods);
        }

        // ---------- Raw input -> canonical token ----------

        // Set-1 scan codes (position based, keyboard-layout independent).
        private static readonly Dictionary<int, string> ScanMain = new Dictionary<int, string>
        {
            [0x01] = "ESC", [0x02] = "NUMBER_1", [0x03] = "NUMBER_2", [0x04] = "NUMBER_3",
            [0x05] = "NUMBER_4", [0x06] = "NUMBER_5", [0x07] = "NUMBER_6", [0x08] = "NUMBER_7",
            [0x09] = "NUMBER_8", [0x0A] = "NUMBER_9", [0x0B] = "NUMBER_0",
            [0x0C] = "MINUS", [0x0D] = "EQUAL", [0x0E] = "BACKSPACE", [0x0F] = "TAB",
            [0x10] = "Q", [0x11] = "W", [0x12] = "E", [0x13] = "R", [0x14] = "T",
            [0x15] = "Y", [0x16] = "U", [0x17] = "I", [0x18] = "O", [0x19] = "P",
            [0x1A] = "LEFT_BRACKET", [0x1B] = "RIGHT_BRACKET", [0x1C] = "ENTER",
            [0x1E] = "A", [0x1F] = "S", [0x20] = "D", [0x21] = "F", [0x22] = "G",
            [0x23] = "H", [0x24] = "J", [0x25] = "K", [0x26] = "L",
            [0x27] = "SEMI", [0x28] = "SINGLE_QUOTE", [0x29] = "GRAVE", [0x2B] = "BACKSLASH",
            [0x2C] = "Z", [0x2D] = "X", [0x2E] = "C", [0x2F] = "V", [0x30] = "B",
            [0x31] = "N", [0x32] = "M", [0x33] = "COMMA", [0x34] = "DOT", [0x35] = "SLASH",
            [0x39] = "SPACE",
            [0x3B] = "F1", [0x3C] = "F2", [0x3D] = "F3", [0x3E] = "F4", [0x3F] = "F5",
            [0x40] = "F6", [0x41] = "F7", [0x42] = "F8", [0x43] = "F9", [0x44] = "F10",
            [0x57] = "F11", [0x58] = "F12",
            [0x37] = "KP_MULTIPLY", [0x4A] = "KP_MINUS", [0x4E] = "KP_PLUS", [0x53] = "KP_DOT",
        };

        private static readonly Dictionary<int, string> ScanE0 = new Dictionary<int, string>
        {
            [0x1C] = "ENTER", [0x35] = "KP_SLASH",
            [0x47] = "HOME", [0x48] = "UP_ARROW", [0x49] = "PAGE_UP",
            [0x4B] = "LEFT_ARROW", [0x4D] = "RIGHT_ARROW",
            [0x4F] = "END", [0x50] = "DOWN_ARROW", [0x51] = "PAGE_DOWN",
            [0x52] = "INSERT", [0x53] = "DELETE",
        };

        /// <summary>Modifier token for a raw keyboard event, or null.</summary>
        public static string ModifierFromRaw(int vkey, int makeCode, bool e0)
        {
            switch (vkey)
            {
                case 0xA0: return "LSHIFT";
                case 0xA1: return "RSHIFT";
                case 0xA2: return "LCTRL";
                case 0xA3: return "RCTRL";
                case 0xA4: return "LALT";
                case 0xA5: return "RALT";
                case 0x5B: return "LGUI";
                case 0x5C: return "RGUI";
                case 0x10: return makeCode == 0x36 ? "RSHIFT" : "LSHIFT"; // VK_SHIFT
                case 0x11: return e0 ? "RCTRL" : "LCTRL";                  // VK_CONTROL
                case 0x12: return e0 ? "RALT" : "LALT";                    // VK_MENU
                default: return null;
            }
        }

        /// <summary>Canonical base token for a non-modifier raw keyboard event, or null.</summary>
        public static string BaseFromRaw(int vkey, int makeCode, bool e0)
        {
            if (makeCode != 0)
            {
                var table = e0 ? ScanE0 : ScanMain;
                if (table.TryGetValue(makeCode, out var token))
                {
                    return token;
                }
            }
            // VK fallback (also covers media keys and F13+).
            if (vkey >= 0x41 && vkey <= 0x5A)
            {
                return ((char)vkey).ToString();
            }
            if (vkey >= 0x30 && vkey <= 0x39)
            {
                return "NUMBER_" + (vkey - 0x30);
            }
            if (vkey >= 0x7C && vkey <= 0x87)
            {
                return "F" + (vkey - 0x7C + 13);
            }
            switch (vkey)
            {
                case 0x20: return "SPACE";
                case 0x09: return "TAB";
                case 0x0D: return "ENTER";
                case 0x1B: return "ESC";
                case 0x08: return "BACKSPACE";
                case 0x2E: return "DELETE";
                case 0x25: return "LEFT_ARROW";
                case 0x27: return "RIGHT_ARROW";
                case 0x26: return "UP_ARROW";
                case 0x28: return "DOWN_ARROW";
                case 0x21: return "PAGE_UP";
                case 0x22: return "PAGE_DOWN";
                case 0x24: return "HOME";
                case 0x23: return "END";
                case 0x2D: return "INSERT";
                case 0x2C: return "PRINTSCREEN";
                case 0xBA: return "SEMI";
                case 0xBB: return "EQUAL";
                case 0xBC: return "COMMA";
                case 0xBD: return "MINUS";
                case 0xBE: return "DOT";
                case 0xBF: return "SLASH";
                case 0xC0: return "GRAVE";
                case 0xDB: return "LEFT_BRACKET";
                case 0xDC: return "BACKSLASH";
                case 0xDD: return "RIGHT_BRACKET";
                case 0xDE: return "SINGLE_QUOTE";
                case 0x6A: return "KP_MULTIPLY";
                case 0x6B: return "KP_PLUS";
                case 0x6D: return "KP_MINUS";
                case 0x6F: return "KP_SLASH";
                case 0xB3: return "C_PLAY_PAUSE";
                case 0xAF: return "C_VOLUME_UP";
                case 0xAE: return "C_VOLUME_DOWN";
                case 0xAD: return "C_VOLUME_MUTE";
                case 0xB0: return "C_NEXT";
                case 0xB1: return "C_PREVIOUS";
                case 0xB2: return "C_STOP";
                default: return null;
            }
        }

        // ---------- Shifted label display ----------

        private static readonly Dictionary<char, char> ShiftedGlyphs = new Dictionary<char, char>
        {
            ['1'] = '!', ['2'] = '@', ['3'] = '#', ['4'] = '$', ['5'] = '%',
            ['6'] = '^', ['7'] = '&', ['8'] = '*', ['9'] = '(', ['0'] = ')',
            ['-'] = '_', ['='] = '+', ['['] = '{', [']'] = '}', ['\\'] = '|',
            [';'] = ':', ['\''] = '"', [','] = '<', ['.'] = '>', ['/'] = '?', ['`'] = '~',
        };

        /// <summary>The label to show while Shift is held (US pair table).</summary>
        public static string ShiftedLabel(string label)
        {
            if (string.IsNullOrEmpty(label) || label.Length != 1)
            {
                return label;
            }
            char c = label[0];
            if (c >= 'a' && c <= 'z')
            {
                return char.ToUpperInvariant(c).ToString();
            }
            if (ShiftedGlyphs.TryGetValue(c, out var shifted))
            {
                return shifted.ToString();
            }
            return label;
        }

        /// <summary>
        /// The label to show normally (no Shift): a single letter is rendered
        /// lowercase; it becomes uppercase only via <see cref="ShiftedLabel"/>
        /// while Shift is active. Multi-character labels are untouched.
        /// </summary>
        public static string UnshiftedLabel(string label)
        {
            if (string.IsNullOrEmpty(label) || label.Length != 1)
            {
                return label;
            }
            char c = label[0];
            if (c >= 'A' && c <= 'Z')
            {
                return char.ToLowerInvariant(c).ToString();
            }
            return label;
        }

        // ---------- Compact display transforms (label fitting) ----------

        /// <summary>
        /// Strip a redundant modifier prefix from a sub label:
        /// "Ctrl: Ctrl+V" -&gt; "Ctrl+V". Patterns where the text after ": "
        /// does not repeat the prefix (e.g. "Alt / Win: Tab") are untouched.
        /// </summary>
        public static string CompactSub(string sub)
        {
            if (string.IsNullOrEmpty(sub))
            {
                return sub;
            }
            int colon = sub.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0)
            {
                string prefix = sub.Substring(0, colon);
                string rest = sub.Substring(colon + 2);
                if (rest.StartsWith(prefix + "+", StringComparison.Ordinal))
                {
                    return rest;
                }
            }
            return sub;
        }

        /// <summary>
        /// Stronger sub-label compaction, applied only when the plain sub
        /// still does not fit at the minimum font size. Tiers are cumulative:
        /// Tier 2: "Shift" -&gt; "⇧", " / " -&gt; "/", ": " -&gt; ":".
        /// Tier 3: "長押し" -&gt; "長", "数字" -&gt; "数".
        /// Tier 4: spaces around "+" are dropped ("Shift + Win" -&gt; "Shift+Win").
        /// Tier 5: "Win" -&gt; "⊞".
        /// Tier 6 (last resort): "Ctrl" -&gt; "Ct".
        /// </summary>
        public static string CompactSubMore(string sub, int tier)
        {
            if (string.IsNullOrEmpty(sub))
            {
                return sub;
            }
            var s = sub;
            if (tier >= 2)
            {
                s = s.Replace("Shift", "⇧").Replace(" / ", "/").Replace(": ", ":");
            }
            if (tier >= 3)
            {
                s = s.Replace("長押し", "長").Replace("数字", "数");
            }
            if (tier >= 4)
            {
                s = s.Replace(" + ", "+").Replace(" +", "+").Replace("+ ", "+");
            }
            if (tier >= 5)
            {
                s = s.Replace("Win", "⊞");
            }
            if (tier >= 6)
            {
                s = s.Replace("Ctrl", "Ct");
            }
            return s;
        }

        private static readonly Dictionary<string, string> ShortLabels =
            new Dictionary<string, string>
            {
                ["Backspace"] = "Bs",
                ["Delete"] = "Del",
                ["Insert"] = "Ins",
                ["PageUp"] = "PgUp",
                ["PageDown"] = "PgDn",
                ["PrintScreen"] = "PrtSc",
                ["CapsLock"] = "Caps",
            };

        /// <summary>
        /// Last-resort shortened form of a long label, used only when the full
        /// label does not fit even at the minimum font size. Returns the input
        /// unchanged when no shortening is known.
        /// </summary>
        public static string ShortenLabel(string label)
        {
            if (label != null && ShortLabels.TryGetValue(label, out var shortLabel))
            {
                return shortLabel;
            }
            return label;
        }
    }

    /// <summary>Per-layer lookup tables for resolving received keycodes.</summary>
    public sealed class LayerResolver
    {
        private readonly Dictionary<string, List<(int Pos, HashSet<string> Mods)>> _byBase =
            new Dictionary<string, List<(int, HashSet<string>)>>();
        private readonly Dictionary<string, List<int>> _byMod = new Dictionary<string, List<int>>();

        public LayerResolver(DefinitionLayer layer)
        {
            if (layer?.Keys == null)
            {
                return;
            }
            foreach (var key in layer.Keys)
            {
                if (!string.IsNullOrEmpty(key.Tap))
                {
                    var (baseToken, mods) = KeycodeMap.ParseTap(key.Tap);
                    if (baseToken == null)
                    {
                        // The tap itself is a modifier.
                        foreach (var mod in mods)
                        {
                            AddMod(mod, key.Pos);
                        }
                    }
                    else
                    {
                        if (!_byBase.TryGetValue(baseToken, out var list))
                        {
                            list = new List<(int, HashSet<string>)>();
                            _byBase[baseToken] = list;
                        }
                        list.Add((key.Pos, mods));
                    }
                }
                // Hold side of hold-taps: a held modifier (e.g. LEFT_SHIFT) also
                // lights the physical key when that modifier goes down.
                if (!string.IsNullOrEmpty(key.Hold))
                {
                    var holdNorm = KeycodeMap.NormalizeName(key.Hold);
                    if (holdNorm != null && KeycodeMap.IsModifierToken(holdNorm))
                    {
                        AddMod(holdNorm, key.Pos);
                    }
                }
            }
        }

        private void AddMod(string mod, int pos)
        {
            if (!_byMod.TryGetValue(mod, out var list))
            {
                list = new List<int>();
                _byMod[mod] = list;
            }
            if (!list.Contains(pos))
            {
                list.Add(pos);
            }
        }

        private static bool ModSatisfied(string required, HashSet<string> down)
        {
            if (required == "SHIFT")
            {
                return down.Contains("LSHIFT") || down.Contains("RSHIFT");
            }
            return down.Contains(required);
        }

        /// <summary>
        /// Resolve a received base keycode against the modifiers currently down.
        /// Prefers the candidate whose required-modifier set is satisfied and
        /// largest (so LC(TAB) beats plain TAB while Ctrl is held); falls back
        /// to no-modifier candidates, then to all candidates.
        /// </summary>
        public List<int> ResolveKey(string baseToken, HashSet<string> modsDown)
        {
            var result = new List<int>();
            if (baseToken == null || !_byBase.TryGetValue(baseToken, out var entries))
            {
                return result;
            }
            int best = -1;
            foreach (var (pos, mods) in entries)
            {
                bool ok = true;
                foreach (var req in mods)
                {
                    if (!ModSatisfied(req, modsDown))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok)
                {
                    best = Math.Max(best, mods.Count);
                }
            }
            if (best >= 0)
            {
                foreach (var (pos, mods) in entries)
                {
                    bool ok = true;
                    foreach (var req in mods)
                    {
                        if (!ModSatisfied(req, modsDown))
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok && mods.Count == best)
                    {
                        result.Add(pos);
                    }
                }
                return result;
            }
            foreach (var (pos, mods) in entries)
            {
                if (mods.Count == 0)
                {
                    result.Add(pos);
                }
            }
            if (result.Count == 0)
            {
                foreach (var (pos, _) in entries)
                {
                    result.Add(pos);
                }
            }
            return result;
        }

        /// <summary>Positions that produce the given modifier on this layer.</summary>
        public List<int> ResolveModifier(string modToken)
        {
            if (modToken != null && _byMod.TryGetValue(modToken, out var list))
            {
                return new List<int>(list);
            }
            return new List<int>();
        }
    }
}
