#!/usr/bin/env python3
"""LiNEA40 keymap-definition generator.

Deterministic parser: ZMK config sources in -> definition JSON out for the
LiNEA40 keymap-display app. No interpretation beyond the fixed conversion
rules in this file: the same inputs always produce the same JSON (apart from
the generated_at timestamp).

Inputs (all from the same commit of gilldish/zmk-config-LiNEA40):
  --keymap         config/LiNEA40.keymap            (required)
  --dtsi           config/boards/shields/LiNEA40/LiNEA40.dtsi
                   (physical-layout key positions; falls back to a built-in
                   copy of the same grid when omitted)
  --layers-header  config/boards/shields/LiNEA40/20261027_layers.h
                   (layer index defines; cross-check + L_* name resolution)
  --right-overlay  config/boards/shields/LiNEA40/LiNEA40_right.overlay
                   (pmw3610 snipe-layers for trackball roles)

Usage:
  python3 generate_definition.py --keymap LiNEA40.keymap \
      --dtsi LiNEA40.dtsi --layers-header 20261027_layers.h \
      --right-overlay LiNEA40_right.overlay \
      --repo gilldish/zmk-config-LiNEA40 --commit 2e9e3cf \
      --out LiNEA40-keymap.json

Conversion rules / conventions (labels follow the user's keymap PDFs,
see make_v10.py in the parent project):
  * Position index = order of the key in the shield physical-layout `keys`
    list = order in the matrix-transform map = order of `bindings` in each
    layer. Verified: 41 positions, 23 layers.
  * Encoder (left) is drawn in the row-3 slot of position 33 (grid 3,3) and
    the trackball in the row-3 gap at grid (9,3), exactly as in the PDFs.
    Position 33 itself is &none on BASE and &trans on every other layer.
  * Sensor direction: in ZMK sensor-rotate(-var), param1 of a layer
    sensor-binding goes to the CW sub-binding, param2 to CCW
    (behavior_sensor_rotate_common.c: triggers>0 -> cw with param1).
  * Layers without their own sensor-bindings inherit the default layer's
    (ZMK resolves sensor events through active layers; layer 0 always
    applies). The JSON stores the *effective* encoder role per layer.
  * Trackball roles come from the keymap's &trackball_listener overrides
    (layer 12 = blocked, layer 14 = scroll, layers 11/15 = snipe via the
    snipe override; older bases used the right overlay's pmw3610
    snipe-layers); everything else is cursor.
"""

import argparse
import json
import re
import sys
from datetime import datetime, timezone

# ---------------------------------------------------------------------------
# Small DTS-ish parsing helpers (regex + balanced braces; input is trusted
# config source, not arbitrary DTS).
# ---------------------------------------------------------------------------

def strip_comments(text):
    """Remove // and /* */ comments, respecting string literals."""
    out = []
    i, n = 0, len(text)
    in_str = False
    while i < n:
        c = text[i]
        if in_str:
            out.append(c)
            if c == '"':
                in_str = False
            i += 1
        elif c == '"':
            in_str = True
            out.append(c)
            i += 1
        elif c == '/' and i + 1 < n and text[i + 1] == '/':
            while i < n and text[i] != '\n':
                i += 1
        elif c == '/' and i + 1 < n and text[i + 1] == '*':
            i += 2
            while i + 1 < n and not (text[i] == '*' and text[i + 1] == '/'):
                i += 1
            i += 2
        else:
            out.append(c)
            i += 1
    return ''.join(out)


def extract_block(text, start):
    """text[start] must be '{'; return (body, index just past matching '}')."""
    assert text[start] == '{'
    depth = 0
    i = start
    in_str = False
    while i < len(text):
        c = text[i]
        if in_str:
            if c == '"':
                in_str = False
        elif c == '"':
            in_str = True
        elif c == '{':
            depth += 1
        elif c == '}':
            depth -= 1
            if depth == 0:
                return text[start + 1:i], i + 1
        i += 1
    raise ValueError('unbalanced braces')


def find_child_block(text, name):
    """Find `name { ... }` at the top level of text; return body or None."""
    m = re.search(r'(?<![\w&/-])' + re.escape(name) + r'\s*\{', text)
    if not m:
        return None
    body, _ = extract_block(text, m.end() - 1)
    return body


def iter_children(block):
    """Yield (label_or_None, node_name, body) for each child node of a block.

    Properties (name = value;) are skipped. A child looks like
    `name { ... };` or `label: name { ... };`.
    """
    i, n = 0, len(block)
    while i < n:
        # skip whitespace and stray semicolons
        while i < n and block[i] in ' \t\r\n;':
            i += 1
        if i >= n:
            return
        m = re.match(r'([A-Za-z0-9_,.@/-]+)\s*', block[i:])
        if not m:
            i += 1
            continue
        first = m.group(1)
        j = i + m.end()
        label = None
        name = first
        if j < n and block[j] == ':':
            label = first
            m2 = re.match(r'\s*([A-Za-z0-9_,.@/-]+)\s*', block[j + 1:])
            name = m2.group(1)
            j = j + 1 + m2.end()
        if j < n and block[j] == '{':
            body, j2 = extract_block(block, j)
            yield label, name, body
            i = j2
        else:
            # property: skip to terminating ';' (values contain <>, (), ;)
            depth_a = depth_p = 0
            in_str = False
            while j < n:
                c = block[j]
                if in_str:
                    if c == '"':
                        in_str = False
                elif c == '"':
                    in_str = True
                elif c == '<':
                    depth_a += 1
                elif c == '>':
                    depth_a -= 1
                elif c == '(':
                    depth_p += 1
                elif c == ')':
                    depth_p -= 1
                elif c == ';' and depth_a == 0 and depth_p == 0:
                    j += 1
                    break
                j += 1
            i = j


