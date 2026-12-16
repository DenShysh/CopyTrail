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
    /// (newest last), with a thin overlay scrollbar.
    /// </summary>
    class ClipList : Control
    {
        public List<Clip> Items { get; private set; } = new List<Clip>();
        public int ItemHeight = 40;
        public int HeaderHeight = 26;
        public Action<Graphics, Rectangle, DateTime> DrawHeader;
        int[] tops = new int[0];  // top of each row in content coordinates
        int contentH;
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
        int scroll;            // pixels scrolled from the top of the content
        bool dragging; int dragStartY, dragStartScroll;
        bool barHover;
        readonly int barW;

        public ClipList(float scale)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            barW = (int)(10 * scale);
        }

        int ContentH => contentH;

        static bool NewDay(List<Clip> items, int i) => i == 0 || items[i].Time.Date != items[i - 1].Time.Date;

        void RecalcLayout()
        {
            tops = new int[Items.Count];
            int y = 0;
            for (int i = 0; i < Items.Count; i++)
            {
                if (NewDay(Items, i)) y += HeaderHeight;
                tops[i] = y;
                y += ItemHeight;
            }
            contentH = y;
        }
        int MaxScroll => Math.Max(0, ContentH - ClientSize.Height);
        public bool AnchorBottom = true;   // newest-last mode: rows hug the bottom
        int OriginY => ContentH < ClientSize.Height ? (AnchorBottom ? ClientSize.Height - ContentH : 0) : -scroll;
        bool HasBar => MaxScroll > 0;
        public int RowWidth => ClientSize.Width - barW; // scrollbar space always reserved, so columns never shift

        public void SetItems(List<Clip> items)
        {
            Items = items;
            selected = -1;
            anchor = -1;
            marked.Clear();
            RecalcLayout();
            SetScroll(scroll);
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
            i >= 0 && i < tops.Length ? new Rectangle(0, OriginY + tops[i], RowWidth, ItemHeight) : Rectangle.Empty;

        public int IndexFromPoint(Point p)
        {
            if (p.X >= RowWidth || p.Y < OriginY) return -1;
            int y = p.Y - OriginY;
            int lo = 0, hi = tops.Length - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (tops[mid] <= y) { found = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return found >= 0 && y < tops[found] + ItemHeight ? found : -1;
        }

        void SetScroll(int v)
        {
            scroll = Math.Max(0, Math.Min(MaxScroll, v));
            Invalidate();
        }

        void EnsureVisible(int i)
        {
            var r = ItemRect(i);
            if (r.Top < 0) SetScroll(scroll + r.Top);
            else if (r.Bottom > ClientSize.Height) SetScroll(scroll + r.Bottom - ClientSize.Height);
        }

        // ---------- scrollbar geometry ----------
        Rectangle ThumbRect()
        {
            int h = ClientSize.Height;
            int th = Math.Max(barW * 3, (int)((long)h * h / Math.Max(1, ContentH)));
            int y = MaxScroll == 0 ? 0 : (int)((long)(h - th) * scroll / MaxScroll);
            return new Rectangle(ClientSize.Width - barW, y, barW, th);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
            if (Items.Count > 0 && DrawRow != null)
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    var r = ItemRect(i);
                    if (r.Bottom < 0 || r.Top - HeaderHeight > ClientSize.Height) continue;
                    if (NewDay(Items, i) && DrawHeader != null)
                    {
                        var hr = new Rectangle(0, r.Top - HeaderHeight, RowWidth, HeaderHeight);
                        if (hr.IntersectsWith(e.ClipRectangle))
                        {
                            var hs = g.Save();
                            g.SetClip(hr);
                            DrawHeader(g, hr, Items[i].Time.Date);
                            g.Restore(hs);
                        }
                    }
                    if (!r.IntersectsWith(e.ClipRectangle)) continue;
                    var state = g.Save();
                    g.SetClip(r);
                    DrawRow(g, r, i, IsSelected(i));
                    g.Restore(state);
                }
            }
            if (HasBar)
            {
                var t = ThumbRect();
                t.Inflate(-(barW / 2 - (barHover || dragging ? 3 : 2)), -2);
                t.X = ClientSize.Width - barW / 2 - t.Width / 2 - 1;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Theme.Round(t, t.Width / 2f))
                using (var b = new SolidBrush(Color.FromArgb(barHover || dragging ? 150 : 90, 60, 70, 90)))
                    g.FillPath(b, path);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            SetScroll(scroll);
            if (selected >= 0) EnsureVisible(selected);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            SetScroll(scroll - e.Delta * ItemHeight * 3 / 120);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (HasBar && e.X >= ClientSize.Width - barW && e.Button == MouseButtons.Left)
            {
                var t = ThumbRect();
                if (!t.Contains(e.Location))
                {
                    // jump: center the thumb on the click
                    int h = ClientSize.Height;
                    SetScroll((int)((long)(e.Y - t.Height / 2) * MaxScroll / Math.Max(1, h - t.Height)));
                }
                dragging = true; dragStartY = e.Y; dragStartScroll = scroll;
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
            if (dragging)
            {
                int track = ClientSize.Height - ThumbRect().Height;
                if (track > 0) SetScroll(dragStartScroll + (int)((long)(e.Y - dragStartY) * MaxScroll / track));
                return;
            }
            bool bh = HasBar && e.X >= ClientSize.Width - barW;
            if (bh != barHover) { barHover = bh; Invalidate(new Rectangle(ClientSize.Width - barW, 0, barW, ClientSize.Height)); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging) { dragging = false; Capture = false; Invalidate(); return; }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (barHover) { barHover = false; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && IndexFromPoint(e.Location) >= 0) ItemActivated?.Invoke(this, EventArgs.Empty);
            base.OnMouseDoubleClick(e);
        }
    }
}
