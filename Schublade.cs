// Schublade: räumt einen Ordner auf. Lose Dateien kommen in passende Unterordner.
// Es wird nur verschoben, nie gelöscht oder überschrieben, und alles lässt sich rückgängig machen.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

static class Program
{
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.Run(new Cabinet(args.Length > 0 && Directory.Exists(args[0]) ? args[0] : Sorter.Downloads()));
    }
}

static class Sorter
{
    public static readonly string[] Names = { "Screenshots", "Hintergründe", "Bilder", "Videos", "Musik", "Dokumente", "Programme", "ZIP-Dateien", "Verknüpfungen", "Sonstiges" };
    static readonly string[] Endings =
    {
        "", "", "png jpg jpeg webp gif jfif avif bmp heic svg ico", "mp4 mov mkv avi webm m3u8 wmv", "mp3 wav m4a ogg flac aac",
        "pdf doc docx txt md rtf odt xls xlsx csv ppt pptx", "exe msi msix msixbundle appx bat", "zip rar 7z tar gz iso", "lnk url", ""
    };

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string Downloads()
    {
        Guid id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        IntPtr p;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) != 0) return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string s = Marshal.PtrToStringUni(p);
        Marshal.FreeCoTaskMem(p);
        return s;
    }

    // Nummer der Schublade, oder -1 für Dateien, die man besser liegen lässt
    public static int Drawer(string file)
    {
        string name = Path.GetFileName(file), end = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
        if (name.ToLowerInvariant() == "desktop.ini" || (File.GetAttributes(file) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return -1;
        if (Regex.IsMatch(end, "^(lock|crdownload|part|tmp|download)$")) return -1; // vielleicht noch in Arbeit
        int i = end == "" ? 9 : Array.FindIndex(Endings, e => Array.IndexOf(e.Split(' '), end) >= 0);
        if (i != 2) return i < 0 ? 9 : i;
        if (Regex.IsMatch(name, "^(screenshot|bildschirmfoto|screen shot)", RegexOptions.IgnoreCase)) return 0;
        if (Regex.IsMatch(name, "wallpaper|hintergrund", RegexOptions.IgnoreCase)) return 1;
        try
        {
            using (FileStream s = File.OpenRead(file))
            using (Image img = Image.FromStream(s, false, false))
                if (img.Width >= 1900 && img.Width >= img.Height * 1.5) return 1; // groß und quer
        }
        catch (Exception) { } // Format unbekannt: bleibt ein normales Bild
        return 2;
    }

    public static List<string>[] Scan(string folder)
    {
        List<string>[] all = new List<string>[Names.Length + 1]; // letzte Liste: bleibt liegen
        for (int i = 0; i < all.Length; i++) all[i] = new List<string>();
        HashSet<string> used = Used();
        foreach (string f in Directory.GetFiles(folder))
        {
            int d = used.Contains(f.ToLowerInvariant()) ? -1 : Drawer(f);
            all[d < 0 ? Names.Length : d].Add(f);
        }
        return all;
    }

    // Dateien, auf die eine Verknüpfung zeigt. Die würden sonst nicht mehr starten.
    static HashSet<string> Used()
    {
        HashSet<string> used = new HashSet<string>();
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] places =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Apps"), Path.Combine(roaming, "Microsoft\\Internet Explorer\\Quick Launch")
        };
       foreach (string p in places) Links(p, 0, used);
        return used;
    }

    static void Links(string folder, int depth, HashSet<string> used)
    {
        try
        {
            foreach (string f in Directory.GetFiles(folder, "*.lnk"))
                try { used.Add(Target(f).ToLowerInvariant()); } catch (Exception) { }
            if (depth < 5) foreach (string d in Directory.GetDirectories(folder)) Links(d, depth + 1, used);
        }
        catch (Exception) { } // Ordner fehlt oder ist gesperrt
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int size, IntPtr data, uint flags);
    }

    // Wohin zeigt eine Verknüpfung?
    static string Target(string link)
    {
        object o = new ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(link, 0);
            System.Text.StringBuilder path = new System.Text.StringBuilder(1024);
            ((IShellLink)o).GetPath(path, 1024, IntPtr.Zero, 0);
            return path.ToString();
        }
        finally { Marshal.ReleaseComObject(o); }
    }

    static string Free(string target)
    {
        string z = target;
        for (int i = 2; File.Exists(z) || Directory.Exists(z); i++)
            z = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + " (" + i + ")" + Path.GetExtension(target));
        return z;
    }

    // Jeder Umzug steht sofort im Protokoll, auch wenn mittendrin etwas schiefgeht.
    public static int Sort(string folder, List<string>[] plan, bool[] on, string log, Action<int> done, out int failed)
    {
        int moved = 0;
        failed = 0;
        using (StreamWriter w = new StreamWriter(log, false))
            for (int d = 0; d < Names.Length; d++)
            {
                if (!on[d]) continue;
                foreach (string f in plan[d])
                    try
                    {
                        string dir = Path.Combine(folder, Names[d]);
                        Directory.CreateDirectory(dir);
                        string to = Free(Path.Combine(dir, Path.GetFileName(f)));
                        File.Move(f, to);
                        w.WriteLine(f + "\t" + to);
                        w.Flush();
                        done(++moved);
                    }
                    catch (Exception) { failed++; } // in Benutzung: bleibt liegen
            }
        return moved;
    }

    public static int Undo(string log, out int failed)
    {
        int back = 0;
        List<string> rest = new List<string>();
        foreach (string line in File.ReadAllLines(log))
        {
            string[] p = line.Split('\t');
            if (p.Length != 2) continue;
            try
            {
                File.Move(p[1], Free(p[0]));
                back++;
                string dir = Path.GetDirectoryName(p[1]);
                if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); // nur leere Schubladen
            }
            catch (Exception) { rest.Add(line); }
        }
        failed = rest.Count;
        if (failed == 0) File.Delete(log); else File.WriteAllLines(log, rest.ToArray());
        return back;
    }
}