def get_prop(body, prop):
    """Return the raw value text of `prop = ...;` in a node body, or None."""
    m = re.search(r'(?<![\w-])' + re.escape(prop) + r'\s*=\s*', body)
    if not m:
        return None
    i = m.end()
    depth_a = depth_p = 0
    in_str = False
    start = i
    while i < len(body):
        c = body[i]
        if in_str:
            if c == '"':
                in_str = False
        elif c == '"':
            in_str = True
        elif c == '<':
            depth_a += 1
        elif c == '>':
            depth_a -= 1
        elif c == '(':
            depth_p += 1
        elif c == ')':
            depth_p -= 1
        elif c == ';' and depth_a == 0 and depth_p == 0:
            return body[start:i].strip()
        i += 1
    return body[start:].strip()


def get_string_prop(body, prop):
    v = get_prop(body, prop)
    if v is None:
        return None
    m = re.search(r'"([^"]*)"', v)
    return m.group(1) if m else None


def angle_groups(value):
    """Split a property value into its <...> groups (list of inner texts)."""
    groups = []
    i = 0
    while i < len(value):
        if value[i] == '<':
            depth = 0
            j = i
            while j < len(value):
                if value[j] == '<':
                    depth += 1
                elif value[j] == '>':
                    depth -= 1
                    if depth == 0:
                        break
                j += 1
            groups.append(value[i + 1:j])
            i = j + 1
        else:
            i += 1
    return groups


def split_params(text):
    """Split a parameter string on whitespace, keeping (...) groups intact."""
    parts, cur, depth = [], [], 0
    for c in text.strip():
        if c == '(':
            depth += 1
        elif c == ')':
            depth -= 1
        if c in ' \t\r\n' and depth == 0:
            if cur:
                parts.append(''.join(cur))
                cur = []
        else:
            cur.append(c)
    if cur:
        parts.append(''.join(cur))
    return parts


def tokenize_bindings(text):
    """Split a bindings stream into tokens: [(name, [params])].

    A token starts at '&'; its params run until the next '&'. This mirrors
    ZMK's own tolerant parsing (missing params default to 0).
    """
    tokens = []
    for chunk in text.split('&'):
        chunk = chunk.strip().strip(',').strip()
        if not chunk:
            continue
        parts = split_params(chunk)
        tokens.append((parts[0], parts[1:]))
    return tokens


def parse_bindings_prop(body, prop='bindings'):
    """Return list of groups; each group is a list of (name, params) tokens."""
    v = get_prop(body, prop)
    if v is None:
        return []
    return [tokenize_bindings(g) for g in angle_groups(v)]


# ---------------------------------------------------------------------------
# Label formatting (ported from the user's make_v10.py, with additions).
# ---------------------------------------------------------------------------

APPLE_LAYER_NAMES = {"MAC", "IPAD", "IPAD_JP", "APPLE_FX", "APPLE_YOUTUBE",
                     "IPAD_SEOTO", "APPLE_BROWSER", "APPLE_FX_NUMBER",
                     "MAC_NUMBER"}

MODMAP = {"LC": "Ctrl", "LA": "Alt", "LS": "Shift",
          "LCTRL": "Ctrl", "LEFT_SHIFT": "Shift", "RIGHT_SHIFT": "Shift",
          "LEFT_ALT": "Alt", "RIGHT_ALT": "Alt"}

