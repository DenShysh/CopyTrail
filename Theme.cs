using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace Pasteboard
{
    /// <summary>Light "frosted glass" palette, Apple-like colors, and Windows' built-in line icon font.</summary>
    static class Theme
    {
        // surfaces
        public static readonly Color GlassTop = Color.FromArgb(244, 247, 252);
        public static readonly Color GlassBottom = Color.FromArgb(232, 238, 247);
        public static readonly Color Surface = Color.FromArgb(238, 242, 249);
        public static readonly Color Card = Color.FromArgb(255, 255, 255);
        public static readonly Color CardHover = Color.FromArgb(248, 250, 254);
        public static readonly Color Hairline = Color.FromArgb(214, 222, 234);
        public static readonly Color Rim = Color.FromArgb(200, 212, 230);
        // text
        public static readonly Color Label = Color.FromArgb(28, 28, 30);
        public static readonly Color Secondary = Color.FromArgb(128, 131, 140);
        public static readonly Color Accent = Color.FromArgb(10, 132, 255);
        public static readonly Color AccentSoft = Color.FromArgb(222, 236, 255);
        public static readonly Color Danger = Color.FromArgb(255, 69, 58);

        public static readonly string UiFamily = Pick("Segoe UI Variable Text", "Segoe UI");
        public static readonly string HandFamily = Pick("Segoe Script", "Segoe Print", "Segoe UI");
        public static readonly string IconFamily = Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

        // glyphs (same code points in Segoe Fluent Icons and Segoe MDL2 Assets)
        public const string GSearch = "";
        public const string GCopy = "";
        public const string GDelete = "";
        public const string GFolder = "";
        public const string GLink = "";
        public const string GPhoto = "";
        public const string GText = "";
        public const string GClose = "";
        public const string GPause = "";
        public const string GPower = "";
        public const string GOpen = "";
        public const string GClear = "";
        public const string GClipboard = "";
        public const string GGlobe = "";
        public const string GEdit = "\uE70F";
        public const string GSettings = "\uE713";
        public const string GKeyboard = "\uE765";
        public const string GInfo = "\uE946";
        public const string GPin = "\uE718";
        public const string GPinned = "\uE840";
        public const string GUnpin = "\uE77A";

        static string Pick(params string[] names)
        {
            using (var fonts = new InstalledFontCollection())
            {
                var have = new HashSet<string>(fonts.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                return names.FirstOrDefault(have.Contains) ?? names.Last();
            }
        }

        public static Font Ui(float size, FontStyle style = FontStyle.Regular) => new Font(UiFamily, size, style);
        public static Font Icon(float size) => new Font(IconFamily, size);

        public static void DrawGlyph(Graphics g, string glyph, Font f, Rectangle r, Color c)
        {
            TextRenderer.DrawText(g, glyph, f, r, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
        }

        /// <summary>Small bitmap of a glyph for menus.</summary>
        public static Bitmap GlyphBitmap(string glyph, Color c, int px = 16)
        {
            var bmp = new Bitmap(px, px);
            using (var g = Graphics.FromImage(bmp))
            using (var f = new Font(IconFamily, px * 0.62f, GraphicsUnit.Pixel))
            using (var b = new SolidBrush(c))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(glyph, f, b, new RectangleF(0, 0, px, px), sf);
            }
            return bmp;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Glass card: white fill with a soft top highlight, hairline rim and faint shadow.</summary>
        public static void GlassCard(Graphics g, RectangleF r, float radius, Color fill, Color rim, bool shadow)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (shadow)
            {
                var sr = r; sr.Offset(0, 1.5f);
                using (var sp = Round(sr, radius))
                using (var sb = new SolidBrush(Color.FromArgb(22, 30, 60, 120))) g.FillPath(sb, sp);
            }
            using (var path = Round(r, radius))
            {
                using (var fb = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2),
                           Color.FromArgb(fill.A, Math.Min(255, fill.R + 4), Math.Min(255, fill.G + 4), Math.Min(255, fill.B + 4)),
                           Color.FromArgb(fill.A, Math.Max(0, fill.R - 6), Math.Max(0, fill.G - 4), Math.Max(0, fill.B - 2)), 90f))
                    g.FillPath(fb, path);
                using (var pen = new Pen(rim, 1f)) g.DrawPath(pen, path);
            }
            // inner top highlight
            var hl = RectangleF.Inflate(r, -1.5f, -1.5f);
            using (var hp = Round(hl, Math.Max(0, radius - 1.5f)))
            using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1f))
            {
                var clip = g.Clip;
                g.SetClip(new RectangleF(hl.X, hl.Y, hl.Width, hl.Height / 2));
                g.DrawPath(pen, hp);
                g.Clip = clip;
            }
        }

        /// <summary>Menu renderer: rounded highlight, soft colors, no gradients from 2003.</summary>
        public class MenuRenderer : ToolStripProfessionalRenderer
        {
            public MenuRenderer() : base(new MenuColors()) { RoundedEdges = true; }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                var r = new RectangleF(3, 1, e.Item.Width - 6, e.Item.Height - 2);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = Round(r, 6))
                using (var b = new SolidBrush(AccentSoft)) e.Graphics.FillPath(b, p);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Label : Secondary;
                base.OnRenderItemText(e);
                // the language switch is drawn here: the renderer is what paints our menu items for sure
                if (e.Item is LanguageMenuItem li && e.Text == li.Text) li.PaintSwitch(e.Graphics);
            }
        }

        class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Color.FromArgb(250, 251, 254);
            public override Color ImageMarginGradientBegin => Color.FromArgb(250, 251, 254);
            public override Color ImageMarginGradientMiddle => Color.FromArgb(250, 251, 254);
            public override Color ImageMarginGradientEnd => Color.FromArgb(250, 251, 254);
            public override Color MenuBorder => Rim;
            public override Color SeparatorDark => Hairline;
            public override Color SeparatorLight => Color.White;
            public override Color MenuItemSelected => AccentSoft;
            public override Color MenuItemBorder => AccentSoft;
            public override Color CheckBackground => AccentSoft;
            public override Color CheckSelectedBackground => AccentSoft;
            public override Color CheckPressedBackground => AccentSoft;
            public override Color ButtonSelectedBorder => AccentSoft;
        }

        public static ContextMenuStrip NewMenu()
        {
            return new ContextMenuStrip
            {
                Renderer = new MenuRenderer(),
                Font = Ui(9.5f),
                ShowImageMargin = true,
                Padding = new Padding(2, 4, 2, 4),
            };
        }

        /// <summary>The app icon at a given pixel size (picks the matching frame from app.ico).</summary>
        public static Icon AppIcon(int px)
        {
            try
            {
                using (var st = typeof(Theme).Assembly.GetManifestResourceStream("Pasteboard.app.ico"))
                    return new Icon(st, px, px);
            }
            catch { return null; }
        }

        static Bitmap appIconBmp; static int appIconPx;
        public static Bitmap AppIconBitmap(int px)
        {
            if (appIconBmp == null || appIconPx != px)
            {
                var ic = AppIcon(px >= 40 ? 48 : px >= 28 ? 32 : 24);
                if (ic == null) return null;
                using (ic) using (var b = ic.ToBitmap()) appIconBmp = new Bitmap(b, px, px);
                appIconPx = px;
            }
            return appIconBmp;
        }

        /// <summary>Small flag for the language menu: uk = Ukraine, en = United Kingdom (simplified).</summary>
        public static Bitmap FlagBitmap(string code, int px = 16)
        {
            var bmp = new Bitmap(px, px);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int h = (int)Math.Round(px * 0.7);
                var r = new Rectangle(0, (px - h) / 2, px, h);
                using (var clip = Round(new RectangleF(r.X, r.Y, r.Width - 0.5f, r.Height - 0.5f), 2f))
                {
                    g.SetClip(clip);
                    if (code == "uk")
                    {
                        using (var b = new SolidBrush(Color.FromArgb(0, 87, 183))) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height / 2f);
                        using (var b = new SolidBrush(Color.FromArgb(255, 215, 0))) g.FillRectangle(b, r.X, r.Y + r.Height / 2f, r.Width, r.Height / 2f);
                    }
                    else
                    {
                        using (var b = new SolidBrush(Color.FromArgb(1, 33, 105))) g.FillRectangle(b, r);
                        using (var w = new Pen(Color.White, px / 5f)) { g.DrawLine(w, r.Left, r.Top, r.Right, r.Bottom); g.DrawLine(w, r.Left, r.Bottom, r.Right, r.Top); }
                        using (var red = new Pen(Color.FromArgb(200, 16, 46), px / 12f)) { g.DrawLine(red, r.Left, r.Top, r.Right, r.Bottom); g.DrawLine(red, r.Left, r.Bottom, r.Right, r.Top); }
                        float cx = r.Left + r.Width / 2f, cy = r.Top + r.Height / 2f;
                        using (var w = new SolidBrush(Color.White)) { g.FillRectangle(w, cx - px / 6f, r.Top, px / 3f, r.Height); g.FillRectangle(w, r.Left, cy - px / 6f, r.Width, px / 3f); }
                        using (var red = new SolidBrush(Color.FromArgb(200, 16, 46))) { g.FillRectangle(red, cx - px / 10f, r.Top, px / 5f, r.Height); g.FillRectangle(red, r.Left, cy - px / 10f, r.Width, px / 5f); }
                    }
                    g.ResetClip();
                    using (var pen = new Pen(Color.FromArgb(60, 0, 0, 0))) g.DrawPath(pen, clip);
                }
            }
            return bmp;
        }

        public static ToolStripMenuItem Item(string text, string glyph, EventHandler onClick, Color? color = null)
        {
            var it = new ToolStripMenuItem(text, glyph == null ? null : GlyphBitmap(glyph, color ?? Label), onClick)
            {
                Padding = new Padding(0, 3, 0, 3),
            };
            return it;
        }
    }
}