// Das Fenster ist ein Schrank mit zehn Schubladen.
class Cabinet : Form
{
    static readonly Color Wall = Color.FromArgb(255, 205, 64), Ink = Color.FromArgb(43, 28, 20), Wood = Color.FromArgb(214, 74, 48),
                          Dark = Color.FromArgb(150, 42, 30), Paper = Color.FromArgb(255, 246, 224);
    readonly string log = Path.Combine(Application.StartupPath, "Letztes Aufräumen.txt");
    readonly bool[] on = new bool[Sorter.Names.Length];
    readonly Button go, undo, pick;
    string folder, note = "";
    List<string>[] plan;
    int hover = -1;
    bool busy;

    public Cabinet(string start)
    {
        for (int i = 0; i < on.Length; i++) on[i] = true;
        Text = "Schublade";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(760, 660);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Wall;
        DoubleBuffered = true;
        AllowDrop = true;
        Font = new Font("Segoe UI", 11, FontStyle.Bold);
        pick = Make("Anderer Ordner", 560, 34, 170, Paper, Ink, delegate { PickFolder(); });
        go = Make("Aufräumen", 30, 590, 340, Ink, Paper, delegate { Go(); });
        undo = Make("Rückgängig", 390, 590, 340, Paper, Ink, delegate { Back(); });
        Open(start);
    }

    Button Make(string text, int x, int y, int w, Color back, Color fore, Action click)
    {
        Button b = new Button { Text = text, Bounds = new Rectangle(x, y, w, 48), FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore };
        b.FlatAppearance.BorderSize = 0;
        b.Click += delegate { click(); };
        Controls.Add(b);
        return b;
    }