BASE_LABELS = {
    "LEFT_ARROW": "←", "RIGHT_ARROW": "→", "UP_ARROW": "↑", "DOWN_ARROW": "↓",
    "LEFT": "←", "RIGHT": "→", "UP": "↑", "DOWN": "↓",
    "PAGE_UP": "PgUp", "PAGE_DOWN": "PgDn", "PRINTSCREEN": "PrtSc",
    "SINGLE_QUOTE": "'", "DOUBLE_QUOTES": '"',
    "LEFT_BRACKET": "[", "RIGHT_BRACKET": "]",
    "LEFT_PARENTHESIS": "(", "RIGHT_PARENTHESIS": ")",
    "LEFT_BRACE": "{", "RIGHT_BRACE": "}", "BACKSLASH": "\\",
    "GRAVE": "`", "TILDE": "~", "MINUS": "-", "EQUAL": "=",
    "COMMA": ",", "DOT": ".", "SLASH": "/", "SEMICOLON": ";", "SEMI": ";",
    "ESC": "Esc",
    "COLON": ":", "UNDER": "_", "CARET": "^", "PERCENT": "%",
    "DOLLAR": "$", "EXCLAMATION": "!", "HASH": "#", "AT_SIGN": "@",
    "QMARK": "?", "PIPE": "|", "SPACE": "Space", "TAB": "Tab",
    "MULTIPLY": "×", "PLUS": "+", "ESCAPE": "Esc", "BACKSPACE": "Backspace",
    "ENTER": "Enter", "HOME": "Home", "END": "End", "DELETE": "Del",
    "PERIOD": ".", "INSERT": "Ins",
    "LANG1": "英数", "LANGUAGE_1": "英数", "LANGUAGE_2": "かな",
    "GLOBE": "Globe",
    "LCTRL": "Ctrl L", "LEFT_CTRL": "Ctrl L",
    "LEFT_ALT": "Alt L", "RIGHT_ALT": "Alt R",
    "LEFT_SHIFT": "Shift", "RIGHT_SHIFT": "Shift",
    "C_PLAY_PAUSE": "再生/停止", "C_NEXT": "次へ", "C_PREVIOUS": "前へ",
    "C_MUTE": "ミュート", "C_VOLUME_UP": "VOL+", "C_VOLUME_DOWN": "VOL-",
}

MOD_KEY_NAMES = {"MOD_LCTL": "Ctrl", "MOD_RCTL": "Ctrl", "MOD_LSFT": "Shift",
                 "MOD_RSFT": "Shift", "MOD_LALT": "Alt", "MOD_RALT": "Alt"}


def fmt_key(arg, apple=False):
    """Format a &kp parameter (possibly mod-wrapped) as a display label."""
    arg = arg.strip()
    modmap = dict(MODMAP)
    modmap["LG"] = "Cmd" if apple else "Win"
    modmap["LGUI"] = "Cmd" if apple else "Win"
    modmap["LEFT_WIN"] = "Cmd" if apple else "Win"
    mods = []
    while True:
        m = re.match(r"(L[CSGA]|LCTRL|LGUI|LEFT_\w+|RIGHT_\w+)\((.+)\)$", arg)
        if not m:
            break
        mods.append(modmap.get(m.group(1), m.group(1)))
        arg = m.group(2)
    base = arg.replace("NUMBER_", "").replace("KP_", "")
    base = re.sub(r"^N(\d)$", r"\1", base)
    if base in ("LGUI", "LEFT_WIN"):
        base = "Cmd L" if apple else "Win L"
    else:
        base = BASE_LABELS.get(base, base)
    return "+".join(mods + [base]) if mods else base


def is_consumer(keyname):
    return keyname.startswith("C_") or keyname.startswith("C(")


# Friendly labels for custom behaviors/macros, from the user's PDFs
# (make_v10.py CUSTOM) plus entries for names the PDFs render generically.
CUSTOM_LABELS = {
    "apple_close": ("Close", None), "apple_refresh": ("Refresh", None),
    "apple_new_tab": ("New Tab", None), "apple_all": ("All", None),
    "apple_save": ("Save", None), "apple_find": ("Find", None),
    "apple_undo": ("Undo", None), "apple_cut": ("Cut", None),
    "apple_paste": ("Paste", None),
    "ipad_dictation": ("音声入力", None),
    "ipad_kana_q": ("かなQ", None), "ipad_kana_x": ("かなX", None),
    "ipad_kana_c": ("かなC", None), "ipad_kana_j": ("かなJ", None),
    "ipad_nn": ("nn", "ん"), "nn": ("nn", "ん"),
    "small_tsu": ("っ", None),
    "click_and_exit": ("左クリック", "離すと L19"),
    "mouse_exit_mo9": ("スナイプ", "L8抜け+保持 L15"),
    "youtube_exit_escape": ("Esc+L0へ", "Escして L0復帰"),
    "scroll_snipe_dth": ("スクロール", "即時・2回でスナイプ"),
    "youtube_space": ("YT", "F19+Space"),
    "sleep": ("Sleep", None),
    "win_arrow_left": ("Win+←", None), "win_arrow_down": ("Win+↓", None),
    "win_arrow_up": ("Win+↑", None), "win_arrow_right": ("Win+→", None),
    "window_minimum": ("最小化", None),
    "IME_ON_mouseout": ("IME ON", None), "IME_OFF_mouseout": ("IME OFF", None),
}

MB_LABELS = {"MB1": "左クリック", "MB2": "右クリック", "MB3": "中クリック",
             "MB4": "戻る", "MB5": "進む"}

WARNINGS = []


def warn(msg):
    WARNINGS.append(msg)
    print("warning: " + msg, file=sys.stderr)


def key_entry(pos, kind, label, sub=None, tap=None, hold=None, layer=None):
    return {"pos": pos, "kind": kind, "label": label, "sub": sub,
            "tap": tap, "hold": hold, "layer": layer}


# ---------------------------------------------------------------------------
# Behavior definitions (from the keymap's behaviors {} and macros {} blocks)
# ---------------------------------------------------------------------------

