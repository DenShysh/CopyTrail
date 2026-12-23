using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Pasteboard
{
    class PopupForm : Form
    {
        const string HotkeyChars = "1234567890QWERTYUIOPASDFGHJKLZXCVBNM";
        const int MinQuery = 2;

        readonly PasteboardApp app;
        readonly float s; // dpi scale
        readonly ClipList list;
        readonly TextBox search;
        readonly Panel header, searchBar;
        readonly Label info;
        readonly ToolTip tip;
        readonly PreviewForm preview;
        EditorForm editor;
        DateTime pinClick;
        bool pinHover;
        int pencilIndex = -1;
        bool pencilHover;          // text row whose icon turned into a pencil (after a click)
        Rectangle pencilRect;          // its tile, in list coordinates
        DateTime pencilStart;
        readonly Timer pencilTimer = new Timer { Interval = 30 };
        readonly System.Collections.Generic.Dictionary<int, Rectangle> tileRects = new System.Collections.Generic.Dictionary<int, Rectangle>(); // text-row icon tiles, list coords
        const double PencilAnimMs = 300;
        readonly ContextMenuStrip itemMenu;
        readonly Font textFont, textBold, metaFont, keyFont, titleFont, iconFont, iconSmall, tabIcon;
        List<Clip> view = new List<Clip>(); // pinned entries first
        int pinCount;
        int tipIndex = -1, hoverIndex = -1;
        bool closeHover, searchIconHover, sortHover;
        bool newestFirst;
        // filter tabs in the header: All · Images · Text · Links (files, URLs, paths)
        const int TabAll = 0, TabImages = 1, TabText = 2, TabLinks = 3, TabCount = 4;
        int tab, tabHover = -1;
        readonly int[] tabCounts = new int[TabCount];
        string SortText => newestFirst ? L.T("нові вгорі", "newest on top") : L.T("нові внизу", "newest at bottom");
        int Edge => (int)(6 * s);

        public PopupForm(PasteboardApp app)
        {
            this.app = app;
            Text = Store.DisplayName;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = Theme.Surface;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Font = Theme.Ui(9.5f);
            textFont = Theme.Ui(10f);
            textBold = Theme.Ui(10f, FontStyle.Bold);
            metaFont = Theme.Ui(8.25f);
            keyFont = Theme.Ui(8.5f, FontStyle.Bold);
            titleFont = Theme.Ui(10.5f, FontStyle.Bold);
            iconFont = Theme.Icon(11f);
            iconSmall = Theme.Icon(9f);
            tabIcon = Theme.Icon(10.5f);

            Padding = new Padding(Edge);
            MinimumSize = new Size((int)(340 * s), (int)(320 * s));
            Size = new Size(app.Settings.Int("Width", (int)(560 * s)), app.Settings.Int("Height", (int)(660 * s)));

            // ---------- header: title, count, close ----------
            header = new DoubleBufferedPanel { Dock = DockStyle.Top, Height = (int)(40 * s), BackColor = Theme.Surface };
            header.Paint += PaintHeader;
            newestFirst = app.Settings.Int("NewestFirst", 0) == 1;
            header.MouseMove += (o, e) =>
            {
                bool h = CloseRect().Contains(e.Location);
                bool sh = SortRect().Contains(e.Location);
                int th = TabAt(e.Location);
                if (h != closeHover || sh != sortHover || th != tabHover)
                {
                    if (th != tabHover || sh != sortHover) tip.SetToolTip(header, th >= 0 ? TabTip(th) : sh ? SortText : null);
                    closeHover = h; sortHover = sh; tabHover = th; header.Invalidate();
                }
                header.Cursor = h || sh || th >= 0 ? Cursors.Hand : Cursors.Default;
            };
            header.MouseLeave += (o, e) => { if (closeHover || sortHover || tabHover >= 0) { closeHover = sortHover = false; tabHover = -1; header.Invalidate(); } };
            header.MouseDown += (o, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (CloseRect().Contains(e.Location)) { HideNow(); return; }
                if (SortRect().Contains(e.Location)) { ToggleSort(); return; }
                int ti = TabAt(e.Location);
                if (ti >= 0) { SetTab(ti); return; }
                Native.ReleaseCapture();
                Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
            };

            // ---------- list ----------
            list = new ClipList(s)
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Surface,
                ItemHeight = textFont.Height + metaFont.Height + (int)(18 * s),
            };
            list.DrawRow = DrawRow;
            list.HeaderHeight = metaFont.Height + (int)(14 * s);
            list.DrawHeader = DrawHeaderRow;
            list.ItemActivated += (o, e) =>
            {
                // a fast second click on the pin button lands on whatever row has moved under it
                if ((DateTime.Now - pinClick).TotalMilliseconds > SystemInformation.DoubleClickTime) CopySelectedAndClose();
            };
            list.SelectedIndexChanged += (o, e) => { UpdateInfo(); header.Invalidate(); };
            list.MouseMove += ListMouseMove;
            list.MouseLeave += (o, e) => SetHover(-1);
            list.MouseDown += (o, e) =>
            {
                int i = list.IndexFromPoint(e.Location);
                if (e.Button == MouseButtons.Right)
                {
                    if (i >= 0 && !list.IsSelected(i)) list.SelectedIndex = i;
                    return;
                }
                if (e.Button != MouseButtons.Left || i < 0) return;
                if (OnPin(i, e.Location))
                {
                    if (e.Clicks > 1) return;
                    pinClick = DateTime.Now;
                    TogglePin(new List<Clip> { view[i] });
                    return;
                }
                if ((ModifierKeys & (Keys.Shift | Keys.Control)) != 0) { header.Invalidate(); return; }
                if (OnTile(i, e.Location)) { ResetPencil(); OpenEditor(view[i]); return; }
            };
            list.MouseLeave += (o, e) => ResetPencil();
            pencilTimer.Tick += (o, e) =>
            {
                if (pencilIndex < 0) pencilTimer.Stop(); // keeps running while the pencil "writes"
                if (pencilIndex >= 0 && pencilIndex < view.Count) list.Invalidate(list.ItemRect(pencilIndex));
            };
            list.KeyPress += (o, e) =>
            {
                // typing while the list has focus goes into the search box
                if (!char.IsControl(e.KeyChar))
                {
                    search.Focus();
                    search.AppendText(e.KeyChar.ToString());
                    e.Handled = true;
                }
            };

            // ---------- info line (time + source of the selected item) ----------
            info = new Label
            {
                Dock = DockStyle.Bottom,
                Height = metaFont.Height * 2 + (int)(10 * s),
                Font = metaFont,
                ForeColor = Theme.Secondary,
                BackColor = Theme.Surface,
                AutoEllipsis = true,
                UseMnemonic = false,
                Padding = new Padding((int)(12 * s), (int)(4 * s), (int)(8 * s), 0),
            };

            // ---------- search pill with icon on the right ----------
            searchBar = new DoubleBufferedPanel { Dock = DockStyle.Bottom, Height = (int)(50 * s), BackColor = Theme.Surface };
            search = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.Ui(10.5f), BackColor = Theme.Card, ForeColor = Theme.Label };
            searchBar.Controls.Add(search);
            searchBar.Paint += PaintSearchBar;
            searchBar.Resize += (o, e) => LayoutSearch();
            searchBar.MouseMove += (o, e) =>
            {
                bool h = SearchIconRect().Contains(e.Location);
                if (h != searchIconHover) { searchIconHover = h; searchBar.Invalidate(); }
                searchBar.Cursor = h && search.Text.Length > 0 ? Cursors.Hand : Cursors.IBeam;
            };
            searchBar.MouseLeave += (o, e) => { if (searchIconHover) { searchIconHover = false; searchBar.Invalidate(); } };
            searchBar.MouseDown += (o, e) =>
            {
                if (SearchIconRect().Contains(e.Location) && search.Text.Length > 0) search.Text = "";
                search.Focus();
            };
            search.TextChanged += (o, e) => { Reload(); searchBar.Invalidate(); };
            search.GotFocus += (o, e) => searchBar.Invalidate();
            search.LostFocus += (o, e) => searchBar.Invalidate();
            search.HandleCreated += (o, e) =>
                Native.SendMessage(search.Handle, Native.EM_SETCUEBANNER, (IntPtr)1, L.T("Пошук від 2 символів", "Search (2+ characters)"));

            // dock order: Fill first, then edges (last added docks first)
            Controls.Add(list);
            Controls.Add(header);
            Controls.Add(searchBar);

            preview = new PreviewForm(s);
            list.SelectedIndexChanged += (o, e) => UpdatePreview();
            list.MouseLeave += (o, e) => UpdatePreview();
            Move += (o, e) => UpdatePreview();
            list.MouseWheel += (o, e) => { SetHover(list.IndexFromPoint(e.Location)); UpdatePreview(); };
            Resize += (o, e) => UpdatePreview();

            tip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 700, ReshowDelay = 200 };

            itemMenu = Theme.NewMenu();
            itemMenu.Opening += (o, e) => { BuildItemMenu(); e.Cancel = itemMenu.Items.Count == 0; };
            list.ContextMenuStrip = itemMenu;

            Deactivate += (o, e) => BeginInvoke(new Action(() =>
            {
                if (itemMenu.Visible) return;
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == Handle) return;
                if (editor != null && !editor.IsDisposed && editor.Visible) return;
                if (fg != IntPtr.Zero && fg == preview.SafeHandle) { Native.ForceForeground(Handle); return; }
                HideNow();
            }));
        }

        class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.RoundCorners(Handle);
        }

        // ---------- borderless: resize from edges ----------
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_NCHITTEST)
            {
                base.WndProc(ref m);
                long lp = m.LParam.ToInt64();
                var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                int e = Edge;
                bool l = p.X < e, r = p.X >= ClientSize.Width - e, t = p.Y < e, b = p.Y >= ClientSize.Height - e;
                if (t && l) m.Result = (IntPtr)13;
                else if (t && r) m.Result = (IntPtr)14;
                else if (b && l) m.Result = (IntPtr)16;
                else if (b && r) m.Result = (IntPtr)17;
                else if (l) m.Result = (IntPtr)10;
                else if (r) m.Result = (IntPtr)11;
                else if (t) m.Result = (IntPtr)12;
                else if (b) m.Result = (IntPtr)15;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var pen = new Pen(Theme.Rim)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }

        // ---------- header ----------
        // tucked into the top-right corner (only the resize edge is left around it)
        Rectangle CloseRect()
        {
            int sz = (int)(20 * s);
            return new Rectangle(header.Width - sz, 0, sz, sz);
        }

        // right edge of the time column text in the rows (same coordinates as the header)
        int TimeRight => list.RowWidth - (int)(4 * s) - 1 - (int)(10 * s);

        // round icon-only button; its right edge lines up with the end of the time text in the rows
        Rectangle SortRect()
        {
            int h = (int)(22 * s);
            return new Rectangle(TimeRight - h, (header.Height - h) / 2, h, h);
        }

        void ToggleSort()
        {
            newestFirst = !newestFirst;
            app.Settings.Set("NewestFirst", newestFirst ? 1 : 0);
            app.Settings.Save();
            if (sortHover) tip.SetToolTip(header, SortText);
            Reload();
        }

        // ---------- filter tabs ----------
        static string TabName(int i) =>
            i == TabImages ? L.T("Зображення", "Images") : i == TabText ? L.T("Текст", "Text") : i == TabLinks ? L.T("Посилання", "Links") : L.T("Всі", "All");

        static string TabGlyph(int i) =>
            i == TabImages ? Theme.GPhoto : i == TabText ? Theme.GText : i == TabLinks ? Theme.GLink : "\uE71D"; // AllApps grid

        string TabTip(int i) =>
            (i == TabLinks ? L.T("Посилання і файли", "Links and files") : TabName(i)) + $" · {tabCounts[i]}   (Ctrl+{i + 1})";

        /// <summary>Equal icon segments, same height and centre line as the sort button.</summary>
        Rectangle[] TabRects()
        {
            var sr = SortRect();
            int seg = (int)(30 * s);
            int total = seg * TabCount;
            // centred in the header, apart from the sort button; never over the title + counter or the sort button
            int minLeft = (int)(48 * s) + TextRenderer.MeasureText(Store.DisplayName, titleFont).Width + TextRenderer.MeasureText("0000", metaFont).Width;
            int maxLeft = sr.Left - (int)(8 * s) - total;
            int x = Math.Max(minLeft, Math.Min(maxLeft, (header.Width - total) / 2));
            var r = new Rectangle[TabCount];
            for (int i = 0; i < TabCount; i++) r[i] = new Rectangle(x + seg * i, sr.Y, seg, sr.Height);
            return r;
        }

        Rectangle TabsBounds()
        {
            var r = TabRects();
            return Rectangle.FromLTRB(r[0].Left, r[0].Top, r[TabCount - 1].Right, r[0].Bottom);
        }

        int TabAt(Point pt)
        {
            var r = TabRects();
            for (int i = 0; i < r.Length; i++) if (r[i].Contains(pt)) return i;
            return -1;
        }

        void SetTab(int i)
        {
            i = ((i % TabCount) + TabCount) % TabCount;
            if (i == tab) return;
            tab = i;
            if (tabHover >= 0) tip.SetToolTip(header, TabTip(tabHover));
            Reload();
        }

        static bool InTab(Clip c, int t)
        {
            switch (t)
            {
                case TabImages: return c.Kind == ClipKind.Image;
                case TabText: return c.Kind == ClipKind.Text && !IsLinkText(c.Text);
                case TabLinks: return c.Kind == ClipKind.Files || (c.Kind == ClipKind.Text && IsLinkText(c.Text));
                default: return true;
            }
        }

        // iOS-style segmented control: grey track, the active tab is a raised white pill with a blue icon
        void PaintTabs(Graphics g)
        {
            var b = TabsBounds();
            using (var p = Theme.Round(b, b.Height / 2f))
            using (var br = new SolidBrush(Color.FromArgb(234, 237, 243))) g.FillPath(br, p);
            var r = TabRects();
            int inset = Math.Max(2, (int)(2 * s));
            for (int i = 0; i < TabCount; i++)
            {
                bool sel = i == tab, hov = i == tabHover && !sel;
                var pr = Rectangle.Inflate(r[i], -inset / 2, -inset);
                if (i == 0) pr.X += inset / 2;
                if (i == TabCount - 1) pr.Width -= inset / 2;
                if (sel)
                {
                    var sh = pr; sh.Offset(0, 1);
                    using (var p = Theme.Round(sh, sh.Height / 2f))
                    using (var br = new SolidBrush(Color.FromArgb(28, 20, 40, 80))) g.FillPath(br, p);
                    using (var p = Theme.Round(pr, pr.Height / 2f))
                    {
                        using (var br = new SolidBrush(Color.White)) g.FillPath(br, p);
                        using (var pen = new Pen(Color.FromArgb(222, 228, 238))) g.DrawPath(pen, p);
                    }
                }
                else if (hov)
                    using (var p = Theme.Round(pr, pr.Height / 2f))
                    using (var br = new SolidBrush(Color.FromArgb(222, 227, 236))) g.FillPath(br, p);
                var col = sel ? Theme.Accent : hov ? Theme.Label : Color.FromArgb(100, 105, 116);
                Theme.DrawGlyph(g, TabGlyph(i), tabIcon, r[i], col);
            }
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int x = (int)(8 * s);
            int tile = (int)(24 * s);
            var tr = new Rectangle(x, (header.Height - tile) / 2, tile, tile);
            var appBmp = Theme.AppIconBitmap(tile);
            if (appBmp != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(appBmp, tr);
            }
            else
            {
                using (var path = Theme.Round(tr, 7 * s))
                using (var br = new LinearGradientBrush(tr, Color.FromArgb(64, 156, 255), Color.FromArgb(10, 110, 240), 90f))
                    g.FillPath(br, path);
                Theme.DrawGlyph(g, Theme.GClipboard, iconSmall, tr, Color.White);
            }
            x = tr.Right + (int)(8 * s);
            var titleSize = TextRenderer.MeasureText(Store.DisplayName, titleFont);
            TextRenderer.DrawText(g, Store.DisplayName, titleFont, new Point(x, (header.Height - titleSize.Height) / 2), Theme.Label);
            x += titleSize.Width + (int)(4 * s);

            string q = search.Text.Trim();
            int inTab = tabCounts[tab];
            string count = q.Length >= MinQuery ? L.T($"знайдено {view.Count} з {inTab}", $"found {view.Count} of {inTab}") : $"{inTab}";
            if (list.IsMulti) count = L.T($"виділено {list.SelectedIndices.Count} · Ctrl+C копіює разом", $"{list.SelectedIndices.Count} selected · Ctrl+C copies together");
            if (app.Paused) count = L.T("пауза · ", "paused · ") + count;
            var tb = TabsBounds();
            var cs = TextRenderer.MeasureText(count, metaFont);
            var countRect = new Rectangle(x, (header.Height - cs.Height) / 2 + 1, Math.Max(0, tb.Left - (int)(6 * s) - x), cs.Height);
            TextRenderer.DrawText(g, count, metaFont, countRect, Theme.Secondary, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            PaintTabs(g);

            var sr = SortRect();
            if (sortHover) // no background at rest, a light grey circle on hover (like the close button)
                using (var p = Theme.Round(sr, sr.Height / 2f))
                using (var b = new SolidBrush(Color.FromArgb(225, 230, 240))) g.FillPath(b, p);
            Theme.DrawGlyph(g, newestFirst ? "\uE74A" : "\uE74B", iconSmall, sr, Theme.Accent);

            var cr = CloseRect();
            if (closeHover)
                using (var p = Theme.Round(cr, cr.Height / 2f))
                using (var b = new SolidBrush(Color.FromArgb(225, 230, 240))) g.FillPath(b, p);
            Theme.DrawGlyph(g, Theme.GClose, iconSmall, cr, closeHover ? Theme.Label : Theme.Secondary);
        }

        // ---------- search bar ----------
        Rectangle PillRect() => new Rectangle((int)(4 * s), (int)(6 * s), searchBar.Width - (int)(8 * s), searchBar.Height - (int)(12 * s));

        Rectangle SearchIconRect()
        {
            var p = PillRect();
            int sz = p.Height - (int)(8 * s);
            return new Rectangle(p.Right - sz - (int)(5 * s), p.Y + (p.Height - sz) / 2, sz, sz);
        }

        void LayoutSearch()
        {
            var p = PillRect();
            int left = p.X + (int)(16 * s);
            search.Width = Math.Max(10, SearchIconRect().Left - left - (int)(6 * s));
            search.Location = new Point(left, p.Y + (p.Height - search.Height) / 2);
        }

        void PaintSearchBar(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = PillRect();
            bool focused = search.Focused;
            Theme.GlassCard(g, p, p.Height / 2f, Theme.Card, focused ? Color.FromArgb(150, 10, 132, 255) : Theme.Rim, true);
            var ir = SearchIconRect();
            bool active = search.Text.Length > 0;
            if (active)
            {
                using (var path = Theme.Round(ir, ir.Height / 2f))
                using (var b = new SolidBrush(searchIconHover ? Color.FromArgb(200, 222, 255) : Theme.AccentSoft)) g.FillPath(b, path);
            }
            // with text: hovering the icon turns it into "clear"
            bool clear = active && searchIconHover;
            Theme.DrawGlyph(g, clear ? Theme.GClose : Theme.GSearch, clear ? iconSmall : iconFont, ir, active ? Theme.Accent : Theme.Secondary);
        }

        // ---------------- showing / hiding ----------------
        public void ShowAt(Point cursor)
        {
            search.Text = "";
            tab = TabAll; // every opening starts on "All"
            Reload();

            var wa = Screen.FromPoint(cursor).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(cursor.X - Width / 2, wa.Right - Width));
            int y = Math.Max(wa.Top, Math.Min(cursor.Y - Height / 2, wa.Bottom - Height));
            Location = new Point(x, y);

            if (!Visible) Show();
            LayoutSearch();
            Native.ForceForeground(Handle);
            Activate();
            search.Focus();
            SelectLast();
            UpdatePreview();
        }

        /// <summary>Called from the global mouse hook: a click outside all CopyTrail windows closes them.</summary>
        public void OnGlobalMouseDown(Point pt)
        {
            if (!Visible) return;
            if (Bounds.Contains(pt)) return;
            if (editor != null && !editor.IsDisposed && editor.Visible && editor.Bounds.Contains(pt)) return;
            if (itemMenu.Visible && itemMenu.Bounds.Contains(pt)) return;
            if (preview.IsShown && preview.Bounds.Contains(pt)) return;
            BeginInvoke(new Action(HideNow)); // don't do UI work inside the hook callback
        }

        public void HideNow()
        {
            if (!Visible) return;
            tip.Hide(list);
            preview.HidePreview();
            ResetPencil();
            if (editor != null && !editor.IsDisposed) { var ed = editor; editor = null; ed.Close(); }
            SaveSize();
            Hide();
        }

        public void SaveSize()
        {
            app.Settings.Set("Width", Width);
            app.Settings.Set("Height", Height);
            app.Settings.Save();
        }

        public void RefreshIfVisible()
        {
            if (Visible) Reload();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideNow();
                return;
            }
            base.OnFormClosing(e);
        }

        // ---------------- data ----------------
        void Reload(Clip select = null)
        {
            var source = app.Store.History;
            string q = search.Text.Trim();
            Array.Clear(tabCounts, 0, TabCount);
            var inTab = new List<Clip>(source.Count);
            foreach (var c in source)
            {
                tabCounts[TabAll]++;
                int t = c.Kind == ClipKind.Image ? TabImages : InTab(c, TabLinks) ? TabLinks : TabText;
                tabCounts[t]++;
                if (tab == TabAll || tab == t) inTab.Add(c);
            }
            view = q.Length >= MinQuery ? inTab.Where(c => c.Matches(q)).ToList() : inTab;
            if (newestFirst) view.Reverse();
            var pinned = view.Where(c => c.Pinned).OrderBy(c => c.PinnedAt).ToList();
            view = pinned.Concat(view.Where(c => !c.Pinned)).ToList();
            pinCount = pinned.Count;
            list.AnchorBottom = !newestFirst;

            pencilIndex = -1;
            tileRects.Clear();
            list.SetItems(view, pinCount);
            hoverIndex = -1;
            header.Invalidate();
            int keep = select == null ? -1 : view.IndexOf(select);
            if (keep >= 0) list.SelectedIndex = keep; else SelectLast();
        }

        void SelectLast()
        {
            if (list.Items.Count == 0) { UpdateInfo(); return; }
            // the newest entry; a pinned one only when there is nothing else
            list.SelectedIndex = newestFirst && pinCount < list.Items.Count ? pinCount : newestFirst ? 0 : list.Items.Count - 1;
        }

        Clip Selected => list.SelectedIndex >= 0 && list.SelectedIndex < view.Count ? view[list.SelectedIndex] : null;

        string HotkeyFor(int index)
        {
            int fromBottom = view.Count - 1 - index;
            return fromBottom >= 0 && fromBottom < HotkeyChars.Length ? HotkeyChars[fromBottom].ToString() : "";
        }

        void UpdateInfo()
        {
            var c = Selected;
            if (c == null) { info.Text = ""; return; }
            string where;
            if (!string.IsNullOrEmpty(c.Url)) where = c.Url;
            else if (c.Kind == ClipKind.Files) where = c.Text.Replace("\r\n", "  |  ");
            else where = c.Title;
            string line1 = c.Time.ToString("dd.MM.yyyy HH:mm:ss") + (string.IsNullOrEmpty(c.App) ? "" : "  ·  " + c.App);
            info.Text = line1 + "\n" + where;
        }

        // ---------------- actions ----------------
        List<Clip> SelectedClips => list.SelectedIndices.Where(i => i >= 0 && i < view.Count).Select(i => view[i]).ToList();

        void CopySelectedAndClose(bool plainText = false)
        {
            if (list.IsMulti)
            {
                if (app.CopyManyToClipboard(SelectedClips, plainText)) HideNow();
                return;
            }
            var c = Selected;
            if (c == null) return;
            if (app.CopyToClipboard(c, plainText)) HideNow();
        }

        void DeleteSelected()
        {
            if (list.IsMulti)
            {
                var sel = SelectedClips;
                int first = list.SelectedIndices[0];
                foreach (var x in sel) app.Store.Remove(x);
                Reload();
                if (list.Items.Count > 0) list.SelectedIndex = Math.Min(first, list.Items.Count - 1);
                return;
            }
            var c = Selected;
            if (c == null) return;
            int i = list.SelectedIndex;
            app.Store.Remove(c);
            Reload();
            if (list.Items.Count > 0) list.SelectedIndex = Math.Min(i, list.Items.Count - 1);
        }

        /// <summary>Pins the entries, or unpins them if all are pinned already.</summary>
        void TogglePin(List<Clip> clips)
        {
            if (clips.Count == 0) return;
            app.Store.SetPinned(clips, !clips.All(c => c.Pinned));
            Reload(clips[0]);
        }

        ToolStripMenuItem PinItem()
        {
            var clips = SelectedClips;
            bool unpin = clips.All(c => c.Pinned);
            string n = clips.Count > 1 ? $" ({clips.Count})" : "";
            var pin = Theme.Item((unpin ? L.T("Відкріпити", "Unpin") : L.T("Закріпити", "Pin")) + n, unpin ? Theme.GUnpin : Theme.GPin, (o, e) => TogglePin(clips));
            pin.ShortcutKeyDisplayString = "Ctrl+P";
            return pin;
        }

        void BuildItemMenu()
        {
            itemMenu.Items.Clear();
            if (list.IsMulti)
            {
                int n = list.SelectedIndices.Count;
                var cm = Theme.Item(L.T($"Копіювати разом ({n})", $"Copy together ({n})"), Theme.GCopy, (o, e) => CopySelectedAndClose());
                cm.ShortcutKeyDisplayString = "Ctrl+C";
                itemMenu.Items.Add(cm);
                var pm = Theme.Item(L.T("Разом як звичайний текст", "Together as plain text"), Theme.GText, (o, e) => CopySelectedAndClose(true));
                pm.ShortcutKeyDisplayString = "Ctrl+Shift+C";
                itemMenu.Items.Add(pm);
                itemMenu.Items.Add(PinItem());
                itemMenu.Items.Add(new ToolStripSeparator());
                var dm = Theme.Item(L.T($"Видалити ({n})", $"Delete ({n})"), Theme.GDelete, (o, e) => DeleteSelected(), Theme.Danger);
                dm.ShortcutKeyDisplayString = "Del";
                itemMenu.Items.Add(dm);
                return;
            }
            var c = Selected;
            if (c == null) return;
            var copy = Theme.Item(L.T("Копіювати", "Copy"), Theme.GCopy, (o, e) => CopySelectedAndClose());
            copy.ShortcutKeyDisplayString = "Enter";
            itemMenu.Items.Add(copy);
            if (c.Kind == ClipKind.Text && c.HasFormatting)
            {
                var plain = Theme.Item(L.T("Копіювати як звичайний текст", "Copy as plain text"), Theme.GText, (o, e) => CopySelectedAndClose(true));
                plain.ShortcutKeyDisplayString = "Ctrl+Shift+C";
                itemMenu.Items.Add(plain);
            }
            if (!string.IsNullOrEmpty(c.Url))
            {
                itemMenu.Items.Add(Theme.Item(L.T("Відкрити посилання", "Open link"), Theme.GGlobe, (o, e) => app.OpenSource(c)));
                itemMenu.Items.Add(Theme.Item(L.T("Копіювати посилання", "Copy link"), Theme.GLink, (o, e) => { app.CopyToClipboard(new Clip { Kind = ClipKind.Text, Text = c.Url }); HideNow(); }));
            }
            else if (c.Kind != ClipKind.Text)
                itemMenu.Items.Add(Theme.Item(L.T("Показати в провіднику", "Show in Explorer"), Theme.GFolder, (o, e) => app.OpenSource(c)));
            itemMenu.Items.Add(PinItem());
            itemMenu.Items.Add(new ToolStripSeparator());
            var del = Theme.Item(L.T("Видалити", "Delete"), Theme.GDelete, (o, e) => DeleteSelected(), Theme.Danger);
            del.ShortcutKeyDisplayString = "Del";
            itemMenu.Items.Add(del);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            Keys mods = keyData & Keys.Modifiers;

            switch (keyData)
            {
                case Keys.Escape:
                    if (search.Text.Length > 0) search.Text = "";
                    else HideNow();
                    return true;
                case Keys.Enter:
                case Keys.Control | Keys.C:
                case Keys.Control | Keys.Insert:
                    CopySelectedAndClose();
                    return true;
                case Keys.Shift | Keys.Up: list.ExtendTo((list.SelectedIndex < 0 ? list.Items.Count : list.SelectedIndex) - 1); header.Invalidate(); return true;
                case Keys.Shift | Keys.Down: list.ExtendTo(list.SelectedIndex + 1); header.Invalidate(); return true;
                case Keys.Up: MoveSel(-1); return true;
                case Keys.Down: MoveSel(1); return true;
                case Keys.PageUp: MoveSel(-Math.Max(1, list.VisibleRows - 1)); return true;
                case Keys.PageDown: MoveSel(Math.Max(1, list.VisibleRows - 1)); return true;
                case Keys.Control | Keys.Home: MoveSel(-100000); return true;
                case Keys.Control | Keys.End: MoveSel(100000); return true;
                case Keys.Control | Keys.Shift | Keys.C:
                    CopySelectedAndClose(true);
                    return true;
                case Keys.Control | Keys.P: TogglePin(SelectedClips); return true;
                case Keys.Control | Keys.D1: SetTab(TabAll); return true;
                case Keys.Control | Keys.D2: SetTab(TabImages); return true;
                case Keys.Control | Keys.D3: SetTab(TabText); return true;
                case Keys.Control | Keys.D4: SetTab(TabLinks); return true;
                case Keys.Control | Keys.Tab: SetTab(tab + 1); return true;
                case Keys.Control | Keys.Shift | Keys.Tab: SetTab(tab - 1); return true;
                case Keys.F2:
                    if (Selected != null && Selected.Kind == ClipKind.Text) OpenEditor(Selected);
                    return true;
                case Keys.Shift | Keys.Delete:
                    DeleteSelected();
                    return true;
                case Keys.Delete:
                    if (search.Text.Length == 0 || !search.Focused) { DeleteSelected(); return true; }
                    break;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        void MoveSel(int delta)
        {
            if (list.Items.Count == 0) return;
            int i = list.SelectedIndex < 0 ? list.Items.Count - 1 : list.SelectedIndex + delta;
            list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, i));
        }

        /// <summary>One line: time · app · link/title (for the hover tip).</summary>
        static string DetailsLine(Clip c)
        {
            string where = !string.IsNullOrEmpty(c.Url) ? c.Url : c.Title;
            if (where.Length > 120) where = where.Substring(0, 120) + "…";
            string line = c.Time.ToString("dd.MM.yyyy HH:mm");
            if (!string.IsNullOrEmpty(c.Url)) return line + (string.IsNullOrEmpty(c.App) ? "" : "  ·  " + c.App) + "  ·  " + where;
            return string.IsNullOrEmpty(c.SourceText) ? line : line + "  ·  " + (c.SourceText.Length > 120 ? c.SourceText.Substring(0, 120) + "…" : c.SourceText);
        }

        /// <summary>Full time + source.</summary>
        static string Details(Clip c)
        {
            string where = !string.IsNullOrEmpty(c.Url) ? c.Url : c.Title;
            string line1 = c.Time.ToString("dd.MM.yyyy HH:mm:ss") + (string.IsNullOrEmpty(c.App) ? "" : "  ·  " + c.App);
            return string.IsNullOrEmpty(where) || c.Kind == ClipKind.Files ? line1 : line1 + "\n" + where;
        }

        // ---------------- side preview for images ----------------
        void UpdatePreview()
        {
            if (preview == null) return;
            if (!Visible) { preview.HidePreview(); return; }
            bool mouseOverList = list.ClientRectangle.Contains(list.PointToClient(Cursor.Position));
            int i = mouseOverList && hoverIndex >= 0 ? hoverIndex : list.SelectedIndex;
            if (mouseOverList && hoverIndex >= 0 && view[hoverIndex].Kind != ClipKind.Image) i = -1;
            if (i < 0 || i >= view.Count || view[i].Kind != ClipKind.Image) { preview.HidePreview(); return; }
            var row = list.RectangleToScreen(list.ItemRect(i));
            preview.ShowFor(view[i], app.Store.ImgDir, Bounds, row, DetailsLine(view[i]));
        }

        // ---------------- hover + tooltip ----------------
        void SetHover(int i)
        {
            if (i == hoverIndex) return;
            int old = hoverIndex;
            hoverIndex = i;
            UpdatePreview();
            if (old >= 0 && old < list.Items.Count) list.Invalidate(list.ItemRect(old));
            if (i >= 0 && i < list.Items.Count) list.Invalidate(list.ItemRect(i));
        }

        void ListMouseMove(object sender, MouseEventArgs e)
        {
            int i = list.IndexFromPoint(e.Location);
            if (i >= 0 && !list.ItemRect(i).Contains(e.Location)) i = -1;
            bool ph = OnTile(i, e.Location);
            if (ph && i != pencilIndex)
            {
                ResetPencil();
                pencilIndex = i;
                pencilStart = DateTime.Now;
                pencilTimer.Start();
                list.Invalidate(list.ItemRect(i));
            }
            else if (!ph && pencilIndex >= 0) ResetPencil();
            bool pin = OnPin(i, e.Location);
            list.Cursor = ph || pin ? Cursors.Hand : Cursors.Default;
            SetHover(i);
            if (pin != pinHover)
            {
                pinHover = pin;
                if (i >= 0) list.Invalidate(list.ItemRect(i));
                tipIndex = -2; // force tooltip refresh
            }
            if (pin)
            {
                if (tipIndex == -4) return;
                tipIndex = -4;
                tip.SetToolTip(list, view[i].Pinned ? L.T("Відкріпити  (Ctrl+P)", "Unpin  (Ctrl+P)") : L.T("Закріпити вгорі  (Ctrl+P)", "Pin to the top  (Ctrl+P)"));
                return;
            }
            if (ph != pencilHover)
            {
                pencilHover = ph;
                if (pencilIndex >= 0 && pencilIndex < view.Count) list.Invalidate(list.ItemRect(pencilIndex));
                tipIndex = -2; // force tooltip refresh
            }
            if (ph) { if (tipIndex != -3) { tipIndex = -3; tip.SetToolTip(list, L.T("Редагувати  (F2)", "Edit  (F2)")); } return; }
            if (i == tipIndex) return;
            tipIndex = i;
            if (i < 0 || i >= view.Count) { tip.SetToolTip(list, null); return; }
            var c = view[i];
            if (c.Kind == ClipKind.Image) { tip.SetToolTip(list, null); return; }
            string t = c.Text.Trim();
            if (t.Length > 200) t = t.Substring(0, 200).TrimEnd() + "…";
            t += "\n\n" + DetailsLine(c);
            tip.SetToolTip(list, t);
        }

        static System.Globalization.CultureInfo Uk => L.Culture;
        Font headerFont;

        Font timeFont;

        /// <summary>Relative time for the last hour, otherwise null.</summary>
        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 0 || d.TotalMinutes >= 60) return null;
            if (d.TotalMinutes < 1) return L.T("щойно", "just now");
            return L.T($"{(int)d.TotalMinutes} хв тому", $"{(int)d.TotalMinutes} min ago");
        }

        /// <summary>Pinned entries have no day title above them, so older ones show the day under the time.</summary>
        static string ShortDay(DateTime t)
        {
            var today = DateTime.Today;
            if (t.Date == today) return null;
            if (t.Date == today.AddDays(-1)) return L.T("вчора", "yesterday");
            return t.ToString(t.Year == today.Year ? "d MMM" : "dd.MM.yyyy", Uk);
        }

        static string DayTitle(DateTime d)
        {
            var today = DateTime.Today;
            if (d == today) return L.T("Сьогодні", "Today");
            if (d == today.AddDays(-1)) return L.T("Вчора", "Yesterday");
            return d.ToString(d.Year == today.Year ? "d MMMM" : "d MMMM yyyy", Uk);
        }

        void DrawHeaderRow(Graphics g, Rectangle r, int index)
        {
            if (headerFont == null) headerFont = Theme.Ui(8.25f, FontStyle.Bold);
            using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, r);
            string t = index < pinCount ? L.T("Закріплені", "Pinned") : DayTitle(view[index].Time.Date);
            int x = r.X + (int)(12 * s);
            var ts = TextRenderer.MeasureText(t, headerFont);
            int ty = r.Bottom - ts.Height - (int)(3 * s);
            TextRenderer.DrawText(g, t, headerFont, new Point(x, ty), Theme.Secondary, TextFormatFlags.PreserveGraphicsClipping);
            int ly = ty + ts.Height / 2;
            using (var pen = new Pen(Theme.Hairline))
                g.DrawLine(pen, x + ts.Width + (int)(6 * s), ly, r.Right - (int)(12 * s), ly);
        }

        // ---------------- drawing rows ----------------
        void DrawRow(Graphics g, Rectangle r, int index, bool sel)
        {
            if (index < 0 || index >= view.Count) return;
            var c = view[index];
            bool hov = index == hoverIndex;

            using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, r);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var card = new RectangleF(r.X + 4 * s, r.Y + 2 * s, r.Width - 8 * s - 1, r.Height - 4 * s - 1);
            if (sel) Theme.GlassCard(g, card, 12 * s, Theme.Card, Color.FromArgb(120, 10, 132, 255), true);
            else if (hov) Theme.GlassCard(g, card, 12 * s, Theme.CardHover, Theme.Hairline, false);

            int x = (int)(card.X + 8 * s);
            int cy = r.Y + r.Height / 2;

            // kind tile or image thumbnail
            int tile = r.Height - (int)(14 * s);
            if (c.Kind == ClipKind.Image && Thumb(c, tile) is Image th)
            {
                var ir = new Rectangle(x, cy - tile / 2, tile, tile);
                using (var p = Theme.Round(ir, 9 * s))
                {
                    var clip = g.Clip;
                    g.SetClip(p, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(th, ir);
                    g.Clip = clip;
                    using (var pen = new Pen(Theme.Hairline)) g.DrawPath(pen, p);
                }
                x += tile + (int)(10 * s);
            }
            else
            {
                var tr = new Rectangle(x, cy - tile / 2, tile, tile);
                tileRects[index] = new Rectangle(tr.X, tr.Y - r.Y + list.ItemRect(index).Y, tr.Width, tr.Height);
                bool pencil = index == pencilIndex;
                double pp = pencil ? PencilProgress() : 0;
                using (var p = Theme.Round(tr, 9 * s))
                using (var b = new LinearGradientBrush(tr, Color.FromArgb(250, 252, 255), Color.FromArgb(230, 237, 248), 90f))
                {
                    g.FillPath(b, p);
                    if (pencil)
                        using (var ab = new SolidBrush(Color.FromArgb((int)(255 * pp), Theme.AccentSoft))) g.FillPath(ab, p);
                    if (pencil && pencilHover)
                        using (var hb = new SolidBrush(Color.FromArgb(200, 222, 255))) g.FillPath(hb, p);
                    using (var pen = new Pen(pencil ? Blend(Theme.Hairline, Theme.Accent, pencilHover ? 1 : pp * 0.6) : Theme.Hairline, pencil && pencilHover ? 1.5f : 1f)) g.DrawPath(pen, p);
                }
                if (!pencil)
                    Theme.DrawGlyph(g, KindGlyph(c), iconFont, tr, KindColor(c));
                else
                {
                    pencilRect = new Rectangle(tr.X, tr.Y - r.Y + list.ItemRect(index).Y, tr.Width, tr.Height);
                    if (pp >= 1) DrawWritingPencil(g, tr);
                    else
                    {
                        // old icon shrinks and fades out, pencil grows and fades in (with a slight turn)
                        AnimGlyph(g, KindGlyph(c), tr, KindColor(c), 1 - pp, 1 - 0.5 * pp, 0);
                        AnimGlyph(g, Theme.GEdit, tr, Theme.Accent, pp, 0.5 + 0.5 * pp, (float)(-30 * (1 - pp)));
                    }
                }
                x += tile + (int)(10 * s);
            }

            // time column on the right: clock time + L.T("N хв тому", "N min ago") for the last hour
            int timeColW = TimeColW, timeX = TimeX(r);
            int w = timeX - x - (int)(10 * s);
            if (c.Pinned || hov)
            {
                var pr = PinRect(r);
                w = pr.X - x - (int)(4 * s);
                bool over = hov && pinHover;
                if (over)
                    using (var p = Theme.Round(pr, pr.Height / 2f))
                    using (var b = new SolidBrush(Theme.AccentSoft)) g.FillPath(b, p);
                Theme.DrawGlyph(g, !c.Pinned ? Theme.GPin : over ? Theme.GUnpin : Theme.GPinned, iconSmall, pr, c.Pinned || over ? Theme.Accent : Theme.Secondary);
            }
            int lineH = textFont.Height, metaH = metaFont.Height;
            int top = cy - (lineH + metaH + (int)(2 * s)) / 2;
            var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

            string main = c.Kind == ClipKind.Files
                ? string.Join("  |  ", c.Text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Select(Path.GetFileName))
                : c.OneLine;
            TextRenderer.DrawText(g, main, c.Used ? textBold : textFont, new Rectangle(x, top, w, lineH), Theme.Label, flags);
            TextRenderer.DrawText(g, MetaSource(c), metaFont, new Rectangle(x, top + lineH + (int)(2 * s), w, metaH), Theme.Secondary, flags);

            var right = TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;
            string ago = Ago(c.Time), day = c.Pinned && ago == null ? ShortDay(c.Time) : null;
            if (ago == null && day == null)
            {
                int tfh = timeFont.Height;
                TextRenderer.DrawText(g, c.Time.ToString("HH:mm"), timeFont, new Rectangle(timeX, cy - tfh / 2, timeColW, tfh), sel ? Theme.Accent : Theme.Label, right);
            }
            else
            {
                TextRenderer.DrawText(g, c.Time.ToString("HH:mm"), timeFont, new Rectangle(timeX, top - 1, timeColW, timeFont.Height), sel ? Theme.Accent : Theme.Label, right);
                TextRenderer.DrawText(g, ago ?? day, metaFont, new Rectangle(timeX - (int)(20 * s), top + lineH + (int)(2 * s), timeColW + (int)(20 * s), metaH), ago == null ? Theme.Secondary : Theme.Accent, right);
            }
        }

        int timeColW;
        int TimeColW
        {
            get
            {
                if (timeFont == null) timeFont = Theme.Ui(10f, FontStyle.Bold);
                if (timeColW == 0) timeColW = Math.Max(TextRenderer.MeasureText("00:00", timeFont).Width, TextRenderer.MeasureText(L.T("59 хв тому", "59 min ago"), metaFont).Width);
                return timeColW;
            }
        }

        /// <summary>Left edge of the time column in a row.</summary>
        int TimeX(Rectangle row) => (int)(row.X + 4 * s + row.Width - 8 * s - 1) - (int)(10 * s) - TimeColW;

        /// <summary>Round pin button left of the time: always on pinned rows, on others under the mouse.</summary>
        Rectangle PinRect(Rectangle row)
        {
            int sz = (int)(24 * s);
            return new Rectangle(TimeX(row) - sz - (int)(2 * s), row.Y + (row.Height - sz) / 2, sz, sz);
        }

        bool OnPin(int i, Point pt) => i >= 0 && i < view.Count && PinRect(list.ItemRect(i)).Contains(pt);

        double PencilProgress()
        {
            double t = (DateTime.Now - pencilStart).TotalMilliseconds / PencilAnimMs;
            t = Math.Max(0, Math.Min(1, t));
            return 1 - (1 - t) * (1 - t) * (1 - t); // ease-out
        }

        bool OnTile(int i, Point pt) =>
            i >= 0 && i < view.Count && view[i].Kind == ClipKind.Text && tileRects.TryGetValue(i, out var rr) && rr.Contains(pt);

        void ResetPencil()
        {
            int old = pencilIndex;
            pencilIndex = -1;
            pencilHover = false;
            pencilTimer.Stop();
            if (old >= 0 && old < view.Count) list.Invalidate(list.ItemRect(old));
        }

        static Color Blend(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        Font handFont;

        /// <summary>Pencil keeps writing the word "edit" in the tile, then lifts, fades and starts again.</summary>
        void DrawWritingPencil(Graphics g, Rectangle tr)
        {
            double t = (DateTime.Now - pencilStart).TotalSeconds - PencilAnimMs / 1000.0;
            const double write = 1.5, hold = 0.8, fade = 0.4, total = write + hold + fade;
            double ph = t % total;
            double rev = Math.Min(1, ph / write);
            int alpha = ph < write + hold ? 255 : (int)(255 * (1 - (ph - write - hold) / fade));

            if (handFont == null) handFont = new Font(Theme.HandFamily, 6.5f);
            const string word = "edit";
            var ws = g.MeasureString(word, handFont, PointF.Empty, StringFormat.GenericTypographic);
            float wx = tr.X + (tr.Width - ws.Width) / 2f, wy = tr.Bottom - ws.Height - 2.5f * s;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (rev > 0 && alpha > 0)
            {
                var st = g.Save();
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.SetClip(new RectangleF(wx - 1, wy - 2, ws.Width * (float)rev + 1, ws.Height + 4), CombineMode.Intersect);
                using (var b = new SolidBrush(Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), Theme.Accent)))
                    g.DrawString(word, handFont, b, wx, wy, StringFormat.GenericTypographic);
                g.Restore(st);
            }

            // pencil tip (bottom-left of the glyph) follows the writing edge, then lifts back to the center
            double em = iconFont.SizeInPoints * 0.8 * g.DpiY / 72.0;
            float tipX = wx + ws.Width * (float)rev;
            float tipY = wy + ws.Height * 0.65f + (float)(Math.Sin(t * 2 * Math.PI * 4) * 1.2 * s) * (rev < 1 ? 1 : 0);
            float cxWrite = tipX + (float)(0.36 * em) - (tr.X + tr.Width / 2f);
            float cyWrite = tipY - (float)(0.36 * em) - (tr.Y + tr.Height / 2f);
            double lift = ph < write ? 0 : Math.Min(1, (ph - write) / 0.35);
            lift = 1 - (1 - lift) * (1 - lift);
            float dx = (float)(cxWrite * (1 - lift)), dy = (float)(cyWrite * (1 - lift) - 3 * s * lift);
            float angle = rev < 1 ? (float)(Math.Sin(t * 2 * Math.PI * 4) * 6) : 0;
            AnimGlyph(g, Theme.GEdit, tr, Theme.Accent, 1, 0.8, angle, dx, dy);
        }

        void AnimGlyph(Graphics g, string glyph, Rectangle r, Color c, double alpha, double scale, float angle, float dx = 0, float dy = 0)
        {
            if (alpha <= 0.01 || scale <= 0.05) return;
            float size = (float)(iconFont.SizeInPoints * scale);
            using (var f = new Font(Theme.IconFamily, size))
            using (var b = new SolidBrush(Color.FromArgb((int)(255 * Math.Min(1, alpha)), c)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                var st = g.Save();
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.TranslateTransform(r.X + r.Width / 2f + dx, r.Y + r.Height / 2f + dy);
                if (angle != 0) g.RotateTransform(angle);
                g.DrawString(glyph, f, b, new RectangleF(-r.Width / 2f, -r.Height / 2f, r.Width, r.Height), sf);
                g.Restore(st);
            }
        }

        void OpenEditor(Clip c)
        {
            if (editor != null && !editor.IsDisposed) editor.Close();
            tip.Hide(list);
            preview.HidePreview();
            editor = new EditorForm(c, s, (text, html) =>
            {
                // the editor already put text (+ formatting) on the clipboard; record it as a NEW entry, then close
                var nc = new Clip { Kind = ClipKind.Text, Text = text, Html = html ?? "", App = c.App, Title = c.Title, Url = c.Url, Time = DateTime.Now, Used = true };
                app.Store.Add(nc);
                HideNow();
            });
            editor.FormClosed += (o, e) =>
            {
                if (editor == o) { editor = null; if (Visible) { Native.ForceForeground(Handle); Activate(); } }
            };
            editor.Deactivate += (o, e) => BeginInvoke(new Action(() =>
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == Handle || (editor != null && !editor.IsDisposed && fg == editor.Handle)) return;
                HideNow(); // clicked somewhere else: close both, like the main window does
            }));
            // place beside the main window, where there is more room
            var wa = Screen.FromRectangle(Bounds).WorkingArea;
            int gap = (int)(8 * s);
            bool right = wa.Right - Bounds.Right >= Bounds.Left - wa.Left;
            int x = right ? Bounds.Right + gap : Bounds.Left - gap - editor.Width;
            x = Math.Max(wa.Left, Math.Min(wa.Right - editor.Width, x));
            int y = Math.Max(wa.Top, Math.Min(wa.Bottom - editor.Height, Bounds.Top + (Bounds.Height - editor.Height) / 2));
            editor.Location = new Point(x, y);
            editor.Show();
            Native.ForceForeground(editor.Handle);
        }

        static bool LooksLikeUrl(string t) =>
            t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase);

        /// <summary>A single-line web link or a file/folder path (C:\..., \\server\..., file://..., %APPDATA%\...).</summary>
        static bool IsLinkText(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length < 3 || t.Length > 2048 || t.IndexOf('\n') >= 0) return false;
            return LooksLikeUrl(t) || LooksLikePath(t);
        }

        static bool LooksLikePath(string t)
        {
            t = t.Trim().Trim('"');
            if (t.Length < 3) return false;
            if (t.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return true;
            if (t.StartsWith(@"\\") && char.IsLetterOrDigit(t[2])) return true;
            if (char.IsLetter(t[0]) && t[1] == ':' && (t[2] == '\\' || t[2] == '/')) return true;
            if (t[0] == '%' && t.IndexOf("%\\", 1, StringComparison.Ordinal) > 0) return true;
            return false;
        }

        static string KindGlyph(Clip c)
        {
            switch (c.Kind)
            {
                case ClipKind.Files: return Theme.GFolder;
                case ClipKind.Image: return Theme.GPhoto;
                default: return LooksLikeUrl(c.Text.Trim()) ? Theme.GLink : IsLinkText(c.Text) ? Theme.GFolder : Theme.GText;
            }
        }

        static Color KindColor(Clip c)
        {
            switch (c.Kind)
            {
                case ClipKind.Files: return Color.FromArgb(255, 159, 10);
                case ClipKind.Image: return Color.FromArgb(191, 90, 242);
                default: return LooksLikeUrl(c.Text.Trim()) ? Color.FromArgb(48, 176, 199) : IsLinkText(c.Text) ? Color.FromArgb(255, 159, 10) : Theme.Accent;
            }
        }

        static string MetaSource(Clip c)
        {
            if (!string.IsNullOrEmpty(c.Url)) return c.Url;
            if (c.Kind == ClipKind.Files)
            {
                string first = c.Text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                return Path.GetDirectoryName(first) ?? first;
            }
            return c.SourceText;
        }

        /// <summary>Square, center-cropped thumbnail (like an avatar), so all rows align.</summary>
        Image Thumb(Clip c, int size)
        {
            if (c.Thumb != null && c.Thumb.Width == size) return c.Thumb;
            try
            {
                string p = Path.Combine(app.Store.ImgDir, c.ImageFile);
                using (var ms = new MemoryStream(File.ReadAllBytes(p)))
                using (var img = Image.FromStream(ms))
                {
                    int side = Math.Min(img.Width, img.Height);
                    var src = new Rectangle((img.Width - side) / 2, (img.Height - side) / 2, side, side);
                    var bmp = new Bitmap(size, size);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(img, new Rectangle(0, 0, size, size), src, GraphicsUnit.Pixel);
                    }
                    c.Thumb?.Dispose();
                    c.Thumb = bmp;
                }
            }
            catch { }
            return c.Thumb;
        }
    }
}