    protected override void OnDragEnter(DragEventArgs e) { e.Effect = DragDropEffects.Link; base.OnDragEnter(e); }
    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (f != null && f.Length > 0 && Directory.Exists(f[0])) Open(f[0]);
    }

    void PickFolder()
    {
        using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "Welchen Ordner soll ich aufräumen?", SelectedPath = folder })
            if (d.ShowDialog(this) == DialogResult.OK) Open(d.SelectedPath);
    }

    static bool Forbidden(string path)
    {
        string p = path.TrimEnd('\\').ToLowerInvariant() + "\\";
        if (Path.GetPathRoot(path).TrimEnd('\\') == path.TrimEnd('\\')) return true;
        foreach (Environment.SpecialFolder f in new Environment.SpecialFolder[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData })
        {
            string s = Environment.GetFolderPath(f).ToLowerInvariant();
            if (s != "" && p.StartsWith(s + "\\")) return true;
        }
        return p == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).ToLowerInvariant() + "\\";
    }

    void Open(string path)
    {
        if (busy) return;
        if (Forbidden(path)) { note = "Diesen Ordner braucht Windows oder ein Programm. Nimm einen anderen."; if (plan == null) go.Enabled = undo.Enabled = false; Invalidate(); return; }
        folder = path;
        Work("Ich schaue nach ...", delegate { plan = Sorter.Scan(path); return null; });
    }

    void Go()
    {
        Work("Ich räume auf ...", delegate
        {
            int failed, n = Sorter.Sort(folder, plan, on, log, delegate { }, out failed);
            plan = Sorter.Scan(folder);
            return n + " Dateien aufgeräumt" + (failed > 0 ? ", " + failed + " waren in Benutzung." : ". Schön leer hier!");
        });
    }

    void Back()
    {
        Work("Ich lege alles zurück ...", delegate
        {
            int failed, n = Sorter.Undo(log, out failed);
            plan = Sorter.Scan(folder);
            return n + " Dateien liegen wieder am alten Platz" + (failed > 0 ? ", " + failed + " gingen nicht." : ".");
        });
    }

    void Work(string text, Func<string> job)
    {
        if (busy) return;
        busy = true;
        note = text;
        go.Enabled = undo.Enabled = pick.Enabled = false;
        Invalidate();
        Thread t = new Thread(delegate()
        {
            string result;
            try { result = job(); } catch (Exception e) { result = "Das ging nicht: " + e.Message; }
            MethodInvoker end = delegate { busy = false; note = result ?? ""; Ready(); };
            while (!IsHandleCreated && !IsDisposed) Thread.Sleep(30);
            try { BeginInvoke(end); } catch (InvalidOperationException) { } // Fenster ist schon zu
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    int Total() { int n = 0; if (plan != null) for (int i = 0; i < on.Length; i++) if (on[i]) n += plan[i].Count; return n; }

    void Ready()
    {
        int n = Total();
        go.Text = n == 0 ? "Alles sauber" : n + " Dateien aufräumen";
        go.Enabled = n > 0;
        pick.Enabled = true;
        undo.Enabled = File.Exists(log);
        Invalidate();
    }

    static Rectangle Box(int i) { return new Rectangle(46 + i % 2 * 337, 136 + i / 2 * 80, 331, 74); }
    int At(Point p) { for (int i = 0; i < on.Length; i++) if (Box(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = At(e.Location);
        Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
        if (i != hover) { hover = i; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int i = At(e.Location);
        if (i < 0 || busy) return;
        on[i] = !on[i];
        Ready();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (Brush ink = new SolidBrush(Ink))
        using (Font title = new Font("Arial Black", 30))
        using (Font small = new Font("Segoe UI", 10.5f, FontStyle.Bold))
        {
            g.DrawString("Schublade", title, ink, 22, 14);
            string place = folder ?? "";
            g.DrawString(place.Length > 62 ? "..." + place.Substring(place.Length - 60) : place, small, ink, 30, 80);
            using (Brush floor = new SolidBrush(Color.FromArgb(236, 170, 40))) g.FillRectangle(floor, 0, 552, 760, 108);
            using (Brush w = new SolidBrush(Dark)) { g.FillRectangle(w, 30, 112, 700, 430); g.FillRectangle(w, 60, 540, 46, 24); g.FillRectangle(w, 654, 540, 46, 24); }
            string left = plan != null && plan[on.Length].Count > 0 ? plan[on.Length].Count + " Dateien bleiben liegen, weil sie gebraucht werden." : "";
            g.DrawString(note != "" ? note : left != "" ? left : "Klick auf eine Schublade, wenn sie zu bleiben soll.", small, ink, 120, 561);
        }
        for (int i = 0; i < on.Length; i++) Drawer(g, i);
    }

    void Drawer(Graphics g, int i)
    {
        Rectangle r = Box(i);
        int n = plan == null ? 0 : plan[i].Count;
        bool open = on[i] && n > 0;
        using (Brush gap = new SolidBrush(Color.FromArgb(74, 20, 16))) g.FillRectangle(gap, r);
        int pull = open ? 15 : 0;
        if (open) // Papiere schauen heraus
            for (int k = 0; k < Math.Min(7, 1 + n / 6); k++)
            {
                GraphicsState s = g.Save();
                g.TranslateTransform(r.X + 46 + k * 38, r.Y + 13);
                g.RotateTransform((k * 37 % 13) - 6);
                using (Brush p = new SolidBrush(k % 3 == 1 ? Color.FromArgb(120, 196, 214) : k % 3 == 2 ? Wall : Paper)) g.FillRectangle(p, -17, -9, 34, 26);
                g.Restore(s);
            }
        Rectangle front = new Rectangle(r.X, r.Y + pull, r.Width, r.Height - pull);
        Color face = !on[i] ? Color.FromArgb(168, 92, 74) : hover == i ? Color.FromArgb(232, 94, 64) : Wood;
        using (Brush b = new SolidBrush(face)) g.FillRectangle(b, front);
        using (Brush b = new SolidBrush(Color.FromArgb(60, 255, 255, 255))) g.FillRectangle(b, front.X, front.Y, front.Width, 4);
        using (Brush b = new SolidBrush(Color.FromArgb(55, 0, 0, 0))) g.FillRectangle(b, front.X, front.Bottom - 5, front.Width, 5);
        int mid = front.Y + front.Height / 2;
        using (Brush b = new SolidBrush(Paper)) g.FillRectangle(b, front.X + 16, mid - 17, 190, 34);
        using (Brush b = new SolidBrush(Ink))
        using (Font f = new Font("Segoe UI", 12, on[i] ? FontStyle.Bold : FontStyle.Strikeout)) g.DrawString(Sorter.Names[i], f, b, front.X + 22, mid - 13);
        using (Brush b = new SolidBrush(Wall)) g.FillEllipse(b, front.X + 222, mid - 10, 20, 20);
        using (Brush b = new SolidBrush(Paper))
        using (Font f = new Font("Arial Black", 17))
        using (StringFormat right = new StringFormat { Alignment = StringAlignment.Far }) g.DrawString(n.ToString(), f, b, front.Right - 10, mid - 17, right);
    }
}
