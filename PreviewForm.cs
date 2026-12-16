using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace Pasteboard
{
    /// <summary>Large image preview shown beside the main window. Never takes focus.</summary>
    class PreviewForm : Form
    {
        readonly float s;
        readonly Font capFont;
        Image image;
        string imageFile = "";
        string caption = "";

        public PreviewForm(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Surface;
            DoubleBuffered = true;
            capFont = Theme.Ui(9.5f);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
                cp.ClassStyle |= 0x00020000;           // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle);
        }

        const int MA_NOACTIVATE = 3, WM_MOUSEACTIVATE = 0x21;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        /// <summary>Show the image of a clip next to the owner window, level with the given row (screen coords).</summary>
        public void ShowFor(Clip c, string imgDir, Rectangle owner, Rectangle rowOnScreen, string details)
        {
            if (c.ImageFile != imageFile)
            {
                image?.Dispose();
                image = null;
                imageFile = c.ImageFile;
                try
                {
                    using (var ms = new MemoryStream(File.ReadAllBytes(Path.Combine(imgDir, c.ImageFile))))
                    using (var img = Image.FromStream(ms))
                        image = new Bitmap(img);
                }
                catch { }
            }
            if (image == null) { HidePreview(); return; }
            caption = $"{image.Width} × {image.Height} px   ·   {details}";

            var wa = Screen.FromRectangle(owner).WorkingArea;
            int pad = (int)(10 * s), capH = capFont.Height + (int)(8 * s);
            int gap = (int)(8 * s);
            int spaceRight = wa.Right - owner.Right - gap, spaceLeft = owner.Left - wa.Left - gap;
            bool right = spaceRight >= spaceLeft;
            int maxW = Math.Min((int)(520 * s), Math.Max((int)(160 * s), right ? spaceRight : spaceLeft)) - pad * 2;
            int maxH = Math.Min((int)(520 * s), wa.Height - pad * 2 - capH);
            double k = Math.Min(1.0, Math.Min((double)maxW / image.Width, (double)maxH / image.Height));
            int iw = Math.Max(1, (int)(image.Width * k)), ih = Math.Max(1, (int)(image.Height * k));
            int capW = TextRenderer.MeasureText(caption, capFont).Width + pad * 2;
            int w = Math.Min(Math.Max(iw + pad * 2, capW), Math.Max(iw + pad * 2, (right ? spaceRight : spaceLeft))), h = ih + pad * 2 + capH;

            int x = right ? owner.Right + gap : owner.Left - gap - w;
            int y = rowOnScreen.Top + rowOnScreen.Height / 2 - h / 2;
            y = Math.Max(wa.Top, Math.Min(wa.Bottom - h, y));
            x = Math.Max(wa.Left, Math.Min(wa.Right - w, x));

            // show/position without ever activating (Form.Show/TopMost would steal focus and close the main window)
            const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
            Native.SetWindowPos(Handle, (IntPtr)(-1), x, y, w, h, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            shown = true;
            Invalidate();
        }

        bool shown;
        public bool IsShown => shown;
        public IntPtr SafeHandle => IsHandleCreated ? Handle : IntPtr.Zero;

        public void HidePreview()
        {
            if (!shown) return;
            Native.ShowWindow(Handle, 0);
            shown = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Rim)) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            if (image == null) return;
            int pad = (int)(10 * s), capH = capFont.Height + (int)(8 * s);
            int availW = ClientSize.Width - pad * 2, availH = ClientSize.Height - pad * 2 - capH;
            double k = Math.Min(1.0, Math.Min((double)availW / image.Width, (double)availH / image.Height));
            int iw = Math.Max(1, (int)(image.Width * k)), ih = Math.Max(1, (int)(image.Height * k));
            var ir = new Rectangle((ClientSize.Width - iw) / 2, pad, iw, ih);

            // checkerboard-free soft card behind the picture
            Theme.GlassCard(g, RectangleF.Inflate(ir, 3 * s, 3 * s), 10 * s, Theme.Card, Theme.Hairline, true);
            using (var path = Theme.Round(ir, 7 * s))
            {
                var st = g.Save();
                g.SetClip(path);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(image, ir);
                g.Restore(st);
            }
            TextRenderer.DrawText(g, caption, capFont, new Rectangle(pad, ClientSize.Height - pad - capH + (int)(4 * s), ClientSize.Width - pad * 2, capH),
                Theme.Secondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }
}