# #binding-cells for behaviors that come from ZMK's behaviors.dtsi.
BUILTIN_CELLS = {"kp": 1, "mt": 2, "lt": 2, "mo": 1, "tog": 1, "to": 1,
                 "trans": 0, "none": 0, "mkp": 1, "bt": 2, "out": 1,
                 "bootloader": 0, "studio_unlock": 0, "reset": 0,
                 "inc_dec_kp": 2, "inc_dec_cp": 2, "msc": 1, "mmv": 1}


class Behavior:
    def __init__(self, name, compatible, cells, groups, props):
        self.name = name
        self.compatible = compatible
        self.cells = cells
        self.groups = groups          # bindings: list of token groups
        self.props = props            # raw property texts

    def flat_tokens(self):
        return [tok for g in self.groups for tok in g]


def parse_behavior_block(block_text, behaviors):
    if block_text is None:
        return
    for _label, name, body in iter_children(block_text):
        compat = get_string_prop(body, 'compatible') or ''
        cells_raw = get_prop(body, '#binding-cells')
        cells = None
        if cells_raw:
            m = re.search(r'-?\d+', cells_raw)
            if m:
                cells = int(m.group(0))
        props = {}
        for p in ('toggle-mode', 'label'):
            v = get_prop(body, p)
            if v is not None:
                props[p] = v.strip().strip('"')
        mods = get_prop(body, 'mods')
        if mods is not None:
            props['mods'] = mods
        behaviors[name] = Behavior(name, compat, cells,
                                   parse_bindings_prop(body), props)


def parse_keymap_behaviors(text):
    # The keymap file has several `/ { ... }` root blocks; the behaviors and
    # macros block names are unique in the file, so search the whole text.
    behaviors = {}
    parse_behavior_block(find_child_block(text, 'behaviors'), behaviors)
    parse_behavior_block(find_child_block(text, 'macros'), behaviors)
    return behaviors


def mods_from_mask(mods_text):
    """Ordered unique display names of the mods in a MOD_* mask expression."""
    names = []
    for tok in re.findall(r'MOD_[A-Z]+', mods_text or ''):
        disp = MOD_KEY_NAMES.get(tok)
        if disp is None and tok in ("MOD_LGUI", "MOD_RGUI"):
            disp = "GUI"
        if disp and disp not in names:
            names.append(disp)
    return names


# ---------------------------------------------------------------------------
# Binding interpretation
# ---------------------------------------------------------------------------

