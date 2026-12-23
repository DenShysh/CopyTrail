using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Pasteboard
{
    /// <summary>
    /// Fully custom-painted, double-buffered list. Rows are anchored to the bottom
    /// (newest last), with a thin overlay scrollbar. Pinned rows come first and have their own
    /// area at the top, so they stay in view wherever the rest is scrolled.
    /// </summary>
    class ClipList : Control
    {
        public List<Clip> Items { get; private set; } = new List<Clip>();
        public int ItemHeight = 40;
        public int HeaderHeight = 26;
        public Action<Graphics, Rectangle, int> DrawHeader; // title above the given row

        /// <summary>A part of the control with its own rows and scroll position.</summary>
        class Pane
        {
            public int First, Count;   // rows
            public int Top, Height;    // place in the control
            public int ContentH, Scroll;
            public int MaxScroll => Math.Max(0, ContentH - Height);
        }
        readonly Pane pins = new Pane(), rest = new Pane();
        int[] tops = new int[0];  // top of each row in the coordinates of its pane's content
        public Action<Graphics, Rectangle, int, bool> DrawRow;
        public event EventHandler SelectedIndexChanged;
        public event EventHandler ItemActivated;

        int selected = -1;
        int anchor = -1;
        readonly HashSet<int> marked = new HashSet<int>(); // multi-selection (empty = just `selected`)

        public bool IsMulti => marked.Count > 1;
        public bool IsSelected(int i) => i == selected || marked.Contains(i);
        public List<int> SelectedIndices
        {
            get
            {
                var l = marked.Count > 0 ? new List<int>(marked) : new List<int>();
                if (selected >= 0 && !marked.Contains(selected)) l.Add(selected);
                l.Sort();
                return l;
            }
        }

        /// <summary>Shift+click / Shift+arrow: select the range from the anchor to i.</summary>
        public void ExtendTo(int i)
        {
            if (Items.Count == 0) return;
            i = Math.Max(0, Math.Min(Items.Count - 1, i));
            int a = anchor >= 0 ? anchor : (selected >= 0 ? selected : i);
            anchor = a;
            marked.Clear();
            for (int k = Math.Min(a, i); k <= Math.Max(a, i); k++) marked.Add(k);
            SetCurrent(i);
        }

        /// <summary>Ctrl+click: add or remove one row.</summary>
        public void Toggle(int i)
        {
            if (i < 0 || i >= Items.Count) return;
            if (marked.Count == 0 && selected >= 0) marked.Add(selected);
            if (!marked.Add(i)) marked.Remove(i);
            anchor = i;
            SetCurrent(marked.Contains(i) ? i : (marked.Count > 0 ? marked.Max() : -1));
            if (marked.Count <= 1) marked.Clear();
        }

        void SetCurrent(int v)
        {
            if (v >= 0) EnsureVisible(v);
            selected = v;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
        Pane dragging, barHover; // whose scrollbar
        int dragStartY, dragStartScroll;
        readonly int barW;

        public ClipList(float scale)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            barW = (int)(10 * scale);
        }

        /// <summary>A title goes above the pinned rows and above each day of the rest.</summary>
        bool HasHeader(int i) =>
            i == 0 || i == rest.First || (i > rest.First && Items[i].Time.Date != Items[i - 1].Time.Date);

        void RecalcLayout()
        {
            tops = new int[Items.Count];
            foreach (var p in new[] { pins, rest })
            {
                int y = 0;
                for (int i = p.First; i < p.First + p.Count; i++)
                {
                    if (HasHeader(i)) y += HeaderHeight;
                    tops[i] = y;
                    y += ItemHeight;
                }
                p.ContentH = y;
            }
            PlacePanes();
        }

        /// <summary>Pinned rows get the height they need, but leave more than half of the list to the rest.</summary>
        void PlacePanes()
        {
            int h = ClientSize.Height;
            pins.Height = Math.Min(pins.ContentH, rest.Count == 0 ? h : h * 45 / 100);
            rest.Top = pins.Height;
            rest.Height = Math.Max(0, h - rest.Top);
            SetScroll(pins, pins.Scroll);
            SetScroll(rest, rest.Scroll);
        }

        Pane PaneOf(int i) => i < rest.First ? pins : rest;
        Pane PaneAt(int y) => y < pins.Height ? pins : rest;
        static Rectangle PaneRect(Pane p, int width) => new Rectangle(0, p.Top, width, p.Height);
        public bool AnchorBottom = true;   // newest-last mode: rows hug the bottom
        int OriginY(Pane p) => p.Top + (p.ContentH < p.Height ? (AnchorBottom && p == rest ? p.Height - p.ContentH : 0) : -p.Scroll);
        public int RowWidth => ClientSize.Width - barW; // scrollbar space always reserved, so columns never shift

        /// <summary>The first <paramref name="pinned"/> items are the pinned ones.</summary>
        public void SetItems(List<Clip> items, int pinned)
        {
            Items = items;
            pins.Count = rest.First = pinned;
            rest.Count = items.Count - pinned;
            selected = -1;
            anchor = -1;
            marked.Clear();
            RecalcLayout();
            Invalidate();
        }

        public int SelectedIndex
        {
            get => selected;
            set
            {
                int v = Items.Count == 0 ? -1 : Math.Max(0, Math.Min(Items.Count - 1, value));
                if (v >= 0) EnsureVisible(v);
                anchor = v;
                bool had = marked.Count > 0;
                if (had) { marked.Clear(); Invalidate(); }
                if (v == selected) { if (had) SelectedIndexChanged?.Invoke(this, EventArgs.Empty); return; }
                selected = v;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public int VisibleRows => Math.Max(1, ClientSize.Height / Math.Max(1, ItemHeight));

        public Rectangle ItemRect(int i) =>
            i >= 0 && i < tops.Length ? new Rectangle(0, OriginY(PaneOf(i)) + tops[i], RowWidth, ItemHeight) : Rectangle.Empty;

        public int IndexFromPoint(Point p)
        {
            var pane = PaneAt(p.Y);
            if (p.X >= RowWidth || p.Y < OriginY(pane)) return -1;
            int y = p.Y - OriginY(pane);
            int lo = pane.First, hi = pane.First + pane.Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (tops[mid] <= y) { found = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return found >= 0 && y < tops[found] + ItemHeight ? found : -1;
        }

        void SetScroll(Pane p, int v)
        {
            p.Scroll = Math.Max(0, Math.Min(p.MaxScroll, v));
            Invalidate();
        }

        void EnsureVisible(int i)
        {
            var r = ItemRect(i);
            var p = PaneOf(i);
            if (r.Top < p.Top) SetScroll(p, p.Scroll + r.Top - p.Top);
            else if (r.Bottom > p.Top + p.Height) SetScroll(p, p.Scroll + r.Bottom - p.Top - p.Height);
        }

        // ---------- scrollbar geometry ----------
        Rectangle ThumbRect(Pane p)
        {
            int h = p.Height;
            int th = Math.Max(barW * 3, (int)((long)h * h / Math.Max(1, p.ContentH)));
            int y = p.MaxScroll == 0 ? 0 : (int)((long)(h - th) * p.Scroll / p.MaxScroll);
            return new Rectangle(ClientSize.Width - barW, p.Top + y, barW, th);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
            foreach (var p in new[] { pins, rest })
            {
                var area = PaneRect(p, RowWidth);
                for (int i = p.First; i < p.First + p.Count; i++)
                {
                    var r = ItemRect(i);
                    if (r.Bottom < area.Top || r.Top - HeaderHeight > area.Bottom) continue;
                    if (HasHeader(i) && DrawHeader != null)
                    {
                        var hr = new Rectangle(0, r.Top - HeaderHeight, RowWidth, HeaderHeight);
                        if (hr.IntersectsWith(e.ClipRectangle))
                        {
                            var hs = g.Save();
                            g.SetClip(Rectangle.Intersect(hr, area));
                            DrawHeader(g, hr, i);
                            g.Restore(hs);
                        }
                    }
                    if (DrawRow == null || !Rectangle.Intersect(r, area).IntersectsWith(e.ClipRectangle)) continue;
                    var state = g.Save();
                    g.SetClip(Rectangle.Intersect(r, area));
                    DrawRow(g, r, i, IsSelected(i));
                    g.Restore(state);
                }
                if (p.MaxScroll > 0) DrawBar(g, p);
            }
            if (pins.Count > 0 && rest.Count > 0)
                using (var pen = new Pen(Theme.Rim)) g.DrawLine(pen, 0, rest.Top - 1, ClientSize.Width, rest.Top - 1);
        }

        void DrawBar(Graphics g, Pane p)
        {
            bool active = barHover == p || dragging == p;
            var t = ThumbRect(p);
            t.Inflate(-(barW / 2 - (active ? 3 : 2)), -2);
            t.X = ClientSize.Width - barW / 2 - t.Width / 2 - 1;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(t, t.Width / 2f))
            using (var b = new SolidBrush(Color.FromArgb(active ? 150 : 90, 60, 70, 90)))
                g.FillPath(b, path);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PlacePanes();
            if (selected >= 0) EnsureVisible(selected);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            var p = PaneAt(e.Y);
            if (p.MaxScroll == 0) p = rest;
            SetScroll(p, p.Scroll - e.Delta * ItemHeight * 3 / 120);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            var p = PaneAt(e.Y);
            if (p.MaxScroll > 0 && e.X >= ClientSize.Width - barW && e.Button == MouseButtons.Left)
            {
                var t = ThumbRect(p);
                if (!t.Contains(e.Location))
                {
                    // jump: center the thumb on the click
                    SetScroll(p, (int)((long)(e.Y - p.Top - t.Height / 2) * p.MaxScroll / Math.Max(1, p.Height - t.Height)));
                }
                dragging = p; dragStartY = e.Y; dragStartScroll = p.Scroll;
                Capture = true;
                return;
            }
            int i = IndexFromPoint(e.Location);
            if (i >= 0 && e.Button == MouseButtons.Left)
            {
                if ((ModifierKeys & Keys.Shift) != 0) ExtendTo(i);
                else if ((ModifierKeys & Keys.Control) != 0) Toggle(i);
                else SelectedIndex = i;
            }
            else if (i >= 0 && !IsSelected(i)) SelectedIndex = i;
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging != null)
            {
                int track = dragging.Height - ThumbRect(dragging).Height;
                if (track > 0) SetScroll(dragging, dragStartScroll + (int)((long)(e.Y - dragStartY) * dragging.MaxScroll / track));
                return;
            }
            var bh = e.X >= ClientSize.Width - barW ? PaneAt(e.Y) : null;
            if (bh != barHover) { barHover = bh; Invalidate(new Rectangle(ClientSize.Width - barW, 0, barW, ClientSize.Height)); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging != null) { dragging = null; Capture = false; Invalidate(); return; }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (barHover != null) { barHover = null; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && IndexFromPoint(e.Location) >= 0) ItemActivated?.Invoke(this, EventArgs.Empty);
            base.OnMouseDoubleClick(e);
        }
    }
}
