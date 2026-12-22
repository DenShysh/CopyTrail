using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Pasteboard
{
    /// <summary>A global shortcut: modifier flags (as RegisterHotKey wants them) plus one ordinary key.
    /// Stored in settings.ini as Hotkey=&lt;mods&gt;,&lt;virtual key&gt;.</summary>
    struct Hotkey
    {
        public const int Alt = 1, Ctrl = 2, Shift = 4, Win = 8;
        public int Mods;
        public Keys Key;

        public static readonly Hotkey Default = new Hotkey { Mods = Ctrl | Shift, Key = Keys.Space };

        public bool IsValid => Key != Keys.None && (Mods & (Ctrl | Alt | Win)) != 0 && !IsModifierKey(Key);

        public static bool IsModifierKey(Keys k) =>
            k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey ||
            k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey ||
            k == Keys.Menu || k == Keys.LMenu || k == Keys.RMenu || k == Keys.LWin || k == Keys.RWin;

        public static Hotkey Parse(string s)
        {
            var parts = (s ?? "").Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out int m) && int.TryParse(parts[1], out int k))
            {
                var h = new Hotkey { Mods = m & 15, Key = (Keys)k };
                if (h.IsValid) return h;
            }
            return Default;
        }

        public string Serialize() => $"{Mods},{(int)Key}";

        public static string ModsText(int mods)
        {
            var p = new List<string>();
            if ((mods & Ctrl) != 0) p.Add("Ctrl");
            if ((mods & Alt) != 0) p.Add("Alt");
            if ((mods & Shift) != 0) p.Add("Shift");
            if ((mods & Win) != 0) p.Add("Win");
            return string.Join("+", p);
        }

        public static string KeyText(Keys k)
        {
            if (k >= Keys.D0 && k <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
            if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Num " + (k - Keys.NumPad0);
            switch (k)
            {
                case Keys.Space: return "Space";
                case Keys.Return: return "Enter";
                case Keys.Back: return "Backspace";
                case Keys.Escape: return "Esc";
                case Keys.Prior: return "PgUp";
                case Keys.Next: return "PgDn";
                case Keys.Oemtilde: return "`";
                case Keys.OemMinus: return "-";
                case Keys.Oemplus: return "=";
                case Keys.OemOpenBrackets: return "[";
                case Keys.Oem6: return "]";
                case Keys.Oem5: return "\\";
                case Keys.Oem1: return ";";
                case Keys.Oem7: return "'";
                case Keys.Oemcomma: return ",";
                case Keys.OemPeriod: return ".";
                case Keys.OemQuestion: return "/";
                default: return k.ToString();
            }
        }

        public override string ToString() => ModsText(Mods) + "+" + KeyText(Key);
    }

    /// <summary>"Hotkey" dialog: press a new combination, then Save. Cancel keeps the old one.</summary>
    class HotkeyForm : Form
    {
        readonly float s;
        readonly Font titleFont, textFont, comboFont, iconFont, btnFont;
        readonly Func<Hotkey, bool> tryApply;
        Hotkey current;
        int liveMods;          // modifiers held right now, while no ordinary key is pressed yet
        string error;
        readonly List<(Rectangle r, string text, bool primary, Action act)> buttons = new List<(Rectangle, string, bool, Action)>();
        int hoverBtn = -1;

        /// <param name="tryApply">Registers the new hotkey; false if Windows refused it (taken by another app).</param>
        public HotkeyForm(Hotkey initial, Func<Hotkey, bool> tryApply)
        {
            this.tryApply = tryApply;
            current = initial;
            Text = L.T("CopyTrail: гаряча клавіша", "CopyTrail: hotkey");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = true;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = Theme.Surface;
            try { Icon = Theme.AppIcon(32) ?? Icon; } catch { }
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            titleFont = Theme.Ui(12f, FontStyle.Bold);
            textFont = Theme.Ui(9.5f);
            comboFont = Theme.Ui(15f, FontStyle.Bold);
            iconFont = Theme.Icon(14f);
            btnFont = Theme.Ui(9.75f);
            // height follows the measured text, so wrapped lines (either language, any DPI) never overlap
            ClientSize = new Size((int)(460 * s), 100);
            ClientSize = new Size(ClientSize.Width, LayoutHeight());

            MouseMove += (o, e) =>
            {
                int h = buttons.FindIndex(b => b.r.Contains(e.Location));
                if (h != hoverBtn) { hoverBtn = h; Invalidate(); }
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            };
            MouseLeave += (o, e) => { if (hoverBtn >= 0) { hoverBtn = -1; Invalidate(); } };
            MouseClick += (o, e) =>
            {
                int h = buttons.FindIndex(b => b.r.Contains(e.Location));
                if (h >= 0 && e.Button == MouseButtons.Left) buttons[h].act();
            };
        }

        static string Hint => L.T("Натисніть нову комбінацію клавіш, наприклад Ctrl+Shift+Space.", "Press a new key combination, for example Ctrl+Shift+Space.");
        static string Rule => L.T("Потрібна клавіша Ctrl, Alt або Win разом зі звичайною клавішею.", "Needs Ctrl, Alt or Win together with an ordinary key.");
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
        int Pad => (int)(20 * s);
        int TextW => CardRect.Width - Pad * 2;
        int TextH(string t) => TextRenderer.MeasureText(t, textFont, new Size(TextW, 0), Wrap).Height;
        int NoteH => Math.Max(TextH(Rule), TextH(L.T("Ctrl+Shift+Space вже зайнята іншою програмою. Оберіть іншу комбінацію.", "Ctrl+Shift+Space is already used by another app. Choose another combination.")));

        int LayoutHeight()
        {
            int card = (int)(16 * s) + titleFont.Height + (int)(6 * s) + TextH(Hint) + (int)(14 * s) + (int)(48 * s)
                     + (int)(10 * s) + NoteH + (int)(18 * s) + (int)(34 * s) + Pad;
            return card + (int)(24 * s);
        }

        Rectangle CardRect => new Rectangle((int)(12 * s), (int)(12 * s), ClientSize.Width - (int)(24 * s), ClientSize.Height - (int)(24 * s));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var card = CardRect;
            Theme.GlassCard(g, card, 12 * s, Theme.Card, Theme.Rim, true);
            int pad = Pad;
            int x = card.X + pad, w = TextW, y = card.Y + (int)(16 * s);

            var ir = new Rectangle(x, y, (int)(24 * s), titleFont.Height);
            Theme.DrawGlyph(g, "\uE765", iconFont, ir, Theme.Accent); // keyboard
            TextRenderer.DrawText(g, L.T("Гаряча клавіша", "Hotkey"), titleFont, new Point(ir.Right + (int)(6 * s), y), Theme.Label);
            y += titleFont.Height + (int)(6 * s);
            int hh = TextH(Hint);
            TextRenderer.DrawText(g, Hint, textFont, new Rectangle(x, y, w, hh), Theme.Secondary, Wrap);
            y += hh + (int)(14 * s);

            var box = new Rectangle(x, y, w, (int)(48 * s));
            using (var p = Theme.Round(box, box.Height / 2f))
            {
                using (var b = new SolidBrush(Color.White)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Accent, 1.5f * s)) g.DrawPath(pen, p);
            }
            string combo = liveMods != 0 ? Hotkey.ModsText(liveMods) + "+…" : current.ToString();
            TextRenderer.DrawText(g, combo, comboFont, box, Theme.Label, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            y = box.Bottom + (int)(10 * s);

            string note = error ?? Rule;
            TextRenderer.DrawText(g, note, textFont, new Rectangle(x, y, w, NoteH), error != null ? Theme.Danger : Theme.Secondary, Wrap);

            // buttons: [Default] ........ [Cancel] [Save]
            buttons.Clear();
            int bh = (int)(34 * s), by = card.Bottom - pad - bh, gap = (int)(8 * s);
            int BW(string t) => TextRenderer.MeasureText(t, btnFont).Width + (int)(28 * s);
            string tDef = L.T("За замовчуванням", "Default"), tCancel = L.T("Скасувати", "Cancel"), tSave = L.T("Зберегти", "Save");
            var rSave = new Rectangle(card.Right - pad - BW(tSave), by, BW(tSave), bh);
            var rCancel = new Rectangle(rSave.Left - gap - BW(tCancel), by, BW(tCancel), bh);
            var rDef = new Rectangle(x, by, BW(tDef), bh);
            buttons.Add((rDef, tDef, false, () => { current = Hotkey.Default; liveMods = 0; error = null; Invalidate(); }));
            buttons.Add((rCancel, tCancel, false, () => { DialogResult = DialogResult.Cancel; Close(); }));
            buttons.Add((rSave, tSave, true, Save));
            for (int i = 0; i < buttons.Count; i++)
            {
                var b = buttons[i];
                bool hov = i == hoverBtn;
                using (var p = Theme.Round(b.r, b.r.Height / 2f))
                {
                    var fill = b.primary ? (hov ? Color.FromArgb(0, 112, 230) : Theme.Accent) : (hov ? Color.FromArgb(238, 242, 249) : Color.White);
                    using (var br = new SolidBrush(fill)) g.FillPath(br, p);
                    if (!b.primary) using (var pen = new Pen(Theme.Hairline)) g.DrawPath(pen, p);
                }
                TextRenderer.DrawText(g, b.text, btnFont, b.r, b.primary ? Color.White : Theme.Label,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }

        void Save()
        {
            if (!current.IsValid) { error = L.T("Потрібна клавіша Ctrl, Alt або Win разом зі звичайною клавішею.", "Needs Ctrl, Alt or Win together with an ordinary key."); Invalidate(); return; }
            if (!tryApply(current))
            {
                error = L.T($"{current} вже зайнята іншою програмою. Оберіть іншу комбінацію.", $"{current} is already used by another app. Choose another combination.");
                Invalidate();
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }

        static int HeldMods(Keys keyData)
        {
            int m = 0;
            if ((keyData & Keys.Control) != 0) m |= Hotkey.Ctrl;
            if ((keyData & Keys.Alt) != 0) m |= Hotkey.Alt;
            if ((keyData & Keys.Shift) != 0) m |= Hotkey.Shift;
            if (Native.GetKeyState(0x5B) < 0 || Native.GetKeyState(0x5C) < 0) m |= Hotkey.Win;
            return m;
        }

        // every key goes to the capture box, including Tab, Enter and Esc
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (msg.Msg != 0x0100 && msg.Msg != 0x0104) return base.ProcessCmdKey(ref msg, keyData); // WM_KEYDOWN / WM_SYSKEYDOWN
            Keys key = keyData & Keys.KeyCode;
            int mods = HeldMods(keyData);
            if (Hotkey.IsModifierKey(key)) { liveMods = mods; error = null; Invalidate(); return true; }
            if (mods == 0 || mods == Hotkey.Shift)
            {
                if (key == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
                if (key == Keys.Enter) { Save(); return true; }
            }
            liveMods = 0;
            var h = new Hotkey { Mods = mods, Key = key };
            if (h.IsValid) { current = h; error = null; }
            else error = L.T("Потрібна клавіша Ctrl, Alt або Win разом зі звичайною клавішею.", "Needs Ctrl, Alt or Win together with an ordinary key.");
            Invalidate();
            return true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (liveMods != 0) { liveMods = HeldMods(ModifierKeys); Invalidate(); }
        }

        public Hotkey Result => current;
    }
}
