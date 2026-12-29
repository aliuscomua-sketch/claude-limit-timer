// Claude weekly limit widget for the Windows 11 taskbar.
// One process: draws the strip, opens the details card, asks the Claude Code CLI for usage.
// Compiled by build.ps1 with the C# compiler that ships with Windows (C# 5, .NET Framework 4.8).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

[assembly: AssemblyTitle("Claude Limit Widget")]
[assembly: AssemblyProduct("Claude Limit Widget")]
[assembly: AssemblyVersion("2.0.0.0")]

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int max);

    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);

    public static string ClassOf(IntPtr h)
    {
        var s = new StringBuilder(128);
        GetClassName(h, s, s.Capacity);
        return s.ToString();
    }
}

class ExtraLimit { public string Name; public double Percent; }

// Last known usage, kept in data\state.txt next to the program
class State
{
    public double? Percent;
    public DateTime FetchedAt = DateTime.MinValue;
    public DateTime ResetAt = DateTime.MinValue;
    public DateTime PausedUntil = DateTime.MinValue;   // after HTTP 429
    public double Left = 118;
    public List<ExtraLimit> Extras = new List<ExtraLimit>();

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static DateTime ParseDate(string s)
    {
        DateTime d;
        return DateTime.TryParseExact(s, "s", Inv, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
    }

    public static State Load(string file)
    {
        var st = new State();
        try
        {
            if (!File.Exists(file)) return st;
            foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i < 1) continue;
                string k = line.Substring(0, i), v = line.Substring(i + 1);
                double n;
                bool num = double.TryParse(v, NumberStyles.Float, Inv, out n);
                if (k == "percent" && num) st.Percent = n;
                else if (k == "left" && num) st.Left = n;
                else if (k == "fetched") st.FetchedAt = ParseDate(v);
                else if (k == "reset") st.ResetAt = ParseDate(v);
                else if (k == "paused") st.PausedUntil = ParseDate(v);
                else if (k.StartsWith("extra:") && num) st.Extras.Add(new ExtraLimit { Name = k.Substring(6), Percent = n });
            }
        }
        catch (IOException) { }
        return st;
    }

    public void Save(string file)
    {
        var l = new List<string>();
        if (Percent.HasValue) l.Add("percent=" + Percent.Value.ToString(Inv));
        l.Add("fetched=" + FetchedAt.ToString("s", Inv));
        l.Add("reset=" + ResetAt.ToString("s", Inv));
        l.Add("paused=" + PausedUntil.ToString("s", Inv));
        l.Add("left=" + Left.ToString(Inv));
        foreach (var e in Extras) l.Add("extra:" + e.Name + "=" + e.Percent.ToString(Inv));
        try
        {
            string tmp = file + ".tmp";
            File.WriteAllLines(tmp, l.ToArray(), new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

class FetchResult
{
    public bool Ok;
    public string Error;
    public int PauseSeconds;
    public double Percent;
    public DateTime ResetAt = DateTime.MinValue;
    public List<ExtraLimit> Extras = new List<ExtraLimit>();
}

// "/usage" is a local CLI command: it spends no tokens, and the CLI handles its own login.
static class Usage
{
    // The CLI also scans local transcripts, which takes over a minute when the PC is busy
    const int TimeoutMs = 240000;
    static Process running;

    public static void KillRunning()
    {
        var p = running;
        try { if (p != null && !p.HasExited) p.Kill(); } catch (Exception) { }
    }

    public static FetchResult Fetch()
    {
        string debugFile = Path.Combine(Path.GetTempPath(), "claude-limit-widget-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\claude.exe");
            if (!File.Exists(exe)) exe = "claude.exe";
            var psi = new ProcessStartInfo(exe,
                "-p \"/usage\" --output-format json --setting-sources \"\" --strict-mcp-config --no-session-persistence --debug-file \"" + debugFile + "\"");
            psi.WorkingDirectory = Path.GetTempPath();
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            using (var p = Process.Start(psi))
            {
                running = p;
                p.StandardInput.Close();
                var read = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(TimeoutMs))
                {
                    KillRunning();
                    return new FetchResult { Error = "Claude не відповів за 4 хв" };
                }
                string text = "";
                try
                {
                    var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                    var o = js.DeserializeObject(read.Result) as Dictionary<string, object>;
                    if (o != null && o.ContainsKey("result")) text = Convert.ToString(o["result"]);
                }
                catch (ArgumentException) { }
                string debug = "";
                try { if (File.Exists(debugFile)) debug = File.ReadAllText(debugFile); } catch (IOException) { }
                return Parse(text, debug, DateTime.Now);
            }
        }
        catch (Exception e)
        {
            return new FetchResult { Error = e.Message };
        }
        finally
        {
            running = null;
            try { File.Delete(debugFile); } catch (Exception) { }
        }
    }

    public static FetchResult Parse(string text, string debug, DateTime now)
    {
        var r = new FetchResult();
        var rx = new Regex(@"^\W*Current (session|week \((.+?)\))\W*(\d+(?:\.\d+)?)\s*%\s*used(?:.*?resets\s+([^(\r\n]+))?",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);
        foreach (Match m in rx.Matches(text ?? ""))
        {
            double v = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            string model = m.Groups[2].Value;
            if (model.Equals("all models", StringComparison.OrdinalIgnoreCase))
            {
                r.Ok = true;
                r.Percent = v;
                r.ResetAt = ParseReset(m.Groups[4].Value, now);
            }
            else r.Extras.Add(new ExtraLimit { Name = model.Length > 0 ? model + ", тиждень" : "5-годинний ліміт", Percent = v });
        }
        if (r.Ok) return r;
        if (Regex.IsMatch(debug ?? "", @"status code 429|\b429 remembered"))
        {
            r.PauseSeconds = 3600;
            var w = Regex.Match(debug, @"not asking again for (\d{1,6})s");
            if (w.Success) r.PauseSeconds = Math.Max(3600, int.Parse(w.Groups[1].Value) + 60);
            r.Error = "Сервер просить паузу (429)";
        }
        else r.Error = "Claude не віддав відсоток. Перевірте вхід: claude auth status";
        return r;
    }

    // "Jan 1, 2027, 12pm" or "Jan 1, 12:30pm", in the PC's time zone. MinValue when not understood.
    public static DateTime ParseReset(string s, DateTime now)
    {
        s = (s ?? "").Trim().Replace(" at ", ", ");
        var en = CultureInfo.GetCultureInfo("en-US");
        DateTime d;
        if (!DateTime.TryParseExact(s, new[] { "MMM d, yyyy, htt", "MMM d, yyyy, h:mmtt" }, en, DateTimeStyles.None, out d))
        {
            if (!DateTime.TryParseExact(s + " " + now.Year, new[] { "MMM d, htt yyyy", "MMM d, h:mmtt yyyy" }, en, DateTimeStyles.None, out d))
                return DateTime.MinValue;
            if (d < now.AddDays(-180)) d = d.AddYears(1);
        }
        return d > now && d < now.AddDays(8) ? d : DateTime.MinValue;
    }

    // Fallback when the CLI gave no reset time: next Friday 12:00
    public static DateTime NextFriday(DateTime now)
    {
        var t = now.Date.AddDays(((int)DayOfWeek.Friday - (int)now.DayOfWeek + 7) % 7).AddHours(12);
        return t <= now ? t.AddDays(7) : t;
    }
}

// Progress bar with a tick at the even pace (100% spread over 7 days)
class Meter : FrameworkElement
{
    public double Value, Pace;
    public Brush Fill, Track, Tick;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, bar = h - 4, r = bar / 2;
        dc.DrawRoundedRectangle(Track, null, new Rect(0, 2, w, bar), r, r);
        double f = w * Math.Max(0, Math.Min(100, Value)) / 100;
        if (f > 0)
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 2, w, bar), r, r));
            dc.DrawRoundedRectangle(Fill, null, new Rect(0, 2, Math.Max(f, bar), bar), r, r);
            dc.Pop();
        }
        double x = Math.Round(Math.Max(1, Math.Min(w - 1, w * Pace / 100)));
        dc.DrawRectangle(Tick, null, new Rect(x - 1, 0, 2, h));
    }
}