class Interpreter:
    def __init__(self, behaviors, layer_names):
        self.behaviors = behaviors
        self.layer_names = layer_names  # index -> display-name

    # -- helpers ------------------------------------------------------------
    def resolve_kp_label(self, token, apple, depth=0):
        """Display label for a token used as a (sub-)binding of a morph/macro.

        Follows behavior references until a &kp (or other labelled token)
        is found. Returns (label, tap_keycode_name_or_None).
        """
        name, params = token
        if name == 'kp':
            return fmt_key(params[0], apple), params[0]
        beh = self.behaviors.get(name)
        if beh is not None and depth < 6:
            if beh.compatible == 'zmk,behavior-mod-morph':
                return self.resolve_kp_label(beh.groups[0][0], apple, depth + 1)
            if 'macro' in beh.compatible:
                kp_toks = [t for t in beh.flat_tokens() if t[0] == 'kp']
                if kp_toks:
                    labels = [fmt_key(t[1][0], apple) for t in kp_toks]
                    return '+'.join(labels), kp_toks[0][1][0]
        return name.replace('_', ' '), None

    def morph_mods(self, beh, depth=0):
        """All mod display-names that trigger a mod-morph, following the
        no-mod binding chain (e.g. D_alt_p_tab -> win_p_tab adds GUI)."""
        names = mods_from_mask(beh.props.get('mods', ''))
        if depth < 6 and beh.groups:
            first = beh.groups[0][0]
            inner = self.behaviors.get(first[0])
            if inner is not None and inner.compatible == 'zmk,behavior-mod-morph':
                for n in self.morph_mods(inner, depth + 1):
                    if n not in names:
                        names.append(n)
        return names

    # -- main entry -----------------------------------------------------------
    def interpret(self, pos, token, layer_index, apple):
        name, params = token
        disp_layer = self.layer_names[layer_index]

        if name == 'trans':
            return key_entry(pos, 'trans', '▽')
        if name == 'none':
            return key_entry(pos, 'none', '—')
        if name == 'kp':
            p = params[0] if params else ''
            kind = 'media' if is_consumer(p) else 'key'
            return key_entry(pos, kind, fmt_key(p, apple), tap=p)
        if name == 'mt':
            mod, key = params[0], params[1]
            side = 'L' if 'LEFT' in mod else ('R' if 'RIGHT' in mod else '')
            mod_disp = fmt_key(mod, apple)
            sub = f"長押し {mod_disp}" + (f" {side}" if side and mod_disp == 'Shift' else '')
            return key_entry(pos, 'holdtap', fmt_key(key, apple), sub,
                             tap=key, hold=mod)
        if name == 'lt':
            lay, key = int(params[0]), params[1]
            kind = 'media' if is_consumer(key) else 'layertap'
            return key_entry(pos, kind, fmt_key(key, apple), f"長押し L{lay}",
                             tap=key, hold=f"Layer {lay}", layer=lay)
        if name == 'mo':
            lay = int(params[0])
            if lay == 14:
                return key_entry(pos, 'momentary', 'スクロール',
                                 '押下中のみ L14', layer=lay)
            return key_entry(pos, 'momentary', f"L{lay}", '押下中のみ',
                             layer=lay)
        if name == 'tog':
            lay = int(params[0])
            return key_entry(pos, 'toggle', f"L{lay}", 'ON / OFF', layer=lay)
        if name == 'to':
            lay = int(params[0])
            return key_entry(pos, 'toggle', f"L{lay}", '切替', layer=lay)
        if name == 'mkp':
            btn = params[0] if params else ''
            return key_entry(pos, 'mouse', MB_LABELS.get(btn, btn), tap=btn)
        if name == 'bt':
            cmd = params[0] if params else ''
            arg = params[1] if len(params) > 1 else None
            if cmd == 'BT_CLR_ALL':
                label = 'BT全消去'
            elif cmd == 'BT_CLR':
                label = 'BT消去'
            elif cmd == 'BT_DISC' and arg is not None:
                label = f"BT{arg}切断"
            elif cmd == 'BT_SEL' and arg is not None:
                label = f"BT{arg}"
            else:
                label = 'BT ' + cmd.replace('BT_', '')
            return key_entry(pos, 'system', label)
        if name == 'out':
            p = params[0] if params else ''
            return key_entry(pos, 'system', p.replace('OUT_', ''))
        if name == 'bootloader':
            return key_entry(pos, 'system', 'Boot')
        if name == 'studio_unlock':
            return key_entry(pos, 'system', 'Studio')
        if name == 'reset':
            return key_entry(pos, 'system', 'Reset')

        beh = self.behaviors.get(name)
        if beh is None:
            warn(f"layer {layer_index} ({disp_layer}) pos {pos}: "
                 f"unknown behavior &{name} {params}")
            return key_entry(pos, 'other', name.replace('_', ' ')[:16])

        compat = beh.compatible
        if compat == 'zmk,behavior-hold-tap':
            return self.interpret_holdtap(pos, beh, params, apple)
        if compat == 'zmk,behavior-mod-morph':
            return self.interpret_morph(pos, beh, name, apple)
        if 'macro' in compat:
            return self.interpret_macro(pos, beh, name, params, apple)
        if compat in ('zmk,behavior-tap-dance', 'zmk,behavior-double-tap-hold'):
            label, sub = CUSTOM_LABELS.get(
                name, (name.replace('_', ' ')[:16], None))
            return key_entry(pos, 'macro', label, sub)
        if compat == 'zmk,behavior-toggle-layer':
            lay = int(params[0])
            mode = beh.props.get('toggle-mode', 'toggle')
            if mode == 'off':
                return key_entry(pos, 'toggle', f"L{lay}を抜ける", None,
                                 layer=lay)
            sub = {'on': 'ON'}.get(mode, 'ON / OFF')
            return key_entry(pos, 'toggle', f"L{lay}", sub, layer=lay)
        if compat == 'zmk,behavior-sticky-key':
            lay = int(params[0]) if params else None
            return key_entry(pos, 'momentary', f"L{lay}", 'スティッキー',
                             layer=lay)
        warn(f"layer {layer_index} ({disp_layer}) pos {pos}: "
             f"unhandled behavior &{name} compatible={compat}")
        label = CUSTOM_LABELS.get(name, (name.replace('_', ' ')[:16], None))[0]
        return key_entry(pos, 'other', label)

    # -- custom behaviors -----------------------------------------------------
    def interpret_holdtap(self, pos, beh, params, apple):
        hold_param = params[0] if len(params) > 0 else None
        tap_param = params[1] if len(params) > 1 else None
        hold_tok = beh.groups[0][0] if beh.groups and beh.groups[0] else (None, [])
        tap = tap_param
        label = fmt_key(tap_param, apple) if tap_param else beh.name
        if hold_tok[0] == 'mo':
            lay = int(hold_param)
            return key_entry(pos, 'layertap', label, f"長押し L{lay}",
                             tap=tap, hold=f"Layer {lay}", layer=lay)
        if beh.name == 'rshift_mt':
            # Hold side is right Shift plus guard layer 22; the user-facing
            # function is Shift (layer 22 only suppresses mouse-layer entry).
            return key_entry(pos, 'holdtap', label, '長押し Shift R',
                             tap=tap, hold='RIGHT_SHIFT')
        # Hold side is a macro (e.g. number12_lt -> number12_hold):
        # find the momentary layer it activates.
        hold_beh = self.behaviors.get(hold_tok[0])
        lay = None
        if hold_beh is not None:
            for tname, tparams in hold_beh.flat_tokens():
                if tname == 'mo' and tparams:
                    lay = int(tparams[0])
                    break
        if lay is not None:
            sub = f"長押し L{lay}"
            if beh.name == 'number12_lt':
                sub += " 数字"  # the user's PDF label for this key
            return key_entry(pos, 'layertap', label, sub,
                             tap=tap, hold=f"Layer {lay}", layer=lay)
        warn(f"pos {pos}: hold-tap &{beh.name} hold side not a layer: {hold_tok}")
        return key_entry(pos, 'holdtap', label, '長押し', tap=tap,
                         hold=hold_tok[0])

    def interpret_morph(self, pos, beh, name, apple):
        if name in CUSTOM_LABELS:
            label, sub = CUSTOM_LABELS[name]
            tap = None
            if beh.groups:
                _lbl, tap = self.resolve_kp_label(beh.groups[0][0], apple)
            return key_entry(pos, 'key', label, sub, tap=tap)
        label, tap = self.resolve_kp_label(beh.groups[0][0], apple)
        mod_names = self.morph_mods(beh)
        sub = None
        if len(beh.groups) > 1 and beh.groups[1]:
            alt_label, _ = self.resolve_kp_label(beh.groups[1][0], apple)
            prefix = ' / '.join(mod_names) if mod_names else '修飾'
            # Apple layers call GUI "Cmd", Windows layers "Win".
            prefix = prefix.replace('GUI', 'Cmd' if apple else 'Win')
            sub = f"{prefix}: {alt_label}"
        return key_entry(pos, 'key', label, sub, tap=tap)

    def interpret_macro(self, pos, beh, name, params, apple):
        if name.startswith('select_profile_'):
            # select_profile_N macros (2026-12-22): profile N, base layer fixed
            # per profile (BT0/2/3 -> Win base 0, BT1 -> Mac 1, BT4 -> iPad 2).
            prof = int(name.rsplit('_', 1)[1])
            dest_layer = {0: 0, 1: 1, 2: 0, 3: 0, 4: 2}[prof]
            dest = {0: 'Win', 1: 'Mac', 2: 'iPad'}.get(dest_layer, f"L{dest_layer}")
            return key_entry(pos, 'macro', f"Prof{prof}", f"BT{prof} → {dest}",
                             layer=dest_layer)
        if name == 'go_action_layer':
            lay = int(params[0])
            return key_entry(pos, 'macro', f"L{lay}へ", None, layer=lay)
        if name in CUSTOM_LABELS:
            label, sub = CUSTOM_LABELS[name]
            return key_entry(pos, 'macro', label, sub)
        # Simple key-sequence macros: join the key labels.
        toks = beh.flat_tokens()
        if toks and all(t[0] == 'kp' for t in toks):
            label = ' '.join(fmt_key(t[1][0], apple) for t in toks)
            return key_entry(pos, 'macro', label)
        warn(f"pos {pos}: macro &{name} has no label rule; using node name")
        return key_entry(pos, 'macro', name.replace('_', ' ')[:16])