namespace Pasteboard
{
    /// <summary>Menu row "Мова / Language" with the UA and GB flags on its right; the active one is framed.
    /// Clicking a flag picks that language, clicking the rest of the row picks the other one.</summary>
    class LanguageMenuItem : ToolStripMenuItem
    {
        static readonly string[] Codes = { "uk", "en" };
        readonly string active;
        readonly Action<string> pick;
        readonly System.Drawing.Bitmap[] flags;
        int hover = -1;

        public LanguageMenuItem(string text, System.Drawing.Image image, string active, Action<string> pick) : base(text, image)
        {
            this.active = active;
            this.pick = pick;
            flags = new[] { Theme.FlagBitmap("uk", 16), Theme.FlagBitmap("en", 16) };
            // reserve room on the right of the row: the menu sizes its shortcut column from this text
            ShortcutKeyDisplayString = new string('\u00A0', 16);
            ShowShortcutKeys = true;
        }

        int FlagW => flags[0].Width;
        int SegW => FlagW + 6;
        int Gap => 0;
        int RightPad => 14;

        // the pill-shaped switch on the right of the row
        System.Drawing.Rectangle TrackRect()
        {
            int h = (int)(FlagW * 0.7) + 7;
            return new System.Drawing.Rectangle(Width - RightPad - SegW * Codes.Length - 2, (Height - h) / 2, SegW * Codes.Length + 4, h);
        }

