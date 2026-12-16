using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Pasteboard
{
    /// <summary>
    /// Rich editor for one history item, styled like the main window. Shows the item's HTML
    /// (headings, links, lists) and lets you edit it. Ctrl+C copies the selection (or everything)
    /// with formatting, as a new history entry.
    /// </summary>
    class EditorForm : Form, IMessageFilter
    {
        readonly WebBrowser web;
        readonly Panel header, card, bottom;
        readonly GlassButton copyBtn;
        readonly Action<string, string> onCopy; // (plain text, CF_HTML or "")
        readonly float s;
        readonly Font titleFont, hintFont, iconSmall;
        readonly bool hadFormatting;
        bool closeHover;
        readonly Timer scrollPoll = new Timer { Interval = 80 };
        int scrollTop, scrollHeight = 1, clientHeight = 1;
        bool barDrag; int barGrab;
        int Edge => (int)(6 * s);

        public EditorForm(Clip clip, float scale, Action<string, string> onCopy)
        {
            this.onCopy = onCopy;
            s = scale;
            hadFormatting = !string.IsNullOrEmpty(clip.Html);
            Text = L.T("Редагування — Pasteboard", "Edit — Pasteboard");
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = Theme.Surface;
            Padding = new Padding(Edge);
            MinimumSize = new Size((int)(500 * s), (int)(220 * s));
            Size = new Size((int)(560 * s), (int)(480 * s));
            titleFont = Theme.Ui(10.5f, FontStyle.Bold);
            hintFont = Theme.Ui(8.25f);
            iconSmall = Theme.Icon(9f);

            // ---------- header ----------
            header = new Buffered { Dock = DockStyle.Top, Height = (int)(40 * s), BackColor = Theme.Surface };
            header.Paint += PaintHeader;
            header.MouseMove += (o, e) =>
            {
                bool h = CloseRect().Contains(e.Location);
                if (h != closeHover) { closeHover = h; header.Invalidate(); }
                header.Cursor = h ? Cursors.Hand : Cursors.Default;
            };
            header.MouseLeave += (o, e) => { if (closeHover) { closeHover = false; header.Invalidate(); } };
            header.MouseDown += (o, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (CloseRect().Contains(e.Location)) { Close(); return; }
                Native.ReleaseCapture();
                Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
            };

            // ---------- text tools (right side of the header) ----------
            var tools = new[]
            {
                new ToolPill(s, L.T("Розкладка", "Layout"), L.T("Виправити розкладку (латиниця ↔ кирилиця): Ghbdsn → Привіт  (Ctrl+Shift+X)", "Fix keyboard layout (Latin ↔ Cyrillic): Ghbdsn → Привіт  (Ctrl+Shift+X)") +
                    (Maps.TargetName != "" ? L.T("\nКирилиця за розкладкою Windows: ", "\nCyrillic from Windows layout: ") + Maps.TargetName : ""), () => Transform("layout"), "\uE765"),
                new ToolPill(s, "АБВ", L.T("ВЕЛИКІ ЛІТЕРИ  (Ctrl+Shift+U)", "UPPERCASE  (Ctrl+Shift+U)"), () => Transform("upper")),
                new ToolPill(s, "абв", L.T("малі літери  (Ctrl+Shift+L)", "lowercase  (Ctrl+Shift+L)"), () => Transform("lower")),
                new ToolPill(s, "Абв", L.T("Як у реченні  (Ctrl+Shift+S)", "Sentence case  (Ctrl+Shift+S)"), () => Transform("sentence")),
            };
            foreach (var t in tools) header.Controls.Add(t);
            header.Resize += (o, e) =>
            {
                int x = CloseRect().Left - (int)(8 * s);
                for (int i = tools.Length - 1; i >= 0; i--)
                {
                    x -= tools[i].Width;
                    tools[i].Location = new Point(x, (header.Height - tools[i].Height) / 2);
                    x -= (int)(4 * s);
                }
            };

            // ---------- rich content inside a white glass card ----------
            card = new Buffered { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            card.Padding = new Padding((int)(10 * s), (int)(8 * s), (int)(18 * s), (int)(8 * s));
            card.Paint += PaintCard;
            card.MouseDown += (o, e) =>
            {
                if (e.Button != MouseButtons.Left || !InBar(e.Location)) return;
                barDrag = true;
                var t = ThumbRect();
                barGrab = t.Contains(e.Location) ? e.Y - t.Y : t.Height / 2;
                DragTo(e.Y);
            };
            card.MouseMove += (o, e) => { if (barDrag) DragTo(e.Y); else card.Cursor = InBar(e.Location) ? Cursors.Hand : Cursors.Default; };
            card.MouseUp += (o, e) => { barDrag = false; card.Invalidate(); };
            card.MouseWheel += (o, e) => SetScrollTop(scrollTop - e.Delta);
            scrollPoll.Tick += (o, e) => PollScroll();
            web = new WebBrowser
            {
                Dock = DockStyle.Fill,
                AllowWebBrowserDrop = false,
                IsWebBrowserContextMenuEnabled = true,
                ScriptErrorsSuppressed = true,
                WebBrowserShortcutsEnabled = true,
            };
            bool loaded = false;
            web.Navigating += (o, e) => { if (loaded) e.Cancel = true; }; // never leave the page (links don't open)
            web.NewWindow += (o, e) => e.Cancel = true;
            web.DocumentCompleted += (o, e) =>
            {
                loaded = true;
                try { web.Document.Body.SetAttribute("contentEditable", "true"); web.Document.Body.Focus(); } catch { }
            };
            web.DocumentText = BuildPage(clip);
            card.Controls.Add(web);

            // ---------- bottom: hint + pill button ----------
            bottom = new Buffered { Dock = DockStyle.Bottom, Height = (int)(52 * s), BackColor = Theme.Surface };
            bottom.Paint += (o, e) =>
            {
                var r = new Rectangle((int)(6 * s), 0, bottom.Width - copyBtn.Width - (int)(20 * s), bottom.Height);
                TextRenderer.DrawText(e.Graphics, status ?? L.T("Ctrl+C — копіювати виділене або весь текст  ·  Esc — закрити", "Ctrl+C — copy selection or all text  ·  Esc — close"), hintFont, r, status != null ? Theme.Danger : Theme.Secondary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            };
            copyBtn = new GlassButton(s, Theme.GCopy) { Text = L.T("Копіювати", "Copy"), Size = new Size((int)(128 * s), (int)(34 * s)) };
            copyBtn.Click += (o, e) => DoCopy();
            bottom.Controls.Add(copyBtn);
            bottom.Resize += (o, e) => copyBtn.Location = new Point(bottom.Width - copyBtn.Width - (int)(4 * s), (bottom.Height - copyBtn.Height) / 2);

            Controls.Add(card);
            Controls.Add(header);
            Controls.Add(bottom);

            // the browser swallows keys, so catch Ctrl+C / Esc before it does
            Application.AddMessageFilter(this);
            scrollPoll.Start();
            FormClosed += (o, e) => { Application.RemoveMessageFilter(this); scrollPoll.Stop(); };
        }

        // ---------- page ----------
        static string BuildPage(Clip clip)
        {
            string body = !string.IsNullOrEmpty(clip.Html) ? FixLists(Sanitize(Fragment(clip.Html))) : null;
            if (string.IsNullOrWhiteSpace(body))
                body = "<div style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(clip.Text) + "</div>";
            return "<!DOCTYPE html><html><head><meta http-equiv=\"X-UA-Compatible\" content=\"IE=edge\"><meta charset=\"utf-8\">" +
                   "<style>" +
                   "html{-ms-overflow-style:none;}"  /* native bar hidden; thin custom one is drawn outside the text */ +
                   "body{margin:6px 8px;font-family:'" + Theme.UiFamily + "','Segoe UI',sans-serif;font-size:14px;line-height:1.45;color:#1c1c1e;background:#fff;word-wrap:break-word;}" +
                   "a{color:#0a84ff;}h1{font-size:22px;}h2{font-size:19px;}h3{font-size:16px;}h1,h2,h3,h4{margin:.6em 0 .3em;font-weight:600;}" +
                   "p{margin:.35em 0;}ul,ol{margin:.3em 0;padding-left:1.6em !important;}ul{list-style-type:disc;}ol{list-style-type:decimal;}li{display:list-item !important;margin:.1em 0;}" +
                   "table{border-collapse:collapse;}td,th{border:1px solid #d6deea;padding:3px 6px;}" +
                   "::selection{background:#cfe3ff;}" +
                   // Word list paragraphs use a negative text-indent and rely on a margin from Word's own stylesheet (which we drop);
                   // without it the bullet slides off the left edge
                   "p[class^='MsoListParagraph'],p[style*='mso-list']{margin-left:22pt !important;text-indent:-11pt !important;}" +
                   "p[style*='level2']{margin-left:48pt !important;}p[style*='level3']{margin-left:72pt !important;}" +
                   "</style><script>" + SysMapJs() + Script + "</script></head><body>" + body + "</body></html>";
        }

        /// <summary>Text tools: keyboard-layout fix (EN↔UA) and case changes, applied to the selection (or everything) in place, keeping formatting.</summary>
        const string Script = @"var PB_EN = ""qwertyuiop[]asdfghjkl;'zxcvbnm,./`QWERTYUIOP{}ASDFGHJKL:\""ZXCVBNM<>?~@#$^&\\|"";
var PB_UA = ""йцукенгшщзхїфівапролджєячсмитьбю.'ЙЦУКЕНГШЩЗХЇФІВАПРОЛДЖЄЯЧСМИТЬБЮ,₴\""№;:?ґҐ"";
var PB_L2C = {}, PB_C2L = {};
(function () {
  for (var i = 0; i < PB_EN.length; i++) { PB_L2C[PB_EN.charAt(i)] = PB_UA.charAt(i); PB_C2L[PB_UA.charAt(i)] = PB_EN.charAt(i); }
  // Russian-only letters typed on the same keys
  var ru = ""ыъэёЫЪЭЁ"", en = ""s]'`S}\""~"";
  for (var j = 0; j < ru.length; j++) PB_C2L[ru.charAt(j)] = en.charAt(j);
  // layouts installed in Windows (any Cyrillic language) take priority over the built-in EN/UA table
  if (typeof PB_SYS !== 'undefined' && PB_SYS.l.length) {
    PB_L2C = {};
    for (var a = 0; a < PB_SYS.l.length; a++) PB_L2C[PB_SYS.l.charAt(a)] = PB_SYS.c.charAt(a);
    for (var b = 0; b < PB_SYS.bc.length; b++) PB_C2L[PB_SYS.bc.charAt(b)] = PB_SYS.bl.charAt(b);
  }
})();

function pbRange() {
  var sel = window.getSelection();
  if (sel.rangeCount && !sel.isCollapsed) return { r: sel.getRangeAt(0), all: false };
  var r = document.createRange(); r.selectNodeContents(document.body); return { r: r, all: true };
}

function pbNodes(range) {
  var out = [], w = document.createTreeWalker(document.body, 4 /*SHOW_TEXT*/, null, false);
  while (w.nextNode()) {
    var n = w.currentNode, nr = document.createRange(); nr.selectNodeContents(n);
    // START_TO_END: this.end vs nr.start; END_TO_START: this.start vs nr.end
    if (range.compareBoundaryPoints(1, nr) > 0 && range.compareBoundaryPoints(3, nr) < 0) out.push(n);
  }
  return out;
}

function pbTransform(mode) {
  var sr = pbRange(), range = sr.r, nodes = pbNodes(range);
  if (!nodes.length) return;
  var parts = [], i, n, s, e;
  for (i = 0; i < nodes.length; i++) {
    n = nodes[i];
    s = (n === range.startContainer) ? range.startOffset : 0;
    e = (n === range.endContainer) ? range.endOffset : n.nodeValue.length;
    parts.push({ n: n, s: s, e: e });
  }
  // layout direction: decided by which alphabet dominates the selection
  var toCyr = true;
  if (mode === 'layout') {
    var lat = 0, cyr = 0, all = '';
    for (i = 0; i < parts.length; i++) all += parts[i].n.nodeValue.substring(parts[i].s, parts[i].e);
    for (i = 0; i < all.length; i++) { var c = all.charAt(i); if (/[a-zA-Z]/.test(c)) lat++; else if (/[Ѐ-ӿ]/.test(c)) cyr++; }
    toCyr = lat >= cyr;
  }
  var capNext = true; // for sentence case, carried across text nodes
  if (mode === 'sentence' && !sr.all) {
    // look at what precedes the selection
    var before = document.createRange(); before.setStart(document.body, 0); before.setEnd(range.startContainer, range.startOffset);
    var prev = before.toString().replace(/\s+$/, '');
    capNext = prev.length === 0 || /[.!?…]$/.test(prev);
  }
  for (i = 0; i < parts.length; i++) {
    var p = parts[i], v = p.n.nodeValue, mid = v.substring(p.s, p.e), res = '';
    if (mode === 'upper') res = mid.toUpperCase();
    else if (mode === 'lower') res = mid.toLowerCase();
    else if (mode === 'sentence') {
      var low = mid.toLowerCase();
      for (var k = 0; k < low.length; k++) {
        var ch = low.charAt(k);
        if (capNext && /[A-Za-zÀ-ɏЀ-ӿ]/.test(ch)) { res += ch.toUpperCase(); capNext = false; }
        else { res += ch; if (/[.!?…]/.test(ch)) capNext = true; }
      }
      // a paragraph break also starts a sentence
      if (i + 1 < parts.length && pbBlockBetween(p.n, parts[i + 1].n)) capNext = true;
    }
    else if (mode === 'layout') {
      var map = toCyr ? PB_L2C : PB_C2L;
      for (var m = 0; m < mid.length; m++) { var c2 = mid.charAt(m); res += map.hasOwnProperty(c2) ? map[c2] : c2; }
    }
    p.n.nodeValue = v.substring(0, p.s) + res + v.substring(p.e);
    p.e = p.s + res.length;
  }
  // keep the same text selected
  if (!sr.all) {
    var nr2 = document.createRange();
    nr2.setStart(parts[0].n, parts[0].s);
    nr2.setEnd(parts[parts.length - 1].n, parts[parts.length - 1].e);
    var sel = window.getSelection(); sel.removeAllRanges(); sel.addRange(nr2);
  }
}

function pbBlockBetween(a, b) {
  var r = document.createRange(); r.setStartAfter(a); r.setEndBefore(b);
  var f = r.cloneContents(); return !!(f.querySelector && f.querySelector('p,div,li,br,h1,h2,h3,h4,h5,h6,tr'));
}

function pbRun(mode) {
  try { pbTransform(mode); return 'ok'; } catch (e) { return 'ERR ' + (e && e.message ? e.message : e); }
}
";

        static KeyboardMaps.Result maps;
        static KeyboardMaps.Result Maps => maps ?? (maps = KeyboardMaps.Get());

        static string SysMapJs()
        {
            var m = Maps;
            if (m.Latin.Length == 0) return "";
            return "var PB_SYS={l:" + KeyboardMaps.Js(m.Latin) + ",c:" + KeyboardMaps.Js(m.Cyrillic) +
                   ",bc:" + KeyboardMaps.Js(m.BackCyr) + ",bl:" + KeyboardMaps.Js(m.BackLatin) + "};";
        }

        void Transform(string mode)
        {
            string r;
            try { r = web.Document?.InvokeScript("pbRun", new object[] { mode }) as string; web.Document?.Body?.Focus(); }
            catch (Exception ex) { r = "ERR " + ex.Message; }
            if (r != "ok") ShowStatus(r == null ? L.T("Інструменти тексту не завантажились у редакторі", "Text tools failed to load in the editor") : r);
        }

        string status;
        readonly Timer statusTimer = new Timer { Interval = 6000 };

        void ShowStatus(string text)
        {
            status = text;
            bottom.Invalidate();
            statusTimer.Stop();
            statusTimer.Tick -= StatusTick; statusTimer.Tick += StatusTick;
            statusTimer.Start();
        }

        void StatusTick(object o, EventArgs e) { statusTimer.Stop(); status = null; bottom.Invalidate(); }

        /// <summary>The copied part of a CF_HTML block (between the fragment markers).</summary>
        internal static string Fragment(string cfHtml)
        {
            int a = cfHtml.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
            int b = cfHtml.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
            if (a >= 0 && b > a) return cfHtml.Substring(a + 20, b - a - 20);
            var m = Regex.Match(cfHtml, "<body[^>]*>(.*)</body>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            int h = cfHtml.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
            return h >= 0 ? cfHtml.Substring(h) : cfHtml;
        }

        /// <summary>
        /// Word/Outlook draw bullets as a "·" in the Symbol font (or "§" in Wingdings) inside
        /// mso-list:Ignore spans; the browser has no such mapping and shows a blank. Replace them
        /// with real Unicode bullets. Also drop Word's conditional-comment wrappers.
        /// </summary>
        static string FixLists(string html)
        {
            const RegexOptions o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
            html = Regex.Replace(html, @"<!\[if !supportLists\]>|<!\[endif\]>", "", o);
            html = Regex.Replace(html, @"font-family:\s*(""?)Symbol\1\s*;?", "", o);
            html = Regex.Replace(html, @"font-family:\s*(""?)Wingdings\1\s*;?", "", o);
            // bullet characters inside the ignored list-marker span
            html = Regex.Replace(html, @"(mso-list:\s*Ignore[^>]*>)\s*(·|&middot;|&#183;|\u00B7|\uF0B7)", "$1•", o);
            html = Regex.Replace(html, @"(mso-list:\s*Ignore[^>]*>)\s*(§|&sect;|\uF0A7)", "$1▪", o);
            html = html.Replace("\uF0B7", "•").Replace("\uF0A7", "▪");
            // Word pads the marker with a run of &nbsp; (imitating its tab stop): keep a single space
            html = Regex.Replace(html, @"(mso-list:\s*Ignore[^>]*>[^<]*)<span[^>]*>(?:&nbsp;|\s)*</span>", "$1&nbsp;", o);
            // fallback: a Word list paragraph that carries no visible marker gets a bullet
            html = Regex.Replace(html, @"(<p\b[^>]*mso-list:\s*l\d+\s+level\d+[^>]*>)(?!(?:(?!</p>).)*mso-list:\s*Ignore)", "$1•&nbsp;&nbsp;", o);
            return html;
        }

        /// <summary>No scripts, frames, plugins or remote loads in the viewer (privacy + safety).</summary>
        static string Sanitize(string html)
        {
            const RegexOptions o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
            html = Regex.Replace(html, @"<(script|iframe|object|embed|frame|frameset|meta|link|base|form)\b.*?(</\1\s*>|/?>)", "", o);
            html = Regex.Replace(html, @"<img\b[^>]*>", "", o);
            html = Regex.Replace(html, @"\son\w+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", "", o);
            html = Regex.Replace(html, @"(href|src)\s*=\s*([""'])\s*(javascript|vbscript|data):[^""']*\2", "$1=\"#\"", o);
            html = Regex.Replace(html, @"url\s*\([^)]*\)", "none", o); // css background images
            return html;
        }

        // ---------- thin custom scrollbar ----------
        dynamic Root()
        {
            try { dynamic dom = web.Document?.DomDocument; return dom?.documentElement; } catch { return null; }
        }

        void PollScroll()
        {
            try
            {
                dynamic de = Root();
                if (de == null) return;
                int t = (int)de.scrollTop, h = (int)de.scrollHeight, c = (int)de.clientHeight;
                if (t != scrollTop || h != scrollHeight || c != clientHeight)
                {
                    scrollTop = t; scrollHeight = Math.Max(1, h); clientHeight = Math.Max(1, c);
                    card.Invalidate(new Rectangle(card.Width - (int)(20 * s), 0, (int)(20 * s), card.Height));
                }
            }
            catch { }
        }

        void SetScrollTop(int v)
        {
            try { dynamic de = Root(); if (de != null) de.scrollTop = Math.Max(0, v); } catch { }
            PollScroll();
        }

        bool HasBar => scrollHeight > clientHeight + 1;

        Rectangle ThumbRect()
        {
            var r = CardRect();
            int trackTop = r.Y + (int)(10 * s), trackH = r.Height - (int)(20 * s);
            int th = Math.Max((int)(24 * s), (int)((long)trackH * clientHeight / scrollHeight));
            int max = Math.Max(1, scrollHeight - clientHeight);
            int y = trackTop + (int)((long)(trackH - th) * Math.Min(max, Math.Max(0, scrollTop)) / max);
            return new Rectangle(r.Right - (int)(14 * s), y, (int)(12 * s), th);
        }

        bool InBar(Point p)
        {
            var r = CardRect();
            return HasBar && p.X >= r.Right - (int)(16 * s) && p.Y >= r.Y && p.Y <= r.Bottom;
        }

        void DragTo(int mouseY)
        {
            var r = CardRect();
            var t = ThumbRect();
            int trackTop = r.Y + (int)(10 * s), trackH = r.Height - (int)(20 * s);
            if (trackH - t.Height <= 0) return;
            double f = (double)(mouseY - barGrab - trackTop) / (trackH - t.Height);
            SetScrollTop((int)(Math.Max(0, Math.Min(1, f)) * (scrollHeight - clientHeight)));
        }

        void PaintCard(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = CardRect();
            Theme.GlassCard(g, r, 12 * s, Theme.Card, Theme.Rim, true);
            if (!HasBar) return;
            var tr = ThumbRect();
            var bar = new RectangleF(r.Right - 9 * s, tr.Y, (barDrag ? 5 : 4) * s, tr.Height);
            using (var p = Theme.Round(bar, 2 * s))
            using (var b = new SolidBrush(Color.FromArgb(barDrag ? 150 : 90, 60, 70, 90)))
                g.FillPath(b, p);
        }

        // ---------- keys ----------
        public bool PreFilterMessage(ref Message m)
        {
            const int WM_KEYDOWN = 0x100;
            if (m.Msg != WM_KEYDOWN || ActiveForm != this) return false;
            Keys k = (Keys)(int)m.WParam & Keys.KeyCode;
            Keys mods = ModifierKeys;
            if (k == Keys.Escape && mods == Keys.None) { Close(); return true; }
            if ((k == Keys.C || k == Keys.Insert) && mods == Keys.Control) { DoCopy(); return true; }
            if (mods == (Keys.Control | Keys.Shift))
            {
                string mode = k == Keys.X ? "layout" : k == Keys.U ? "upper" : k == Keys.L ? "lower" : k == Keys.S ? "sentence" : null;
                if (mode != null) { Transform(mode); return true; }
            }
            return false;
        }

        void DoCopy()
        {
            try
            {
                var doc = web.Document;
                if (doc == null) return;
                dynamic dom = doc.DomDocument;
                string selected = "";
                try { selected = (string)dom.parentWindow.getSelection().toString(); } catch { }
                if (string.IsNullOrEmpty(selected)) doc.ExecCommand("SelectAll", false, null);
                doc.ExecCommand("Copy", false, null);

                // the browser put text + HTML on the clipboard; read them back
                IDataObject d = Clipboard.GetDataObject();
                string text = d?.GetData(DataFormats.UnicodeText) as string ?? "";
                string html = hadFormatting ? PasteboardApp.ReadHtml(d) : "";
                if (string.IsNullOrEmpty(text)) return;
                onCopy(text, html);
            }
            catch { }
        }

        class Buffered : Panel
        {
            public Buffered() { DoubleBuffered = true; ResizeRedraw = true; }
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

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        Rectangle CloseRect()
        {
            int sz = (int)(20 * s);
            return new Rectangle(header.Width - sz, 0, sz, sz);
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int x = (int)(8 * s), tile = (int)(24 * s);
            var tr = new Rectangle(x, (header.Height - tile) / 2, tile, tile);
            using (var path = Theme.Round(tr, 7 * s))
            using (var br = new LinearGradientBrush(tr, Color.FromArgb(64, 156, 255), Color.FromArgb(10, 110, 240), 90f))
                g.FillPath(br, path);
            Theme.DrawGlyph(g, Theme.GEdit, iconSmall, tr, Color.White);
            x = tr.Right + (int)(8 * s);
            var ts = TextRenderer.MeasureText(L.T("Редагування", "Edit"), titleFont);
            TextRenderer.DrawText(g, L.T("Редагування", "Edit"), titleFont, new Point(x, (header.Height - ts.Height) / 2), Theme.Label);

            var cr = CloseRect();
            if (closeHover)
                using (var p = Theme.Round(cr, cr.Height / 2f))
                using (var b = new SolidBrush(Color.FromArgb(225, 230, 240))) g.FillPath(b, p);
            Theme.DrawGlyph(g, Theme.GClose, iconSmall, cr, closeHover ? Theme.Label : Theme.Secondary);
        }

        Rectangle CardRect() => new Rectangle((int)(4 * s), (int)(2 * s), card.Width - (int)(8 * s) - 1, card.Height - (int)(4 * s) - 1);
    }

    /// <summary>Small soft pill used for the editor's text tools.</summary>
    class ToolPill : Control
    {
        readonly ToolTip tip = new ToolTip();
        readonly string glyph;
        readonly Font glyphFont;
        readonly int glyphW;
        bool hover, down;

        public ToolPill(float s, string text, string hint, Action click, string glyph = null)
        {
            this.glyph = glyph;
            glyphFont = Theme.Icon(10f);
            glyphW = glyph == null ? 0 : (int)(20 * s);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Text = text;
            Font = Theme.Ui(8.5f, FontStyle.Bold);
            BackColor = Theme.Surface;
            Cursor = Cursors.Hand;
            Size = new Size(TextRenderer.MeasureText(text, Font).Width + (int)(16 * s) + glyphW, (int)(24 * s));
            tip.SetToolTip(this, hint);
            Click += (o, e) => click();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill = down ? Color.FromArgb(185, 212, 255) : hover ? Color.FromArgb(205, 225, 255) : Theme.AccentSoft;
            using (var p = Theme.Round(r, r.Height / 2f))
            using (var b = new SolidBrush(fill)) g.FillPath(b, p);
            var tr = ClientRectangle;
            if (glyph != null)
            {
                Theme.DrawGlyph(g, glyph, glyphFont, new Rectangle(Height / 3, 0, glyphW, Height), Theme.Accent);
                tr = new Rectangle(glyphW + Height / 6, 0, Width - glyphW - Height / 6, Height);
            }
            TextRenderer.DrawText(g, Text, Font, tr, Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Pill-shaped accent button with a glyph, glass highlight, hover and press states.</summary>
    class GlassButton : Control
    {
        readonly float s;
        readonly string glyph;
        readonly Font iconFont;
        bool hover, down;

        public GlassButton(float scale, string glyph)
        {
            s = scale;
            this.glyph = glyph;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.Selectable, false);
            Font = Theme.Ui(9.5f, FontStyle.Bold);
            iconFont = Theme.Icon(10f);
            Cursor = Cursors.Hand;
            BackColor = Theme.Surface;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            float rad = r.Height / 2f;

            // soft shadow
            var sr = r; sr.Offset(0, 1.5f);
            using (var sp = Theme.Round(sr, rad))
            using (var sb = new SolidBrush(Color.FromArgb(40, 10, 80, 200))) g.FillPath(sb, sp);

            Color top = down ? Color.FromArgb(20, 115, 235) : hover ? Color.FromArgb(70, 160, 255) : Color.FromArgb(48, 148, 255);
            Color bot = down ? Color.FromArgb(5, 95, 215) : hover ? Color.FromArgb(20, 125, 250) : Color.FromArgb(10, 118, 245);
            using (var path = Theme.Round(r, rad))
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), top, bot, 90f))
            {
                g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(60, 0, 60, 160))) g.DrawPath(pen, path);
            }
            // glass highlight on the upper half
            var hl = RectangleF.Inflate(r, -1.5f, -1.5f);
            using (var hp = Theme.Round(hl, rad - 1.5f))
            using (var pen = new Pen(Color.FromArgb(110, 255, 255, 255)))
            {
                var st = g.Save();
                g.SetClip(new RectangleF(hl.X, hl.Y, hl.Width, hl.Height / 2));
                g.DrawPath(pen, hp);
                g.Restore(st);
            }

            var ts = TextRenderer.MeasureText(Text, Font);
            int iw = (int)(16 * s), gap = (int)(6 * s);
            int total = iw + gap + ts.Width;
            int x = (Width - total) / 2;
            Theme.DrawGlyph(g, glyph, iconFont, new Rectangle(x, 0, iw, Height), Color.White);
            TextRenderer.DrawText(g, Text, Font, new Point(x + iw + gap, (Height - ts.Height) / 2), Color.White);
        }
    }
}