class App : Application
{
    static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(30);   // every 10 min ended in HTTP 429
    static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);
    static readonly TimeSpan StaleAfter = TimeSpan.FromHours(2);
    static readonly CultureInfo Uk = CultureInfo.GetCultureInfo("uk-UA");
    static readonly Brush Good = Rgb(0x5F, 0xC9, 0x8A), Warn = Rgb(0xF2, 0xB1, 0x4B), Bad = Rgb(0xF2, 0x6D, 0x60), Grey = Rgb(0x8C, 0x8C, 0x94);

    readonly string stateFile;
    readonly bool poll, openCard;
    readonly State st;
    bool fetching;
    string lastError;
    DateTime nextTry = DateTime.MinValue;

    Window strip;
    TextBlock pctText, leftText;
    Meter meter;
    IntPtr hStrip;
    Native.WinEventProc hookProc;   // keeps the delegate alive for the hook

    Window card;
    DateTime cardClosedAt;
    TextBlock cPct, cLeft, cReset, cPace, cUpdated, cRefresh;
    Meter cMeter;
    StackPanel cExtras;

    static SolidColorBrush Rgb(byte r, byte g, byte b, byte a = 255)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    App(string dataDir, bool poll, bool openCard)
    {
        Directory.CreateDirectory(dataDir);
        stateFile = Path.Combine(dataDir, "state.txt");
        this.poll = poll;
        this.openCard = openCard;
        st = State.Load(stateFile);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    [STAThread]
    static int Main(string[] args)
    {
        string data = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        bool test = false, open = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--test" && i + 1 < args.Length) { data = args[++i]; test = true; }   // show a prepared state, never ask the CLI
            else if (args[i] == "--card") open = true;
        }
        bool first;
        using (var mutex = new Mutex(true, test ? "ClaudeLimitWidgetTest" : "ClaudeLimitWidget", out first))
        {
            if (!first) return 0;
            var app = new App(data, !test, open);
            app.Startup += delegate { app.Begin(); };
            app.Run();
        }
        return 0;
    }

    void Begin()
    {
        BuildStrip();
        strip.Show();
        hStrip = new WindowInteropHelper(strip).Handle;
        // Tool window that never takes focus: absent from Alt+Tab
        Native.SetWindowLong(hStrip, -20, Native.GetWindowLong(hStrip, -20) | 0x80 | 0x08000000);

        hookProc = delegate { Dispatcher.BeginInvoke(new Action(Place)); };
        Native.SetWinEventHook(3, 3, IntPtr.Zero, hookProc, 0, 0, 0);   // foreground changes: the taskbar may have come on top

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += delegate { Tick(); };
        timer.Start();
        Exit += delegate { Usage.KillRunning(); };
        Tick();
        if (openCard) ToggleCard();
    }

    // ---------- data ----------

    void Tick()
    {
        var now = DateTime.Now;
        bool due = now - st.FetchedAt >= PollEvery || (st.ResetAt != DateTime.MinValue && st.ResetAt <= now);
        if (due && now >= nextTry) StartFetch();
        Render(now);
        Place();
    }

    void StartFetch()
    {
        if (!poll || fetching || DateTime.Now < st.PausedUntil) return;
        fetching = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            var r = Usage.Fetch();
            Dispatcher.BeginInvoke(new Action(delegate { Apply(r); }));
        });
        Render(DateTime.Now);
    }

    void Apply(FetchResult r)
    {
        fetching = false;
        nextTry = DateTime.Now + RetryAfter;
        lastError = r.Ok ? null : r.Error;
        if (r.Ok)
        {
            st.Percent = r.Percent;
            st.Extras = r.Extras;
            st.FetchedAt = DateTime.Now;
            st.ResetAt = r.ResetAt != DateTime.MinValue ? r.ResetAt : Usage.NextFriday(DateTime.Now);
            st.PausedUntil = DateTime.MinValue;
        }
        else if (r.PauseSeconds > 0) st.PausedUntil = DateTime.Now.AddSeconds(r.PauseSeconds);
        st.Save(stateFile);
        Render(DateTime.Now);
    }

    // ---------- strip ----------

    static TextBlock Text(double size, FontWeight weight, Brush color)
    {
        return new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = size,
            FontWeight = weight,
            Foreground = color,
            VerticalAlignment = VerticalAlignment.Bottom
        };
    }

    static bool LightTaskbar()
    {
        object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        return v is int && (int)v == 1;
    }

    void BuildStrip()
    {
        pctText = Text(16, FontWeights.SemiBold, Brushes.White);
        leftText = Text(13, FontWeights.Normal, Brushes.White);
        leftText.HorizontalAlignment = HorizontalAlignment.Right;
        leftText.Margin = new Thickness(0, 0, 0, 1);
        meter = new Meter { Height = 9, Margin = new Thickness(0, 4, 0, 0) };

        var row = new Grid();
        row.Children.Add(pctText);
        row.Children.Add(leftText);
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(row);
        body.Children.Add(meter);

        // Alpha 1 is invisible but still receives the mouse
        var idle = Rgb(255, 255, 255, 1);
        var hover = Rgb(255, 255, 255, 26);
        var box = new Border { Background = idle, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 4, 0, 4), Child = body };

        strip = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            Width = 205,
            Height = 48,
            Left = st.Left,
            Title = "Claude Limit Widget",
            Content = box
        };
        box.MouseEnter += delegate { box.Background = hover; };
        box.MouseLeave += delegate { box.Background = idle; };

        // Drag moves it along the taskbar, a click without a drag opens the card
        double grab = 0, startLeft = 0;
        bool down = false, dragged = false;
        box.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
        {
            down = true; dragged = false;
            grab = e.GetPosition(strip).X; startLeft = strip.Left;
            box.CaptureMouse();
        };
        box.MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (!down) return;
            double x = strip.Left + e.GetPosition(strip).X - grab;
            if (!dragged && Math.Abs(x - startLeft) < 5) return;
            dragged = true;
            strip.Left = Math.Max(0, Math.Min(SystemParameters.PrimaryScreenWidth - strip.Width, x));
        };
        box.MouseLeftButtonUp += delegate
        {
            if (!down) return;
            down = false;
            box.ReleaseMouseCapture();
            if (dragged) { st.Left = strip.Left; st.Save(stateFile); }
            else ToggleCard();
        };

        var menu = new ContextMenu();
        var refresh = new MenuItem { Header = "Оновити зараз" };
        refresh.Click += delegate { StartFetch(); };
        var close = new MenuItem { Header = "Закрити віджет" };
        close.Click += delegate { Shutdown(); };
        menu.Items.Add(refresh);
        menu.Items.Add(close);
        box.ContextMenu = menu;
    }

    // Keep the strip on the taskbar and above it; step aside for full-screen apps
    void Place()
    {
        if (hStrip == IntPtr.Zero) return;
        bool hide = FullScreenApp();
        if (hide != (strip.Visibility != Visibility.Visible)) strip.Visibility = hide ? Visibility.Hidden : Visibility.Visible;
        if (hide) return;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double barH = screenH - SystemParameters.WorkArea.Bottom;
        if (barH < 30) barH = 48;
        if (strip.Height != barH) strip.Height = barH;
        if (strip.Top != screenH - barH) strip.Top = screenH - barH;
        if (!strip.ContextMenuOpen()) Native.SetWindowPos(hStrip, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }

    static bool FullScreenApp()
    {
        IntPtr h = Native.GetForegroundWindow();
        if (h == IntPtr.Zero) return false;
        string cls = Native.ClassOf(h);
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls.StartsWith("Windows.UI.Core") || cls == "XamlExplorerHostIslandWindow") return false;
        Native.RECT r, bar;
        // The taskbar's own rectangle is in the same physical pixels, so no DPI maths is needed
        if (!Native.GetWindowRect(h, out r) || !Native.GetWindowRect(Native.FindWindow("Shell_TrayWnd", null), out bar)) return false;
        return r.Left <= bar.Left && r.Top <= 0 && r.Right >= bar.Right && r.Bottom >= bar.Bottom && bar.Bottom > 0;
    }

    // ---------- card ----------

    static StackPanel Row(string label, out TextBlock value)
    {
        var p = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        p.Children.Add(Text(12, FontWeights.Normal, Rgb(0xA6, 0xA6, 0xAE)));
        ((TextBlock)p.Children[0]).Text = label;
        value = Text(15, FontWeights.SemiBold, Rgb(0xF4, 0xF4, 0xF6));
        value.TextWrapping = TextWrapping.Wrap;
        p.Children.Add(value);
        return p;
    }

    void ToggleCard()
    {
        if (card != null) { card.Close(); return; }
        // The click that closed the card (by taking focus away) must not open it again
        if ((DateTime.Now - cardClosedAt).TotalMilliseconds < 300) return;

        var title = Text(13, FontWeights.SemiBold, Rgb(0xD9, 0x77, 0x57));
        title.Text = "Тижневий ліміт Claude";
        cPct = Text(40, FontWeights.SemiBold, Brushes.White);
        var used = Text(14, FontWeights.Normal, Rgb(0xA6, 0xA6, 0xAE));
        used.Text = "використано";
        used.Margin = new Thickness(8, 0, 0, 8);
        var big = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        big.Children.Add(cPct);
        big.Children.Add(used);
        cMeter = new Meter { Height = 14, Margin = new Thickness(0, 4, 0, 2) };

        var body = new StackPanel();
        body.Children.Add(title);
        body.Children.Add(big);
        body.Children.Add(cMeter);
        body.Children.Add(Row("До обнулення", out cLeft));
        body.Children.Add(Row("Обнулення", out cReset));
        body.Children.Add(Row("Темп (риска на шкалі)", out cPace));
        cExtras = new StackPanel();
        body.Children.Add(cExtras);

        cUpdated = Text(12, FontWeights.Normal, Rgb(0xA6, 0xA6, 0xAE));
        cUpdated.TextWrapping = TextWrapping.Wrap;
        cUpdated.VerticalAlignment = VerticalAlignment.Center;
        cRefresh = Text(12, FontWeights.SemiBold, Rgb(0xF4, 0xF4, 0xF6));
        cRefresh.Text = "Оновити";
        var btn = new Border { Background = Rgb(255, 255, 255, 28), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, Child = cRefresh, VerticalAlignment = VerticalAlignment.Center };
        btn.MouseLeftButtonUp += delegate { StartFetch(); };
        var foot = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(btn, Dock.Right);
        foot.Children.Add(btn);
        foot.Children.Add(cUpdated);
        body.Children.Add(foot);

        var box = new Border
        {
            Background = Rgb(0x26, 0x26, 0x29),
            BorderBrush = Rgb(255, 255, 255, 30),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(16),
            Child = body,
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.45 }
        };
        card = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            Width = 332,
            SizeToContent = SizeToContent.Height,
            Title = "Claude Limit Widget - details",
            Content = box
        };
        card.SizeChanged += delegate { PlaceCard(); };
        card.Deactivated += delegate { if (card != null) card.Close(); };
        card.Closing += delegate { card = null; cardClosedAt = DateTime.Now; };
        card.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape && card != null) card.Close(); };
        Render(DateTime.Now);
        card.Show();
        PlaceCard();
        card.Activate();
    }

    void PlaceCard()
    {
        if (card == null) return;
        card.Left = Math.Max(-8, Math.Min(SystemParameters.PrimaryScreenWidth - card.ActualWidth + 8, strip.Left - 16));
        card.Top = strip.Top - card.ActualHeight + 8;
    }

    // ---------- render ----------

    static string Span(TimeSpan t)
    {
        if (t.TotalDays >= 1) return string.Format("{0}д {1}г {2}хв", (int)t.TotalDays, t.Hours, t.Minutes);
        if (t.TotalHours >= 1) return string.Format("{0}г {1}хв", t.Hours, t.Minutes);
        return string.Format("{0}хв", Math.Max(1, t.Minutes));
    }

    static string Age(TimeSpan t)
    {
        return t.TotalDays >= 1 ? (int)t.TotalDays + "д тому" : t.TotalHours >= 1 ? (int)t.TotalHours + "г тому" : (int)t.TotalMinutes + "хв тому";
    }

    static string Num(double v) { return v.ToString("0.#", Uk); }

    void Render(DateTime now)
    {
        // A percentage from before the last reset says nothing about this week
        bool valid = st.Percent.HasValue && st.ResetAt > now;
        DateTime reset = st.ResetAt > now ? st.ResetAt : Usage.NextFriday(now);
        TimeSpan left = reset - now, age = now - st.FetchedAt;
        double pace = Math.Max(0, Math.Min(100, 100 * (1 - left.TotalDays / 7)));
        double used = valid ? st.Percent.Value : 0;
        bool stale = valid && age >= StaleAfter;
        Brush color = !valid || stale ? Grey : used >= 90 ? Bad : used > pace ? Warn : Good;

        bool light = LightTaskbar();
        Brush ink = light ? Rgb(0x1B, 0x1B, 0x1B) : Rgb(0xFF, 0xFF, 0xFF);
        pctText.Text = valid ? Num(used) + "%" + (stale ? " · " + Age(age) : "") : "–%";
        pctText.FontSize = stale ? 12 : 16;
        pctText.Foreground = ink;
        leftText.Text = Span(left);
        leftText.Foreground = ink;
        SetMeter(meter, used, pace, color, light ? Rgb(0, 0, 0, 50) : Rgb(255, 255, 255, 60), ink);

        if (card == null) return;
        cPct.Text = valid ? Num(used) + "%" : "–%";
        SetMeter(cMeter, used, pace, color, Rgb(255, 255, 255, 40), Rgb(0xFF, 0xFF, 0xFF));
        cLeft.Text = Span(left);
        cReset.Text = reset.ToString("dddd, d MMMM, HH:mm", Uk);
        double diff = Math.Round(pace - used);
        cPace.Text = !valid ? "рівномірно було б " + Math.Round(pace) + "%"
            : diff >= 0 ? string.Format("запас {0}% (рівномірно було б {1}%)", diff, Math.Round(pace))
            : string.Format("випередження {0}% (рівномірно було б {1}%)", -diff, Math.Round(pace));
        cPace.Foreground = valid && !stale ? color : Rgb(0xF4, 0xF4, 0xF6);
        cExtras.Children.Clear();
        if (valid)
            foreach (var e in st.Extras)
            {
                TextBlock v;
                cExtras.Children.Add(Row(e.Name, out v));
                v.Text = Num(e.Percent) + "%";
            }
        string upd = st.FetchedAt == DateTime.MinValue ? "Ще не оновлювалось" : "Оновлено " + st.FetchedAt.ToString(age.TotalHours < 20 ? "HH:mm" : "dd.MM HH:mm", Uk);
        if (st.PausedUntil > now) upd += "\nСервер просить паузу до " + st.PausedUntil.ToString("HH:mm", Uk);
        else if (lastError != null && !fetching) upd += "\n" + lastError;
        cUpdated.Text = upd;
        cRefresh.Text = fetching ? "Оновлюю…" : "Оновити";
    }

    static void SetMeter(Meter m, double value, double pace, Brush fill, Brush track, Brush tick)
    {
        m.Value = value; m.Pace = pace; m.Fill = fill; m.Track = track; m.Tick = tick;
        m.InvalidateVisual();
    }
}

static class Ext
{
    public static bool ContextMenuOpen(this Window w)
    {
        var b = w.Content as FrameworkElement;
        return b != null && b.ContextMenu != null && b.ContextMenu.IsOpen;
    }
}
