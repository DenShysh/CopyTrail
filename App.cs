using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pasteboard
{
    static class Program
    {
        public static readonly int ShowMeMessage = (int)Native.RegisterWindowMessage("Pasteboard.ShowMe.v1");

        [STAThread]
        static void Main(string[] args)
        {
            using (var mutex = new Mutex(true, "Pasteboard.SingleInstance.v1", out bool first))
            {
                // Restart after a language change (Store build): wait for the old instance to let go.
                if (!first && Array.IndexOf(args, "--restart") >= 0)
                {
                    try { first = mutex.WaitOne(10000); }
                    catch (AbandonedMutexException) { first = true; }
                }
                if (!first)
                {
                    // already running: ask it to show the window
                    Native.PostMessage(Native.HWND_BROADCAST, ShowMeMessage, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new PasteboardApp());
            }
        }
    }

    class PasteboardApp : ApplicationContext
    {
        const string AboutUrl = "https://bazhanka.app/about/copytrail";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public readonly Store Store = new Store();
        public readonly Settings Settings;
        readonly ListenerWindow listener;
        readonly MiddleHoldHook hook;
        readonly NotifyIcon tray;
        readonly PopupForm popup;
        readonly int myPid = Process.GetCurrentProcess().Id;
        ToolStripMenuItem pauseItem, autostartItem, openItem;
        public Hotkey Hotkey;
        const int HotkeyId = 1;
        public bool Paused;
        System.Windows.Forms.Timer updateTimer;

        /// <summary>
        /// Drop "CopyTrail.update.exe" (the names from before the renames work too) next to the exe: the app swaps itself and restarts,
        /// so updates don't need a manual exit.
        /// </summary>
        void CheckForUpdate()
        {
            try
            {
                string exe = Application.ExecutablePath;
                string dir = Path.GetDirectoryName(exe);
                string upd = Path.Combine(dir, Store.AppName + ".update.exe");
                foreach (var name in Store.OldNames)
                    if (!File.Exists(upd)) upd = Path.Combine(dir, name + ".update.exe");
                var fi = new FileInfo(upd);
                if (!fi.Exists || fi.Length < 10000 || (DateTime.Now - fi.LastWriteTime).TotalSeconds < 3) return;
                updateTimer.Stop();
                string cmd = $"/c ping -n 3 127.0.0.1 >nul & move /y \"{upd}\" \"{exe}\" & start \"\" \"{exe}\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
                ExitThread();
            }
            catch { }
        }

        public PasteboardApp()
        {
            Settings = new Settings(Store.Dir);
            L.Init(Settings.Str("Language", "auto"));
            Store.MaxItems = Math.Max(20, Settings.Int("MaxItems", 500));
            Store.Load();

            popup = new PopupForm(this);
            listener = new ListenerWindow(this);
            hook = new MiddleHoldHook(Math.Max(300, Settings.Int("HoldMs", 1000)));
            hook.Fired += () => ShowPopup(Cursor.Position);
            hook.ButtonDown += pt => popup.OnGlobalMouseDown(pt);
            hook.Start();

            Icon icon;
            icon = Theme.AppIcon(SystemInformation.SmallIconSize.Width);
            if (icon == null)
            {
                try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
                catch { icon = SystemIcons.Application; }
            }

            Hotkey = Hotkey.Parse(Settings.Str("Hotkey", ""));
            RegisterHotkey(Hotkey);

            // Tray menu, organised like Snaphint: main action, pause, Settings ▸, Exit
            var menu = Theme.NewMenu();
            openItem = Theme.Item("", Theme.GClipboard, (s, e) => ShowPopup(Cursor.Position));
            menu.Items.Add(openItem);
            pauseItem = Theme.Item(L.T("Пауза запису", "Pause recording"), Theme.GPause, (s, e) => { Paused = !Paused; pauseItem.Checked = Paused; UpdateTrayText(); });
            menu.Items.Add(pauseItem);

            var settings = Theme.Item(L.T("Налаштування", "Settings"), Theme.GSettings, null);
            settings.DropDown = Theme.NewMenu();
            settings.DropDownItems.Add(Theme.Item(L.T("Гаряча клавіша…", "Hotkey…"), Theme.GKeyboard, (s, e) => EditHotkey()));
            // one row with two flags on the right, like Snaphint: the active language is framed, a click on a flag switches
            var lang = new LanguageMenuItem("Мова / Language", Theme.GlyphBitmap(Theme.GGlobe, Theme.Label), L.En ? "en" : "uk", code =>
            {
                if (code == (L.En ? "en" : "uk")) return;
                SetLanguage(code);
            }) { Padding = new Padding(0, 3, 0, 3) };
            settings.DropDownItems.Add(lang);
            settings.DropDownItems.Add(new ToolStripSeparator());
            if (!Packaged.IsPackaged) MigrateAutostart();
            autostartItem = Theme.Item(L.T("Запускати з Windows", "Start with Windows"), Theme.GPower, (s, e) => ToggleAutostart());
            autostartItem.Checked = AutostartEnabled();
            settings.DropDownItems.Add(autostartItem);
            settings.DropDownItems.Add(new ToolStripSeparator());
            settings.DropDownItems.Add(Theme.Item(L.T("Відкрити теку з даними", "Open data folder"), Theme.GFolder, (s, e) => Process.Start("explorer.exe", "\"" + Store.Dir + "\"")));
            settings.DropDownItems.Add(Theme.Item(L.T("Очистити історію…", "Clear history…"), Theme.GDelete, (s, e) =>
            {
                string ask = L.T("Видалити всю історію?", "Delete the whole history?");
                if (Store.History.Any(c => c.Pinned)) ask += "\n" + L.T("Закріплені записи залишаться.", "Pinned entries will stay.");
                if (MessageBox.Show(ask, "CopyTrail",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Store.ClearHistory();
            }, Theme.Danger));
            settings.DropDownItems.Add(new ToolStripSeparator());
            var about = Theme.Item(L.T("Про програму", "About"), Theme.GInfo, (s, e) => OpenAbout());
            about.ShortcutKeyDisplayString = typeof(PasteboardApp).Assembly.GetName().Version.ToString(3); // shown on the right of the row
            about.ShowShortcutKeys = true;
            settings.DropDownItems.Add(about);
            menu.Items.Add(settings);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Theme.Item(L.T("Вихід", "Exit"), Theme.GClose, (s, e) => ExitThread()));

            tray = new NotifyIcon { Icon = icon, ContextMenuStrip = menu, Visible = true };
            if (!Packaged.IsPackaged) // the Store updates the packaged app; its folder is read-only anyway
            {
                updateTimer = new System.Windows.Forms.Timer { Interval = 3000 };
                updateTimer.Tick += (s, e) => CheckForUpdate();
                updateTimer.Start();
            }

            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowPopup(Cursor.Position); };
            UpdateHotkeyTexts();
            WelcomeOnFirstRun();
        }

        /// <summary>
        /// A fresh install has no window to show, only a tray icon: on the very first start (empty history, never
        /// welcomed) open the list and say how to call it, so the user (or a Store tester) sees CopyTrail started.
        /// </summary>
        void WelcomeOnFirstRun()
        {
            if (Settings.Int("Welcomed", 0) != 0 || Store.History.Count > 0) return;
            Settings.Set("Welcomed", 1);
            Settings.Save();
            var t = new System.Windows.Forms.Timer { Interval = 600 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                t.Dispose();
                var wa = Screen.PrimaryScreen.WorkingArea;
                ShowPopup(new Point(wa.Left + wa.Width / 2, wa.Top + wa.Height / 2));
                tray.ShowBalloonTip(6000, "CopyTrail",
                    L.T($"CopyTrail працює в треї та запам'ятовує все, що ви копіюєте. Щоб відкрити список, натисніть {Hotkey}, затисніть колесо миші на 1 секунду або клацніть іконку.",
                        $"CopyTrail runs in the tray and remembers everything you copy. To open the list, press {Hotkey}, hold the mouse wheel for 1 second or click the icon."),
                    ToolTipIcon.Info);
            };
            t.Start();
        }

        /// <summary>Saves the language and restarts CopyTrail so every window is rebuilt in it.</summary>
        void SetLanguage(string code)
        {
            if (code == L.Setting) return;
            Settings.SetStr("Language", code);
            Settings.Save();
            if (Packaged.IsPackaged)
            {
                // Store build: no cmd.exe (a blocked executable for Store packages). The new instance
                // starts inside the same package and waits for this one to release the mutex.
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--restart") { UseShellExecute = false });
                ExitThread();
                return;
            }
            string exe = Application.ExecutablePath;
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 2 127.0.0.1 >nul & start \"\" \"{exe}\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            ExitThread();
        }

        /// <summary>Opens the CopyTrail page on the site in the default browser.</summary>
        static void OpenAbout()
        {
            try { Process.Start(new ProcessStartInfo(AboutUrl) { UseShellExecute = true }); }
            catch { }
        }

        void UpdateTrayText()
        {
            string t = Paused ? L.T("CopyTrail — пауза", "CopyTrail — paused") : L.T($"CopyTrail — {Hotkey} або затисни колесо миші", $"CopyTrail — {Hotkey} or hold the mouse wheel");
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }

        void UpdateHotkeyTexts()
        {
            openItem.Text = L.T("Історія", "History") + $" ({Hotkey})";
            UpdateTrayText();
        }

        public void ShowPopup(Point at) => popup.ShowAt(at);

        // ---------- global hotkey ----------
        bool RegisterHotkey(Hotkey h) => Native.RegisterHotKey(listener.Handle, HotkeyId, h.Mods | Native.MOD_NOREPEAT, (int)h.Key);
        void UnregisterHotkey() => Native.UnregisterHotKey(listener.Handle, HotkeyId);

        void OnHotkey()
        {
            if (popup.Visible) popup.HideNow();
            else ShowPopup(Cursor.Position);
        }

        HotkeyForm hotkeyForm;
        void EditHotkey()
        {
            if (hotkeyForm != null && !hotkeyForm.IsDisposed) { hotkeyForm.Activate(); return; }
            popup.HideNow();
            var old = Hotkey;
            UnregisterHotkey(); // so pressing the current combination reaches the dialog
            bool applied = false;
            hotkeyForm = new HotkeyForm(old, h =>
            {
                if (!RegisterHotkey(h)) return false;
                applied = true;
                Hotkey = h;
                Settings.SetStr("Hotkey", h.Serialize());
                Settings.Save();
                UpdateHotkeyTexts();
                return true;
            });
            hotkeyForm.FormClosed += (s, e) =>
            {
                if (!applied) RegisterHotkey(old);
                hotkeyForm = null;
            };
            hotkeyForm.Show();
            Native.ForceForeground(hotkeyForm.Handle);
        }

        protected override void ExitThreadCore()
        {
            updateTimer?.Stop();
            UnregisterHotkey();
            hook.Dispose();
            listener.Dispose();
            tray.Visible = false;
            tray.Dispose();
            popup.SaveSize();
            Store.Save();
            base.ExitThreadCore();
        }

        // ---------- autostart ----------
        /// <summary>Autostart entries from before the renames become "CopyTrail". The command stays,
        /// unless its exe is gone (replaced by this one).</summary>
        static void MigrateAutostart()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    foreach (var name in Store.OldNames)
                    {
                        if (!(k.GetValue(name) is string old)) continue;
                        if (k.GetValue(Store.AppName) == null)
                            k.SetValue(Store.AppName, File.Exists(old.Trim('"')) ? old : "\"" + Application.ExecutablePath + "\"");
                        k.DeleteValue(name, false);
                    }
                }
            }
            catch { }
        }

        bool AutostartEnabled()
        {
            if (Packaged.IsPackaged) return Packaged.StartupEnabled;
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k?.GetValue(Store.AppName) is string s && s.IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void ToggleAutostart()
        {
            if (Packaged.IsPackaged)
            {
                bool ok;
                try { ok = Packaged.SetStartup(!AutostartEnabled()); }
                catch { ok = false; }
                if (!ok && MessageBox.Show(
                        L.T("Windows не дозволяє CopyTrail вмикати автозапуск самостійно (його вимкнено в налаштуваннях). Відкрити «Параметри → Програми → Автозавантаження»?",
                            "Windows doesn't let CopyTrail turn autostart on by itself (it was turned off in Settings). Open Settings → Apps → Startup?"),
                        "CopyTrail", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    try { Process.Start("ms-settings:startupapps"); } catch { }
                autostartItem.Checked = AutostartEnabled();
                return;
            }
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (AutostartEnabled()) k.DeleteValue(Store.AppName, false);
                else k.SetValue(Store.AppName, "\"" + Application.ExecutablePath + "\"");
            }
            autostartItem.Checked = AutostartEnabled();
        }

        // ---------- clipboard capture ----------
        public void OnClipboardChanged()
        {
            if (Paused) return;
            try
            {
                // skip our own writes
                IntPtr owner = Native.GetClipboardOwner();
                if (owner != IntPtr.Zero)
                {
                    Native.GetWindowThreadProcessId(owner, out uint ownerPid);
                    if (ownerPid == myPid) return;
                }

                IDataObject d = null;
                for (int i = 0; i < 6 && d == null; i++)
                {
                    try { d = Clipboard.GetDataObject(); }
                    catch { Thread.Sleep(40); }
                }
                if (d == null) return;

                // password managers mark their copies as "do not record"
                if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
                    d.GetDataPresent("Clipboard Viewer Ignore"))
                    return;

                var c = new Clip { Time = DateTime.Now };
                FillSource(c);

                if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    c.Kind = ClipKind.Files;
                    c.Text = string.Join("\r\n", files);
                }
                else if (d.GetDataPresent(DataFormats.UnicodeText) || d.GetDataPresent(DataFormats.Text))
                {
                    string t = d.GetData(DataFormats.UnicodeText) as string ?? d.GetData(DataFormats.Text) as string;
                    if (string.IsNullOrEmpty(t) || string.IsNullOrWhiteSpace(t)) return;
                    if (t.Length > 2_000_000) return; // too big to be useful
                    c.Kind = ClipKind.Text;
                    c.Text = t;
                    // keep rich formatting (hyperlinks, bold, lists, tables) so it pastes back the same
                    c.Html = ReadHtml(d);
                    if (d.GetDataPresent(DataFormats.Rtf) && d.GetData(DataFormats.Rtf) is string rtf && rtf.Length <= 5_000_000) c.Rtf = rtf;
                }
                else if (d.GetDataPresent(DataFormats.Bitmap))
                {
                    using (var img = Clipboard.GetImage())
                    {
                        if (img == null) return;
                        if (!StoreImage(img, c)) return;
                    }
                }
                else return;

                if (d.GetDataPresent(DataFormats.Html))
                {
                    string url = SourceUrlFromHtml(c.Html != "" ? c.Html : ReadHtml(d));
                    if (!string.IsNullOrEmpty(url)) c.Url = url;
                }

                // temporary diagnostics: if debug.flag sits next to the exe, dump the raw HTML of the last copy
                try
                {
                    string dir = Path.GetDirectoryName(Application.ExecutablePath);
                    if (File.Exists(Path.Combine(dir, "debug.flag")) && !string.IsNullOrEmpty(c.Html))
                        File.WriteAllText(Path.Combine(dir, "last-clip.html"), c.Html, System.Text.Encoding.UTF8);
                }
                catch { }

                Store.Add(c);
                popup.RefreshIfVisible();
            }
            catch
            {
                // never crash on odd clipboard contents
            }
        }

        static void FillSource(Clip c)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            c.Title = Native.WindowTitle(fg);
            Native.GetWindowThreadProcessId(fg, out uint pid);
            string exe = Native.ProcessPath(pid);
            c.App = exe != "" ? Path.GetFileNameWithoutExtension(exe) : "";
        }

        const string HtmlFormat = "HTML Format";

        /// <summary>Reads CF_HTML as UTF-8 (the format is defined as UTF-8 bytes).</summary>
        public static string ReadHtml(IDataObject d)
        {
            try
            {
                if (!d.GetDataPresent(HtmlFormat)) return "";
                object o = d.GetData(HtmlFormat);
                string html = null;
                if (o is MemoryStream ms) html = System.Text.Encoding.UTF8.GetString(ms.ToArray());
                else if (o is string str) html = str;
                if (string.IsNullOrEmpty(html)) return "";
                html = html.TrimEnd('\0');
                return html.Length <= 5_000_000 ? html : "";
            }
            catch { return ""; }
        }

        static string SourceUrlFromHtml(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            int head = Math.Min(html.Length, 2000);
            int i = html.IndexOf("SourceURL:", 0, head, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return "";
            i += "SourceURL:".Length;
            int end = html.IndexOfAny(new[] { '\r', '\n' }, i);
            if (end < 0) end = html.Length;
            string url = html.Substring(i, end - i).Trim();
            return url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ? "" : url;
        }

        bool StoreImage(Image img, Clip c)
        {
            byte[] png;
            using (var ms = new MemoryStream())
            {
                img.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }
            using (var md5 = MD5.Create())
                c.Hash = BitConverter.ToString(md5.ComputeHash(png)).Replace("-", "");
            c.Kind = ClipKind.Image;
            c.Text = $"Зображення {img.Width}×{img.Height}";
            var existing = Store.History.FirstOrDefault(x => x.Kind == ClipKind.Image && x.Hash == c.Hash);
            if (existing != null)
            {
                c.ImageFile = existing.ImageFile;
                return true;
            }
            c.ImageFile = DateTime.Now.ToString("yyyyMMdd_HHmmss_") + c.Hash.Substring(0, 8) + ".png";
            File.WriteAllBytes(Path.Combine(Store.ImgDir, c.ImageFile), png);
            return true;
        }

        // ---------- putting an item back on the clipboard ----------
        public bool CopyToClipboard(Clip c) => CopyToClipboard(c, false);

        public bool CopyToClipboard(Clip c, bool plainText)
        {
            try
            {
                var d = new DataObject();
                switch (c.Kind)
                {
                    case ClipKind.Text:
                        d.SetText(c.Text, TextDataFormat.UnicodeText);
                        if (!plainText)
                        {
                            if (!string.IsNullOrEmpty(c.Html))
                                d.SetData(HtmlFormat, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(c.Html + "\0")));
                            if (!string.IsNullOrEmpty(c.Rtf))
                                d.SetData(DataFormats.Rtf, c.Rtf);
                        }
                        break;
                    case ClipKind.Files:
                        var sc = new StringCollection();
                        foreach (var f in c.Text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                            if (File.Exists(f) || Directory.Exists(f)) sc.Add(f);
                        if (sc.Count > 0) d.SetFileDropList(sc);
                        d.SetText(c.Text, TextDataFormat.UnicodeText);
                        break;
                    case ClipKind.Image:
                        string p = Path.Combine(Store.ImgDir, c.ImageFile);
                        using (var fs = new MemoryStream(File.ReadAllBytes(p)))
                        using (var img = Image.FromStream(fs))
                            d.SetImage(new Bitmap(img));
                        break;
                }
                Clipboard.SetDataObject(d, true, 10, 50);
                if (Store.History.Contains(c)) Store.MoveToEnd(c);
                return true;
            }
            catch (Exception ex)
            {
                tray.ShowBalloonTip(3000, "CopyTrail", L.T("Не вдалося скопіювати: ", "Could not copy: ") + ex.Message, ToolTipIcon.Warning);
                return false;
            }
        }

        /// <summary>Several clips as one clipboard entry, oldest first: plain text joined by blank
        /// lines, plus HTML (keeping formatting, images inline) for apps that take rich paste.</summary>
        public bool CopyManyToClipboard(List<Clip> clips, bool plainText)
        {
            try
            {
                clips = clips.OrderBy(c => c.Time).ToList();
                if (!plainText && clips.All(c => c.Kind == ClipKind.Files)) // only files: they stay files
                {
                    if (!CopyToClipboard(new Clip { Kind = ClipKind.Files, Text = string.Join("\r\n", clips.Select(c => c.Text)) })) return false;
                    foreach (var c in clips) if (Store.History.Contains(c)) Store.MoveToEnd(c);
                    return true;
                }
                CombineClips(clips, Store.ImgDir, plainText, out string text, out string html, out List<byte[]> pictures);
                var d = new DataObject();
                if (text.Length > 0) d.SetText(text, TextDataFormat.UnicodeText);
                if (!plainText || text.Length == 0)
                    d.SetData(HtmlFormat, new MemoryStream(BuildCfHtml(html)));
                // Many apps ignore pictures inside HTML, so a single one also goes in as an ordinary picture (as on the Mac)
                if (!plainText && pictures.Count == 1)
                {
                    try
                    {
                        using (var ms = new MemoryStream(pictures[0]))
                        using (var img = Image.FromStream(ms))
                        {
                            var png = new MemoryStream();
                            img.Save(png, ImageFormat.Png);
                            d.SetData("PNG", false, png);
                            d.SetImage(new Bitmap(img));
                        }
                    }
                    catch { } // a format GDI+ can't read (WebP): the HTML still has it
                }
                Clipboard.SetDataObject(d, true, 10, 50);
                foreach (var c in clips) if (Store.History.Contains(c)) Store.MoveToEnd(c);
                return true;
            }
            catch (Exception ex)
            {
                tray.ShowBalloonTip(3000, "CopyTrail", L.T("Не вдалося скопіювати: ", "Could not copy: ") + ex.Message, ToolTipIcon.Warning);
                return false;
            }
        }

        /// <summary>Text and HTML for several clips. A picture file copied in Explorer goes in as the picture itself,
        /// not as its path (except for a plain text copy).</summary>
        static void CombineClips(List<Clip> clips, string imgDir, bool plainText, out string text, out string html, out List<byte[]> pictures)
        {
            var texts = new List<string>();
            var pics = new List<byte[]>();
            var h = new System.Text.StringBuilder();
            void AddText(string t)
            {
                texts.Add(t);
                h.Append("<p>").Append(System.Net.WebUtility.HtmlEncode(t).Replace("\r\n", "<br>").Replace("\n", "<br>")).Append("</p>");
            }
            foreach (var c in clips)
            {
                if (c.Kind == ClipKind.Image)
                {
                    string img = PictureTag(Path.Combine(imgDir, c.ImageFile), pics);
                    if (img != null) h.Append(img);
                }
                else if (c.Kind == ClipKind.Files && !plainText)
                {
                    foreach (var f in c.Text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string img = PictureTag(f, pics);
                        if (img != null) h.Append(img); else AddText(f);
                    }
                }
                else if (c.Kind == ClipKind.Text && !string.IsNullOrEmpty(c.Html))
                {
                    texts.Add(c.Text);
                    h.Append("<div>").Append(EditorForm.Fragment(c.Html)).Append("</div>");
                }
                else AddText(c.Text);
            }
            text = string.Join("\r\n\r\n", texts);
            html = h.ToString();
            pictures = pics;
        }

        /// <summary>The picture inline as HTML (its bytes are added to the list), or null when the file isn't a readable picture.</summary>
        static string PictureTag(string path, List<byte[]> pictures)
        {
            try
            {
                string mime;
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".png": mime = "image/png"; break;
                    case ".jpg": case ".jpeg": mime = "image/jpeg"; break;
                    case ".gif": mime = "image/gif"; break;
                    case ".webp": mime = "image/webp"; break;
                    case ".bmp": case ".tif": case ".tiff": mime = null; break; // converted to PNG
                    default: return null;
                }
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length == 0 || fi.Length > 30_000_000) return null;
                byte[] data = File.ReadAllBytes(path);
                if (mime == null)
                    using (var src = new MemoryStream(data))
                    using (var img = Image.FromStream(src))
                    using (var png = new MemoryStream())
                    {
                        img.Save(png, ImageFormat.Png);
                        data = png.ToArray();
                        mime = "image/png";
                    }
                pictures.Add(data);
                return "<p><img src=\"data:" + mime + ";base64," + Convert.ToBase64String(data) + "\"></p>";
            }
            catch { return null; }
        }

        /// <summary>Wraps an HTML fragment in the CF_HTML header with byte offsets (UTF-8).</summary>
        static byte[] BuildCfHtml(string fragment)
        {
            const string head = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
            const string tail = "<!--EndFragment--></body></html>";
            const string fmt = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
            var enc = new System.Text.UTF8Encoding(false);
            int hdrLen = enc.GetByteCount(string.Format(fmt, 0, 0, 0, 0));
            int startHtml = hdrLen;
            int startFrag = startHtml + enc.GetByteCount(head);
            int endFrag = startFrag + enc.GetByteCount(fragment);
            int endHtml = endFrag + enc.GetByteCount(tail);
            return enc.GetBytes(string.Format(fmt, startHtml, endHtml, startFrag, endFrag) + head + fragment + tail + "\0");
        }

        public void OpenSource(Clip c)
        {
            try
            {
                if (!string.IsNullOrEmpty(c.Url) && (c.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || c.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
                    Process.Start(c.Url);
                else if (c.Kind == ClipKind.Files)
                {
                    string first = c.Text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (first != null) Process.Start("explorer.exe", "/select,\"" + first + "\"");
                }
                else if (c.Kind == ClipKind.Image)
                    Process.Start("explorer.exe", "/select,\"" + Path.Combine(Store.ImgDir, c.ImageFile) + "\"");
            }
            catch { }
        }

        /// <summary>Hidden window that receives WM_CLIPBOARDUPDATE and the "show me" broadcast.</summary>
        class ListenerWindow : NativeWindow, IDisposable
        {
            readonly PasteboardApp app;
            public ListenerWindow(PasteboardApp app)
            {
                this.app = app;
                CreateHandle(new CreateParams { Caption = "PasteboardListener" });
                Native.AddClipboardFormatListener(Handle);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_CLIPBOARDUPDATE) app.OnClipboardChanged();
                else if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId) app.OnHotkey();
                else if (m.Msg == Program.ShowMeMessage && Program.ShowMeMessage != 0) app.ShowPopup(Cursor.Position);
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                Native.RemoveClipboardFormatListener(Handle);
                DestroyHandle();
            }
        }
    }

    /// <summary>Global low-level mouse hook: fires when the middle button is held still for N ms.</summary>
    class MiddleHoldHook : IDisposable
    {
        readonly Native.LowLevelMouseProc proc;
        readonly System.Windows.Forms.Timer timer;
        IntPtr hook;
        Point downAt;
        const int MoveTolerance = 40;

        public event Action Fired;
        public event Action<Point> ButtonDown;   // any left/right/middle press, screen coords

        public MiddleHoldHook(int holdMs)
        {
            proc = Callback;
            timer = new System.Windows.Forms.Timer { Interval = holdMs };
            timer.Tick += (s, e) => { timer.Stop(); Fired?.Invoke(); };
        }

        public void Start()
        {
            using (var p = Process.GetCurrentProcess())
            using (var m = p.MainModule)
                hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, proc, Native.GetModuleHandle(m.ModuleName), 0);
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == 0x0201 || msg == 0x0204 || msg == Native.WM_MBUTTONDOWN) // L/R/M down
                {
                    var bs = (Native.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    ButtonDown?.Invoke(new Point(bs.pt.X, bs.pt.Y));
                }
                if (msg == Native.WM_MBUTTONDOWN)
                {
                    var s = (Native.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    downAt = new Point(s.pt.X, s.pt.Y);
                    timer.Stop();
                    timer.Start();
                }
                else if (msg == Native.WM_MBUTTONUP)
                {
                    timer.Stop();
                }
                else if (msg == Native.WM_MOUSEMOVE && timer.Enabled)
                {
                    var s = (Native.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    if (Math.Abs(s.pt.X - downAt.X) > MoveTolerance || Math.Abs(s.pt.Y - downAt.Y) > MoveTolerance)
                        timer.Stop(); // dragging/autoscrolling, not a "hold"
                }
            }
            return Native.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            timer.Stop();
            if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
    }
}