# ---------------------------------------------------------------------------
# Sensor (encoder) interpretation
# ---------------------------------------------------------------------------

SCRL_LABELS = {"SCRL_DOWN": "スクロール↓", "SCRL_UP": "スクロール↑",
               "SCRL_LEFT": "スクロール←", "SCRL_RIGHT": "スクロール→"}


def interpret_sensor(token, behaviors, apple):
    """Return {cw, ccw, role} for one sensor-binding token.

    param1 -> CW sub-binding, param2 -> CCW sub-binding (ZMK rotate common).
    """
    name, params = token
    beh = behaviors.get(name)
    sub_names = []
    if beh is not None and beh.groups:
        sub_names = [g[0][0] for g in beh.groups[:2] if g]
    elif name in ('inc_dec_kp', 'inc_dec_cp'):
        sub_names = ['kp', 'kp']
    p1 = params[0] if len(params) > 0 else ''
    p2 = params[1] if len(params) > 1 else ''
    cw_sub = sub_names[0] if len(sub_names) > 0 else None
    if cw_sub == 'msc' or p1.startswith('SCRL'):
        return {"cw": SCRL_LABELS.get(p1, p1), "ccw": SCRL_LABELS.get(p2, p2),
                "role": "scroll"}
    if is_consumer(p1) or is_consumer(p2):
        return {"cw": fmt_key(p1, apple), "ccw": fmt_key(p2, apple),
                "role": "volume" if 'VOLUME' in (p1 + p2) else "media"}
    return {"cw": fmt_key(p1, apple), "ccw": fmt_key(p2, apple),
            "role": "other"}


# ---------------------------------------------------------------------------
# Layout (shield physical layout) and trackball-role sources
# ---------------------------------------------------------------------------

# Fallback copy of the shield grid (identical to LiNEA40.dtsi), used only
# when --dtsi is not given. (x, y) in 1u units, position order.
FALLBACK_GRID = ([(x, 0) for x in (0, 1, 2, 3, 4, 8, 9, 10, 11, 12)] +
                 [(x, 1) for x in (0, 1, 2, 3, 4, 8, 9, 10, 11, 12)] +
                 [(x, 2) for x in (0, 1, 2, 3, 4, 8, 9, 10, 11, 12)] +
                 [(x, 3) for x in (0, 1, 2, 3, 4, 5, 7, 8, 10, 11, 12)])

ENCODER_GRID = (3, 3)    # PDF convention: drawn over position 33's slot
TRACKBALL_GRID = (9, 3)  # PDF convention: row-3 gap on the right half