        System.Drawing.Rectangle SegRect(int i)
        {
            var t = TrackRect();
            return new System.Drawing.Rectangle(t.X + 2 + SegW * i, t.Y + 2, SegW, t.Height - 4);
        }

        System.Drawing.Rectangle FlagRect(int i)
        {
            var sr = SegRect(i);
            return new System.Drawing.Rectangle(sr.X + (sr.Width - FlagW) / 2, sr.Y + (sr.Height - FlagW) / 2, FlagW, FlagW);
        }

        int FlagAt(System.Drawing.Point p)
        {
            for (int i = 0; i < Codes.Length; i++) if (System.Drawing.Rectangle.Inflate(SegRect(i), 1, 3).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = FlagAt(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover >= 0) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int i = FlagAt(e.Location);
            string code = i >= 0 ? Codes[i] : (active == "uk" ? "en" : "uk");
            base.OnMouseUp(e);
            pick(code);
        }

        public void PaintSwitch(System.Drawing.Graphics g)
        {
            var oldSmooth = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var t = TrackRect();
            using (var path = Theme.Round(t, t.Height / 2f))
            {
                using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(232, 236, 243))) g.FillPath(b, path);
                using (var pen = new System.Drawing.Pen(Theme.Hairline)) g.DrawPath(pen, path);
            }
            for (int i = 0; i < Codes.Length; i++)
            {
                var sr = SegRect(i);
                bool on = Codes[i] == active;
                if (on || i == hover)
                    using (var path = Theme.Round(sr, sr.Height / 2f))
                    {
                        using (var b = new System.Drawing.SolidBrush(on ? System.Drawing.Color.White : System.Drawing.Color.FromArgb(244, 246, 250))) g.FillPath(b, path);
                        if (on) using (var pen = new System.Drawing.Pen(Theme.Accent, 1.5f)) g.DrawPath(pen, path);
                    }
                var fr = FlagRect(i);
                if (on || i == hover) g.DrawImage(flags[i], fr);
                else
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = 0.45f });
                        g.DrawImage(flags[i], fr, 0, 0, flags[i].Width, flags[i].Height, System.Drawing.GraphicsUnit.Pixel, ia);
                    }
            }
            g.SmoothingMode = oldSmooth;
        }
    }
}
