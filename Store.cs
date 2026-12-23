using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Pasteboard
{
    enum ClipKind : byte { Text = 0, Image = 1, Files = 2 }

    class Clip
    {
        public ClipKind Kind;
        public string Text = "";      // text, file list, or image caption
        public string App = "";       // process name, e.g. "chrome"
        public string Title = "";     // window title at copy time
        public string Url = "";       // SourceURL from browsers, if any
        public string ImageFile = ""; // file name inside images folder
        public string Hash = "";      // image content hash (for de-duplication)
        public DateTime Time;
        public bool Used;
        public string Html = "";      // "HTML Format" clipboard data (links, bold, tables…), if the source offered it
        public string Rtf = "";       // Rich Text Format, if offered (Word, WordPad…)
        public bool HasFormatting => !string.IsNullOrEmpty(Html) || !string.IsNullOrEmpty(Rtf);             // was copied back from CopyTrail at least once (shown bold)

        // runtime only
        public Image Thumb;
        public string Preview;

        public string OneLine
        {
            get
            {
                if (Preview != null) return Preview;
                string t = Text ?? "";
                if (Kind == ClipKind.Image && L.En && t.StartsWith("Зображення ")) return Preview = "Image " + t.Substring(11);
                if (t.Length > 400) t = t.Substring(0, 400);
                var chars = new char[t.Length];
                int n = 0; bool ws = false;
                foreach (char ch in t)
                {
                    if (char.IsWhiteSpace(ch)) { if (!ws && n > 0) chars[n++] = ' '; ws = true; }
                    else { chars[n++] = ch; ws = false; }
                }
                Preview = new string(chars, 0, n).TrimEnd();
                return Preview;
            }
        }

        /// <summary>Where it was copied from: link, file path or app/window.</summary>
        public string SourceText
        {
            get
            {
                if (!string.IsNullOrEmpty(Url)) return Url;
                if (Kind == ClipKind.Files) return string.IsNullOrEmpty(App) ? L.T("файли", "files") : App;
                if (string.IsNullOrEmpty(App)) return Title;
                if (string.IsNullOrEmpty(Title)) return App;
                // window titles usually already contain the app name ("Claude", "… - Google Chrome")
                if (Title.IndexOf(App, StringComparison.OrdinalIgnoreCase) >= 0) return Title;
                return App + " — " + Title;
            }
        }

        public bool Matches(string q)
        {
            const StringComparison ic = StringComparison.OrdinalIgnoreCase;
            return (Text ?? "").IndexOf(q, ic) >= 0
                || (Url ?? "").IndexOf(q, ic) >= 0
                || (Title ?? "").IndexOf(q, ic) >= 0
                || (App ?? "").IndexOf(q, ic) >= 0;
        }

    }

    class Store
    {
        public readonly string Dir;
        public string ImgDir => Path.Combine(Dir, "images");
        public List<Clip> History = new List<Clip>();
        public int MaxItems = 500;

        const int FormatVersion = 3;

        /// <summary>The name users see.</summary>
        public const string DisplayName = "CopyTrail";

        /// <summary>Technical name: data folder and autostart entry.</summary>
        public const string AppName = "CopyTrail";

        /// <summary>Earlier names, newest first: PasteL up to 1.4.133, Pasteboard before 1.3.2.</summary>
        public static readonly string[] OldNames = { "PasteL", "Pasteboard" };

        /// <summary>%LOCALAPPDATA%\CopyTrail. The folder of an earlier version is renamed to it once, so history and
        /// settings stay; if that fails, the old folder is used as it is, so the history never looks lost.</summary>
        static string DataFolder()
        {
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return FindDataFolder(la);
        }

        static string FindDataFolder(string root)
        {
            string dir = Path.Combine(root, AppName);
            if (Directory.Exists(dir))
            {
                if (Directory.EnumerateFileSystemEntries(dir).Any()) return dir;
                try { Directory.Delete(dir); } catch { return dir; }
            }
            foreach (var name in OldNames)
            {
                string old = Path.Combine(root, name);
                if (!Directory.Exists(old)) continue;
                try { Directory.Move(old, dir); return dir; }
                catch { return old; }
            }
            return dir;
        }

        public Store()
        {
            // Store build: the package's own folder (removed with the app, and visible to "Open data folder").
            Dir = Packaged.LocalFolder ?? DataFolder();
            Directory.CreateDirectory(Dir);
            Directory.CreateDirectory(ImgDir);
        }

        string HistoryPath => Path.Combine(Dir, "history.dat");

        public void Load()
        {
            History = ReadList(HistoryPath);
        }

        public void Save()
        {
            WriteList(HistoryPath, History);
        }

        /// <summary>Adds a clip to the end of history, removing an identical older entry.</summary>
        public void Add(Clip c)
        {
            int dup = History.FindIndex(x => Same(x, c));
            if (dup >= 0)
            {
                var old = History[dup];
                History.RemoveAt(dup);
                c.Used |= old.Used;
                if (c.Kind == ClipKind.Image && old.ImageFile != c.ImageFile)
                {
                    // keep the already stored file, drop the new one
                    TryDeleteImage(c.ImageFile);
                    c.ImageFile = old.ImageFile;
                    c.Thumb = old.Thumb;
                }
            }
            History.Add(c);
            while (History.Count > MaxItems)
            {
                var gone = History[0];
                History.RemoveAt(0);
                ReleaseImage(gone);
            }
            Save();
        }

        public void MoveToEnd(Clip c)
        {
            if (History.Remove(c))
            {
                c.Time = DateTime.Now;
                c.Used = true;
                History.Add(c);
                Save();
            }
        }

        public void Remove(Clip c)
        {
            if (History.Remove(c))
            {
                ReleaseImage(c);
                Save();
            }
        }

        public void ClearHistory()
        {
            var list = History.ToList();
            History.Clear();
            foreach (var c in list) ReleaseImage(c);
            Save();
        }

        public static bool Same(Clip a, Clip b)
        {
            if (a.Kind != b.Kind) return false;
            if (a.Kind == ClipKind.Image) return a.Hash == b.Hash && a.Hash != "";
            return a.Text == b.Text;
        }

        void ReleaseImage(Clip c)
        {
            if (c.Kind != ClipKind.Image || string.IsNullOrEmpty(c.ImageFile)) return;
            bool used = History.Any(x => x.ImageFile == c.ImageFile);
            if (!used)
            {
                c.Thumb?.Dispose();
                c.Thumb = null;
                TryDeleteImage(c.ImageFile);
            }
        }

        void TryDeleteImage(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            try { File.Delete(Path.Combine(ImgDir, name)); } catch { }
        }

        List<Clip> ReadList(string path)
        {
            var list = new List<Clip>();
            if (!File.Exists(path)) return list;
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    int ver = r.ReadInt32();
                    if (ver < 1 || ver > FormatVersion) return list;
                    int n = r.ReadInt32();
                    for (int i = 0; i < n; i++)
                    {
                        var c = new Clip
                        {
                            Kind = (ClipKind)r.ReadByte(),
                            Text = r.ReadString(),
                            App = r.ReadString(),
                            Title = r.ReadString(),
                            Url = r.ReadString(),
                            ImageFile = r.ReadString(),
                            Hash = r.ReadString(),
                            Time = new DateTime(r.ReadInt64(), DateTimeKind.Local),
                        };
                        if (ver >= 2) c.Used = r.ReadBoolean();
                        if (ver >= 3) { c.Html = r.ReadString(); c.Rtf = r.ReadString(); }
                        if (c.Kind == ClipKind.Image && !File.Exists(Path.Combine(ImgDir, c.ImageFile))) continue;
                        list.Add(c);
                    }
                }
            }
            catch
            {
                // damaged file: keep a copy for inspection and start fresh
                try { File.Copy(path, path + ".bad", true); } catch { }
            }
            return list;
        }

        void WriteList(string path, List<Clip> list)
        {
            string tmp = path + ".tmp";
            try
            {
                using (var w = new BinaryWriter(File.Create(tmp)))
                {
                    w.Write(FormatVersion);
                    w.Write(list.Count);
                    foreach (var c in list)
                    {
                        w.Write((byte)c.Kind);
                        w.Write(c.Text ?? "");
                        w.Write(c.App ?? "");
                        w.Write(c.Title ?? "");
                        w.Write(c.Url ?? "");
                        w.Write(c.ImageFile ?? "");
                        w.Write(c.Hash ?? "");
                        w.Write(c.Time.Ticks);
                        w.Write(c.Used);
                        w.Write(c.Html ?? "");
                        w.Write(c.Rtf ?? "");
                    }
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch { try { File.Delete(tmp); } catch { } }
        }
    }

    /// <summary>Tiny key=value settings file.</summary>
    class Settings
    {
        readonly string path;
        readonly Dictionary<string, string> v = new Dictionary<string, string>();

        public Settings(string dir)
        {
            path = Path.Combine(dir, "settings.ini");
            try
            {
                if (File.Exists(path))
                    foreach (var line in File.ReadAllLines(path))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) v[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch { }
        }

        public int Int(string key, int def) => v.TryGetValue(key, out var s) && int.TryParse(s, out int r) ? r : def;
        public void Set(string key, int val) { v[key] = val.ToString(); }
        public string Str(string key, string def) => v.TryGetValue(key, out var s) ? s : def;
        public void SetStr(string key, string val) { v[key] = val; }

        public void Save()
        {
            try { File.WriteAllLines(path, v.Select(kv => kv.Key + "=" + kv.Value)); } catch { }
        }
    }
}