def parse_layout(dtsi_text):
    """Return list of {pos, half, x, y, w, h} from the physical layout."""
    if dtsi_text is None:
        grid = FALLBACK_GRID
        return [{"pos": i, "half": "L" if x <= 5 else "R",
                 "x": float(x), "y": float(y), "w": 1.0, "h": 1.0}
                for i, (x, y) in enumerate(grid)]
    m = re.search(r'keys\s*=\s*(.*?);', dtsi_text, re.S)
    if not m:
        raise ValueError('physical layout keys not found in dtsi')
    keys = []
    for i, g in enumerate(re.findall(r'&key_physical_attrs\s+([\d\s]+)', m.group(1))):
        nums = [int(v) for v in g.split()]
        w, h, x, y = nums[0] / 100.0, nums[1] / 100.0, nums[2] / 100.0, nums[3] / 100.0
        keys.append({"pos": i, "half": "L" if x <= 5 else "R",
                     "x": x, "y": y, "w": w, "h": h})
    return keys


def parse_layer_defines(header_text):
    """20261027_layers.h -> {define_name: index} and count."""
    defines = {}
    if header_text:
        for name, val in re.findall(r'#define\s+(L_[A-Z0-9_]+)\s+(\d+)', header_text):
            defines[name] = int(val)
    return defines


def parse_snipe_layers(overlay_text, defines):
    """pmw3610 snipe-layers from the right overlay -> set of layer indices."""
    snipe = set()
    if not overlay_text:
        return snipe
    m = re.search(r'snipe-layers\s*=\s*<([^>]*)>', overlay_text)
    if m:
        for tok in m.group(1).split():
            if tok in defines:
                snipe.add(defines[tok])
            elif tok.isdigit():
                snipe.add(int(tok))
            else:
                warn(f"snipe-layers: cannot resolve {tok}")
    return snipe


def parse_listener_overrides(keymap_text, node_ref):
    """Parse &<node_ref> { child { layers = <...>; input-processors = ...; } }
    in the keymap file. Returns list of {layers:set, processors:[names]}."""
    out = []
    for m in re.finditer(re.escape('&' + node_ref) + r'\s*\{', keymap_text):
        body, _ = extract_block(keymap_text, m.end() - 1)
        for _label, _name, child in iter_children(body):
            layers_v = get_prop(child, 'layers')
            procs_v = get_prop(child, 'input-processors')
            if layers_v is None:
                continue
            layers = set()
            for g in angle_groups(layers_v):
                layers.update(int(v) for v in g.split() if v.lstrip('-').isdigit())
            procs = re.findall(r'&([A-Za-z0-9_]+)', procs_v or '')
            out.append({"layers": layers, "processors": procs})
    return out


def parse_speedup_layers(keymap_text):
    """Layers listed in &msc_input_listener overrides (encoder scroll x3)."""
    layers = set()
    for ov in parse_listener_overrides(keymap_text, 'msc_input_listener'):
        layers.update(ov["layers"])
    return layers


def trackball_roles(keymap_text, snipe_layers):
    """layer index -> (role, label) for the trackball."""
    scroll_layers, blocked_layers = set(), set()
    for ov in parse_listener_overrides(keymap_text, 'trackball_listener'):
        if 'zip_xy_to_scroll_mapper' in ov["processors"]:
            scroll_layers.update(ov["layers"])
        if 'zip_trackball_block' in ov["processors"]:
            blocked_layers.update(ov["layers"])
        # Zephyr 4.1 base: snipe moved from the PMW3610 driver's
        # snipe-layers into a listener override (scaler + snipe rotation).
        if 'zip_trackball_rotate_snipe' in ov["processors"]:
            snipe_layers.update(ov["layers"])
    roles = {}
    for lay in blocked_layers:
        roles[lay] = ("blocked", "無効")
    for lay in scroll_layers:
        roles[lay] = ("scroll", "スクロール")
    for lay in snipe_layers:
        roles.setdefault(lay, ("snipe", "スナイプ"))
    return roles


# ---------------------------------------------------------------------------
# Keymap layers
# ---------------------------------------------------------------------------

def parse_layers(keymap_text):
    keymap_block = find_child_block(keymap_text, 'keymap')
    if keymap_block is None:
        raise ValueError('keymap node not found')
    layers = []
    for _label, node_name, body in iter_children(keymap_block):
        disp = get_string_prop(body, 'display-name') or node_name
        groups = parse_bindings_prop(body, 'bindings')
        tokens = [t for g in groups for t in g]
        sensor_groups = parse_bindings_prop(body, 'sensor-bindings')
        sensors = [t for g in sensor_groups for t in g]
        layers.append({"node": node_name, "name": disp, "tokens": tokens,
                       "sensors": sensors})
    return layers


# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------

def build_definition(keymap_text, dtsi_text, header_text, overlay_text,
                     repo, commit):
    keymap_text_nc = strip_comments(keymap_text)
    behaviors = parse_keymap_behaviors(keymap_text_nc)
    layers_raw = parse_layers(keymap_text_nc)
    layer_names = [l["name"] for l in layers_raw]
    interp = Interpreter(behaviors, layer_names)

    defines = parse_layer_defines(header_text)
    if defines and len(defines) != len(layers_raw):
        warn(f"layers header defines {len(defines)} layers, "
             f"keymap has {len(layers_raw)}")

    layout_keys = parse_layout(strip_comments(dtsi_text) if dtsi_text else None)
    npos = len(layout_keys)

    snipe = parse_snipe_layers(strip_comments(overlay_text) if overlay_text else None,
                               defines)
    tb_roles = trackball_roles(keymap_text_nc, snipe)
    speedup = parse_speedup_layers(keymap_text_nc)

    # Effective sensor bindings: own, else inherited from layer 0.
    base_sensors = layers_raw[0]["sensors"] if layers_raw else []

    layers_out = []
    for idx, lay in enumerate(layers_raw):
        apple = lay["name"] in APPLE_LAYER_NAMES
        tokens = lay["tokens"]
        if len(tokens) != npos:
            warn(f"layer {idx} ({lay['name']}): {len(tokens)} bindings, "
                 f"expected {npos}")
        keys = [interp.interpret(pos, tok, idx, apple)
                for pos, tok in enumerate(tokens)]

        sensors = lay["sensors"] if lay["sensors"] else base_sensors
        if sensors:
            enc = interpret_sensor(sensors[0], behaviors, apple)
            if len(sensors) > 1:
                warn(f"layer {idx} ({lay['name']}): {len(sensors)} sensor "
                     f"bindings; only the first (left encoder) is emitted")
        else:
            enc = {"cw": None, "ccw": None, "role": "other"}
        if idx in speedup and enc["role"] == "scroll":
            enc = dict(enc, note="スクロール3倍速")

        role, tb_label = tb_roles.get(idx, ("cursor", "カーソル"))
        layers_out.append({
            "index": idx,
            "name": lay["name"],
            "keys": keys,
            "encoder_left": enc,
            "trackball": {"role": role, "label": tb_label},
        })

    return {
        "generated_at": datetime.now(timezone.utc).astimezone().isoformat(timespec="seconds"),
        "source": {"repo": repo, "file": "config/LiNEA40.keymap",
                   "commit": commit},
        "layout": {
            "keys": layout_keys,
            "encoders": [{"id": "left", "x": float(ENCODER_GRID[0]),
                          "y": float(ENCODER_GRID[1])}],
            "trackball": {"x": float(TRACKBALL_GRID[0]),
                          "y": float(TRACKBALL_GRID[1])},
        },
        "layers": layers_out,
    }


def render_layer(defn, layer_index):
    """Plain-text grid of one layer's labels, in grid order."""
    layer = defn["layers"][layer_index]
    cells = {}
    for k in defn["layout"]["keys"]:
        cells[(k["x"], k["y"])] = k["pos"]
    by_pos = {k["pos"]: k for k in layer["keys"]}
    enc = defn["layout"]["encoders"][0]
    tb = defn["layout"]["trackball"]
    lines = [f"--- L{layer_index} {layer['name']} ---"]
    rows = sorted(set(y for _x, y in cells))
    for y in rows:
        xs = sorted(x for x, yy in cells if yy == y)
        parts = []
        for x in xs:
            pos = cells[(x, y)]
            if (x, y) == (enc["x"], enc["y"]):
                parts.append(f"[{pos:>2} ENC]")
                continue
            k = by_pos[pos]
            lab = k["label"]
            if k["sub"]:
                lab += f"({k['sub']})"
            parts.append(f"{pos:>2}:{lab}")
        if y == tb["y"]:
            parts.append(f"[TB:{layer['trackball']['label']}]")
        lines.append(" | ".join(parts))
    e = layer["encoder_left"]
    lines.append(f"encoder_left: cw={e['cw']} ccw={e['ccw']} role={e['role']}"
                 + (f" note={e['note']}" if e.get("note") else ""))
    lines.append(f"trackball: role={layer['trackball']['role']} "
                 f"label={layer['trackball']['label']}")
    return "\n".join(lines)


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('--keymap', required=True)
    ap.add_argument('--dtsi')
    ap.add_argument('--layers-header')
    ap.add_argument('--right-overlay')
    ap.add_argument('--repo', default='gilldish/zmk-config-LiNEA40')
    ap.add_argument('--commit', default='')
    ap.add_argument('--out', default='LiNEA40-keymap.json')
    ap.add_argument('--render', type=int, action='append', default=[],
                    help='also print a text grid for this layer index')
    args = ap.parse_args(argv)

    def read(path):
        if not path:
            return None
        with open(path, encoding='utf-8') as fh:
            return fh.read()

    defn = build_definition(read(args.keymap), read(args.dtsi),
                            read(args.layers_header), read(args.right_overlay),
                            args.repo, args.commit)
    with open(args.out, 'w', encoding='utf-8') as fh:
        json.dump(defn, fh, ensure_ascii=False, indent=1)
    print(f"wrote {args.out}: {len(defn['layers'])} layers, "
          f"{len(defn['layout']['keys'])} positions")
    for idx in args.render:
        print(render_layer(defn, idx))
    return 0


if __name__ == '__main__':
    sys.exit(main())
