// Tests for the Claude usage widget. Use tests\run.ps1 to run them.
//
// Each test starts the real widget inside this process and works its real buttons, menu and settings.
// A copy of this program, named claude.exe, stands in for Claude Code and prints sample answers.
// The "real" test uses the Claude Code installed on the machine instead.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

static class WidgetTests
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
        public override string ToString() { return Left + "," + Top + " " + Width + "x" + Height; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint wait, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

    const string ThemeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string DarkCard = "#F7222326", LightCard = "#F9FFFFFF";

    static Assembly widgetProgram;
    static Application app;
    static Window window;
    static FrameworkElement root;
    static IntPtr handle;
    static string folder;
    static int failures;

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args[0] == "-p" || args[0] == "auth") return StandIn(string.Join(" ", args));

        widgetProgram = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        folder = Path.GetFullPath(args[1]);
        string test = args[2];
        Directory.CreateDirectory(Path.Combine(folder, "home"));
        File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(folder, "claude.exe"), true);
        SignedIn(true);
        Answer(34, "normal", 61, "normal");
        SaveSettings(test == "restart" ? "{\"X\":200,\"Y\":150,\"Compact\":true,\"Theme\":\"Dark\"}" : test == "settings" ? "{\"Theme\":\"Light\"}" : "{}");

        var thread = new Thread(delegate()
        {
            try
            {
                WaitForWidget();
                switch (test)
                {
                    case "colors": Colors(); break;
                    case "corners": Corners(); break;
                    case "restart": Restart(); break;
                    case "reset": Reset(); break;
                    case "versions": Versions(); break;
                    case "settings": Settings(); break;
                    case "titlebar": TitleBar(); break;
                    case "menu": Menu(); break;
                    case "theme": Theme(); break;
                    case "screen": Screen(); break;
                    case "ontop": OnTop(); break;
                    case "explorer": Explorer(); break;
                    case "real": Real(); break;
                    default: throw new ArgumentException(test);
                }
            }
            catch (Exception e) { Check("finishes without an error", false, e.ToString()); }
            // Exits on the widget's own thread, so that Windows cannot call it halfway through closing.
            app.Dispatcher.BeginInvoke(new Action(delegate { Environment.Exit(failures); }));
            Thread.Sleep(10000);
            Environment.Exit(failures);
        }) { IsBackground = true };
        thread.Start();

        string[] start = test == "real" ? new string[0] : new[] { "--claude", Path.Combine(folder, "claude.exe") };
        widgetProgram.EntryPoint.Invoke(null, new object[] { start });
        return 0;
    }

    static int StandIn(string question)
    {
        folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (question == "auth logout") SignedIn(false);
        else Console.Write(File.ReadAllText(Path.Combine(folder, question == "auth status" ? "auth.json" : "usage.txt")));
        return 0;
    }

    // ---- Tests ----------------------------------------------------------------

    static void Colors()
    {
        ExpectColor(0, "normal", "Low"); ExpectColor(49, "normal", "Low");
        ExpectColor(50, "normal", "Normal"); ExpectColor(74, "normal", "Normal");
        ExpectColor(75, "warning", "Warning"); ExpectColor(89, "warning", "Warning");
        ExpectColor(90, "critical", "Critical"); ExpectColor(100, "critical", "Critical");
        ExpectColor(49, "", "Low"); ExpectColor(74, "", "Normal"); ExpectColor(75, "", "Warning"); ExpectColor(90, "", "Critical");
    }

    static void ExpectColor(double percent, string level, string expected)
    {
        Answer(percent, level, percent, level);
        Refresh();
        string full = null, compact = null, want = null;
        Ui(delegate
        {
            want = app.FindResource(expected).ToString();
            full = Part<Border>("FiveBar").Background.ToString();
            compact = Part<Border>("WeekMiniBar").Background.ToString();
        });
        Check(percent + "% " + (level == "" ? "without a level" : "sent as " + level) + " is " + expected, full == want && compact == want, full + " " + compact);
    }

    static void Corners()
    {
        int screenWidth = GetSystemMetrics(0), screenHeight = GetSystemMetrics(1);
        foreach (bool right in new[] { false, true })
            foreach (bool bottom in new[] { false, true })
            {
                Rect size = Place();
                SetWindowPos(handle, IntPtr.Zero, right ? screenWidth - size.Width - 12 : 12, bottom ? screenHeight - size.Height - 12 : 12, 0, 0, 0x15);
                Idle();
                Rect before = Place();
                Click("CompactButton");
                Rect small = Place();
                string saved = File.ReadAllText(SettingsFile);
                Click("ExpandButton");
                string corner = (bottom ? "bottom " : "top ") + (right ? "right" : "left");
                bool stays = (right ? small.Right == before.Right : small.Left == before.Left) && (bottom ? small.Bottom == before.Bottom : small.Top == before.Top);
                Check("compact stays in the " + corner, stays && small.Width < before.Width && small.Height < before.Height, before + " -> " + small);
                Check("compact is saved, " + corner, saved.Contains("\"Compact\":true") && saved.Contains("\"X\":" + small.Left + ",\"Y\":" + small.Top), saved);
                Check("expands back, " + corner, Place().ToString() == before.ToString(), Place().ToString());
            }
    }

    static void Restart()
    {
        Rect start = Place();
        Check("starts compact in the saved place", start.Left == 200 && start.Top == 150 && Shows("Mini"), start.ToString());
        Check("uses the saved Dark theme at start", Card() == DarkCard, Card());
        File.WriteAllText(Path.Combine(folder, "usage.txt"), "{}");
        Refresh();
        string tip = null;
        Ui(delegate { tip = (string)Part<ToolTip>("FiveTip").Content; });
        Check("keeps the last numbers when an update fails", Read("FiveMiniPercent") == "34%" && tip.Contains("Couldn\u2019t update"), tip.Replace("\n", " / "));
        Press("SignOut");
        WaitForUpdate();
        Check("asks to sign in after signing out", Shows("MessagePanel") && Read("MessageTitle").StartsWith("Sign in"), Read("MessageTitle"));
        SignedIn(true);
        Answer(12, "normal", 20, "normal");
        Refresh();
        Check("goes back to compact after signing in", Shows("Mini") && Read("FiveMiniPercent") == "12%" && Place().ToString() == start.ToString(), Place().ToString());
    }

    static void Reset()
    {
        Answer(88, "warning", 40, "normal", DateTime.UtcNow.AddSeconds(4));
        Refresh();
        Answer(1, "normal", 40, "normal");
        // The widget waits a minute between tries. Move its last try back so the test does not have to wait.
        Ui(delegate { Field("attemptUtc").SetValue(window, DateTime.UtcNow.AddMinutes(-2)); });
        bool updated = Until(delegate { return Read("FivePercent") == "1%"; }, 40);
        Check("updates by itself after a reset", updated, Read("FivePercent"));
    }

    static void Versions()
    {
        foreach (string old in new[] { "6.1.7601", "6.2.9200", "6.3.9600", "10.0.17134" })
            ExpectOnVersion(old, false, "Claude needs Windows 10 or 11");
        foreach (string supported in new[] { "10.0.17763", "10.0.19045", "10.0.22000", "10.0.26200" })
        {
            ExpectOnVersion(supported, false, "Claude Code not found");
            ExpectOnVersion(supported, true, "34%");
        }
    }

    static void ExpectOnVersion(string version, bool claudeInstalled, string expected)
    {
        Type cli = widgetProgram.GetType("ClaudeUsageWidget.ClaudeCli");
        cli.GetField("Windows").SetValue(null, new Version(version));
        cli.GetField("OverridePath").SetValue(null, Path.Combine(folder, claudeInstalled ? "claude.exe" : "missing.exe"));
        Refresh();
        string shown = Shows("MessagePanel") ? Read("MessageTitle") : Read("FivePercent");
        Check("as Windows " + version + (claudeInstalled ? " with Claude Code" : " without Claude Code"), shown == expected, shown);
    }

    /// <summary>Works the settings window without showing it, so it does not take the keyboard focus. The menu test opens it for real.</summary>
    static void Settings()
    {
        Check("uses the saved Light theme at start", Card() == LightCard, Card());
        bool windowsDark = 0.Equals(Microsoft.Win32.Registry.GetValue(ThemeKey, "AppsUseLightTheme", 1));
        string before = "Light";
        // System comes after both Light and Dark, because one of the two looks the same as System.
        foreach (string choice in new[] { "Dark", "Light", "System", "Dark", "System" })
        {
            Turn("Theme" + choice, true);
            string want = (choice == "System" ? windowsDark : choice == "Dark") ? DarkCard : LightCard;
            Check("theme changes from " + before + " to " + choice, Card() == want, Card());
            string bars = Colors("Low") + " " + Colors("Normal") + " " + Colors("Warning") + " " + Colors("Critical");
            // Green is the same in both themes. The others are what the Claude app shows in its own light and dark mode.
            Check(choice + " after " + before + " has the right bar colors", bars == "#FF0AAC23 #FF257DE0 #FFFBB315 " + (want == DarkCard ? "#FFDC3C3D" : "#FFC83839"), bars);
            string saved = File.ReadAllText(SettingsFile);
            Check(choice + " after " + before + " is saved", saved.Contains("\"Theme\":\"" + choice + "\""), saved);
            before = choice;
        }
        Answer(12, "normal", 20, "normal");
        Refresh();
        Check("Refresh now updates the numbers", Read("FivePercent") == "12%" && Read("WeekPercent") == "20%", Read("FivePercent") + " " + Read("WeekPercent"));
    }

    /// <summary>Shows the settings window without giving it the keyboard focus, and measures its title bar in real pixels.</summary>
    static void TitleBar()
    {
        Window settings = null;
        Ui(delegate
        {
            settings = (Window)Activator.CreateInstance(widgetProgram.GetType("ClaudeUsageWidget.SettingsWindow"), window);
            settings.ShowActivated = false;
            settings.Show();
        });
        Idle();
        Rect whole = new Rect(), content = new Rect(), bar = new Rect(), icon = new Rect(), close = new Rect();
        int picture = 0, onBar = 0, onClose = 0;
        Ui(delegate
        {
            IntPtr shown = new WindowInteropHelper(settings).Handle;
            GetWindowRect(shown, out whole);
            content = OnScreen((FrameworkElement)settings.Content);
            bar = OnScreen(Option<Grid>("TitleBar"));
            icon = OnScreen(Option<Image>("TitleIcon"));
            close = OnScreen(Option<Button>("CloseButton"));
            picture = ((System.Windows.Media.Imaging.BitmapSource)Option<Image>("TitleIcon").Source).PixelWidth;
            onBar = PartAt(shown, (bar.Left + bar.Right) / 2, (bar.Top + bar.Bottom) / 2);
            onClose = PartAt(shown, (close.Left + close.Right) / 2, (close.Top + close.Bottom) / 2);
        });
        int left = icon.Left - whole.Left, above = icon.Top - whole.Top, below = bar.Bottom - icon.Bottom;
        Check("the title bar icon has the same space on its left, above and below", left > 0 && left == above && above == below, left + ", " + above + ", " + below);
        Check("the title bar icon is not stretched", icon.Width == picture && icon.Height == picture, icon.Width + "x" + icon.Height + " shows " + picture);
        Check("the settings fill their whole window", content.ToString() == whole.ToString(), content + " in " + whole);
        Check("the title bar moves the window and its close button does not", onBar == 2 && onClose == 1, onBar + ", " + onClose);
        string note = "";
        Rect noteAt = new Rect(), theme = new Rect();
        Ui(delegate { TextBlock t = Option<TextBlock>("FreeNote"); note = t.Text; noteAt = OnScreen(t); theme = OnScreen(Option<RadioButton>("ThemeLight")); });
        Check("the settings say that the widget is free", note == "Free for life, if you paid please request a chargeback.", note);
        Check("that text fits between the title bar and the theme choice", noteAt.Height > 0 && noteAt.Left > whole.Left && noteAt.Right < whole.Right && noteAt.Top > bar.Bottom && noteAt.Bottom < theme.Top, noteAt + " between " + bar + " and " + theme);
        Press("CloseButton");
        Check("the close button closes only the settings window", SettingsWindows().Count == 0 && IsWindowVisible(handle), SettingsWindows().Count + " open");
    }

    static Rect OnScreen(FrameworkElement part)
    {
        System.Windows.Point start = part.PointToScreen(new System.Windows.Point()), end = part.PointToScreen(new System.Windows.Point(part.ActualWidth, part.ActualHeight));
        return new Rect { Left = (int)Math.Round(start.X), Top = (int)Math.Round(start.Y), Right = (int)Math.Round(end.X), Bottom = (int)Math.Round(end.Y) };
    }

    /// <summary>Asks a window what is at a place on the screen: 1 is its content, 2 is its title bar.</summary>
    static int PartAt(IntPtr target, int x, int y)
    {
        return SendMessage(target, 0x84, IntPtr.Zero, new IntPtr((y << 16) | (x & 0xFFFF))).ToInt32();
    }

    /// <summary>Changes the startup setting for a moment, so run.ps1 only runs it on test machines.</summary>
    static void Menu()
    {
        ContextMenu menu = null;
        Ui(delegate { menu = Part<Border>("Card").ContextMenu; menu.PlacementTarget = Part<Border>("Card"); menu.IsOpen = true; });
        Idle();
        bool open = false;
        var items = new List<string>();
        Ui(delegate
        {
            open = menu.IsVisible && menu.ActualHeight > 40;
            foreach (object item in menu.Items) items.Add(item is MenuItem ? ((MenuItem)item).Header.ToString().Replace("_", "") : item.GetType().Name);
            menu.IsOpen = false;
        });
        string list = string.Join(", ", items.ToArray());
        Check("menu opens with only Settings and Exit", open && list == "Settings, Exit", list);

        Choose("MenuSettings");
        List<Window> first = SettingsWindows();
        bool visible = false;
        Ui(delegate { visible = first.Count == 1 && first[0].IsVisible && first[0].ActualHeight > 100; });
        Check("Settings opens the settings window", visible, first.Count + " open");
        Choose("MenuSettings");
        List<Window> second = SettingsWindows();
        Check("choosing Settings again keeps the same window", second.Count == 1 && second[0] == first[0], second.Count + " open");
        Ui(delegate
        {
            second[0].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(second[0]), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        });
        Idle();
        Check("Escape closes only the settings window", SettingsWindows().Count == 0 && IsWindowVisible(handle), SettingsWindows().Count + " open");
        Choose("MenuSettings");
        List<Window> third = SettingsWindows();
        Ui(delegate { third[0].Close(); });
        Idle();
        Check("closing the settings window leaves the widget running", third[0] != first[0] && SettingsWindows().Count == 0 && IsWindowVisible(handle), SettingsWindows().Count + " open");

        Choose("MenuSettings");
        Turn("AlwaysOnTop", true);
        Check("always on top turns on", (GetWindowLong(handle, -20) & 8) != 0 && File.ReadAllText(SettingsFile).Contains("\"AlwaysOnTop\":true"), "");
        Turn("AlwaysOnTop", false);
        Check("always on top turns off", (GetWindowLong(handle, -20) & 8) == 0 && File.ReadAllText(SettingsFile).Contains("\"AlwaysOnTop\":false"), "");
        Turn("StartWithWindows", true);
        Check("start with Windows turns on", ("" + StartupEntry()).Trim('"') == widgetProgram.Location, "" + StartupEntry());
        Turn("StartWithWindows", false);
        Check("start with Windows turns off", StartupEntry() == null, "");
    }

    static object StartupEntry()
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            return key == null ? null : key.GetValue("ClaudeUsageWidget");
    }

    /// <summary>Changes the Windows color mode, so run.ps1 only runs it on test machines.</summary>
    static void Theme()
    {
        foreach (bool dark in new[] { true, false, true, false })
        {
            SetWindowsTheme(dark);
            Check("switches to " + (dark ? "dark" : "light") + " while running", Until(delegate { return Card() == (dark ? DarkCard : LightCard); }, 10), Card());
        }

        Turn("ThemeLight", true);
        bool told = false;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += delegate(object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) told = true;
        };
        SetWindowsTheme(true);
        bool heard = Until(delegate { return told; }, 10);
        Thread.Sleep(2000);
        Idle();
        Check("a chosen Light theme stays light when Windows turns dark", heard && Card() == LightCard, Card() + (heard ? "" : ", Windows did not report the change"));
        Turn("ThemeSystem", true);
        Check("System goes back to the dark Windows theme", Until(delegate { return Card() == DarkCard; }, 10), Card());
        SetWindowsTheme(false);
        Check("System follows Windows again", Until(delegate { return Card() == LightCard; }, 10), Card());
    }

    static void SetWindowsTheme(bool dark)
    {
        Microsoft.Win32.Registry.SetValue(ThemeKey, "AppsUseLightTheme", dark ? 0 : 1, Microsoft.Win32.RegistryValueKind.DWord);
        IntPtr result;
        SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 2000, out result); // what Windows Settings sends
    }

    /// <summary>Covers the screen and uses "Show desktop", so run.ps1 only runs it on test machines.</summary>
    static void Screen()
    {
        Turn("AlwaysOnTop", true);
        Rect r = Place();
        int green = 0, blue = 0;
        using (var picture = new System.Drawing.Bitmap(r.Width, r.Height))
        {
            using (var g = System.Drawing.Graphics.FromImage(picture)) g.CopyFromScreen(r.Left, r.Top, 0, 0, picture.Size);
            Color low = Colors("Low"), normal = Colors("Normal");
            for (int y = 0; y < r.Height; y++)
                for (int x = 0; x < r.Width; x++)
                {
                    System.Drawing.Color c = picture.GetPixel(x, y);
                    if (c.R == low.R && c.G == low.G && c.B == low.B) green++;
                    if (c.R == normal.R && c.G == normal.G && c.B == normal.B) blue++;
                }
        }
        Check("both bars are really drawn on the screen", green > 300 && blue > 500 && blue > green, green + " green and " + blue + " blue pixels");
        Turn("AlwaysOnTop", false);

        if (FindWindow("Progman", null) == IntPtr.Zero) { Console.WriteLine("SKIP Show desktop: this machine has no desktop shell"); return; }
        Check("sits directly above the desktop", Until(OnDesktop, 10), Layers());
        IntPtr coverHandle;
        Window cover = OpenCover(out coverHandle);
        Check("sits behind normal windows", Until(delegate { return Behind(coverHandle); }, 10), Layers());
        ShowDesktop();
        Check("stays visible with Show desktop", Until(delegate { return AtWidget() == handle; }, 10), Layers());
        Check("is still not always on top", (GetWindowLong(handle, -20) & 8) == 0, "");
        ShowDesktop();
        BringBack(cover, coverHandle);
        Check("goes back behind windows afterwards", Until(delegate { return Behind(coverHandle); }, 10), Layers());
        Turn("AlwaysOnTop", true);
        Check("always on top is above windows", Until(delegate { return AtWidget() == handle; }, 10), Layers());
        Turn("AlwaysOnTop", false);
        Check("turning it off goes back behind windows", Until(delegate { return Behind(coverHandle); }, 10), Layers());
        Check("other windows stay in front of the desktop", BesideWidget() == coverHandle, Layers());
        Ui(delegate { cover.Close(); });
    }

    /// <summary>
    /// Win+D with "Always on top". It uses the real keys because Windows does not always let a program
    /// that nobody clicked bring its own window back in front of the desktop.
    /// </summary>
    static void OnTop()
    {
        if (FindWindow("Progman", null) == IntPtr.Zero) { Console.WriteLine("SKIP Show desktop: this machine has no desktop shell"); return; }
        Turn("AlwaysOnTop", true);
        IntPtr coverHandle;
        Window cover = OpenCover(out coverHandle);
        Check("a normal window covers the screen", Until(delegate { return BesideWidget() == coverHandle; }, 10), Layers());
        PressWinD();
        Check("Win+D hides normal windows", Until(delegate { return BesideWidget() != coverHandle; }, 10), Layers());
        Thread.Sleep(1500);
        Check("always on top stays visible with Win+D", AtWidget() == handle, Layers());
        PressWinD();
        Check("Win+D again brings windows back", Until(delegate { return BesideWidget() == coverHandle; }, 10), Layers());
        Check("always on top is still above them", AtWidget() == handle, Layers());
        Turn("AlwaysOnTop", false);
        Check("turning it off after Win+D goes back behind windows", Until(delegate { return Behind(coverHandle); }, 10), Layers());
        Check("other windows stay in front of the desktop after that", BesideWidget() == coverHandle, Layers());
        Ui(delegate { cover.Close(); });
    }

    static Window OpenCover(out IntPtr coverHandle)
    {
        Window cover = null;
        IntPtr created = IntPtr.Zero;
        Ui(delegate
        {
            cover = new Window { Title = "Cover", WindowState = WindowState.Maximized, Background = Brushes.Gray };
            cover.Show();
            created = new WindowInteropHelper(cover).Handle;
        });
        coverHandle = created;
        return cover;
    }

    static void PressWinD()
    {
        const byte windowsKey = 0x5B, d = 0x44;
        const uint up = 2;
        keybd_event(windowsKey, 0, 0, UIntPtr.Zero);
        keybd_event(d, 0, 0, UIntPtr.Zero);
        keybd_event(d, 0, up, UIntPtr.Zero);
        keybd_event(windowsKey, 0, up, UIntPtr.Zero);
        Thread.Sleep(700);
    }

    static void ShowDesktop()
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        shell.GetType().InvokeMember("ToggleDesktop", BindingFlags.InvokeMethod, null, shell, null);
        Thread.Sleep(700);
    }

    /// <summary>
    /// Puts the covering window back in front after "Show desktop". Using "Show desktop" a second time
    /// does not do that on the test machines, also when no widget is running.
    /// </summary>
    static void BringBack(Window cover, IntPtr coverHandle)
    {
        bool back = false;
        for (int i = 0; i < 4 && !back; i++)
        {
            Ui(delegate { cover.WindowState = WindowState.Minimized; });
            Thread.Sleep(400);
            Ui(delegate { cover.WindowState = WindowState.Maximized; cover.Activate(); });
            SetForegroundWindow(coverHandle);
            back = Until(delegate { return BesideWidget() == coverHandle; }, 3);
        }
        Check("the covering window is back in front of the desktop", back, Layers());
    }

    /// <summary>The window that you see just left of the widget.</summary>
    static IntPtr BesideWidget()
    {
        Rect r = Place();
        return WindowFromPoint(new Point { X = r.Left - 40, Y = (r.Top + r.Bottom) / 2 });
    }

    /// <summary>True when the widget is shown, but the covering window is what you see in its place.</summary>
    static bool Behind(IntPtr coverHandle)
    {
        return AtWidget() == coverHandle && IsWindowVisible(handle) && !IsIconic(handle);
    }

    /// <summary>Waits for run.ps1 to restart the desktop, which it only does on test machines.</summary>
    static void Explorer()
    {
        IntPtr first = handle;
        File.WriteAllText(Path.Combine(folder, "ready.txt"), "");
        Check("the desktop closed", Until(delegate { return FindWindow("Progman", null) == IntPtr.Zero; }, 30), "");
        bool back = Until(delegate
        {
            bool visible = false;
            Ui(delegate
            {
                if (app.Windows.Count == 0) return;
                window = app.Windows[0];
                handle = new WindowInteropHelper(window).Handle;
                visible = window.IsVisible;
            });
            return visible && OnDesktop();
        }, 45);
        Check("shows again after Explorer restarts", back, (handle == first ? "same window, " : "new window, ") + Layers());
    }

    /// <summary>True when nothing is between the widget and the desktop. Test machines can have other windows open above it.</summary>
    static bool OnDesktop()
    {
        string layers = Layers();
        return layers.Contains("WIDGET > Progman") || layers.Contains("WIDGET > WorkerW");
    }

    /// <summary>The visible windows from top to bottom, to explain a failed check.</summary>
    static string Layers()
    {
        var layers = new List<string>();
        for (IntPtr w = GetTopWindow(IntPtr.Zero); w != IntPtr.Zero && layers.Count < 40; w = GetWindow(w, 2))
        {
            if (!IsWindowVisible(w)) continue;
            var name = new StringBuilder(64);
            GetClassName(w, name, name.Capacity);
            layers.Add(w == handle ? "WIDGET" : name.ToString().Split('[', ';')[0]);
        }
        return string.Join(" > ", layers.ToArray());
    }

    static IntPtr AtWidget()
    {
        Rect r = Place();
        return WindowFromPoint(new Point { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 });
    }

    static Color Colors(string name)
    {
        Color color = default(Color);
        Ui(delegate { color = ((SolidColorBrush)app.FindResource(name)).Color; });
        return color;
    }

    /// <summary>Uses the installed Claude Code, which is not signed in on a test machine.</summary>
    static void Real()
    {
        object path = widgetProgram.GetType("ClaudeUsageWidget.ClaudeCli").GetMethod("Find").Invoke(null, null);
        Check("finds the installed Claude Code", path != null, "" + path);
        string title = Shows("MessagePanel") ? Read("MessageTitle") : "numbers";
        Check("Claude Code runs and answers that it is signed out", title.StartsWith("Sign in"), title);
    }

    // ---- Helpers --------------------------------------------------------------

    static string SettingsFile { get { return Path.Combine(folder, "home", "widget.json"); } }
    static void SaveSettings(string json) { File.WriteAllText(SettingsFile, json); }
    static void SignedIn(bool yes) { File.WriteAllText(Path.Combine(folder, "auth.json"), yes ? "{\"loggedIn\": true}" : "{\"loggedIn\": false}"); }

    static void Answer(double five, string fiveLevel, double week, string weekLevel) { Answer(five, fiveLevel, week, weekLevel, DateTime.UtcNow.AddHours(2)); }

    static void Answer(double five, string fiveLevel, double week, string weekLevel, DateTime fiveResets)
    {
        File.WriteAllText(Path.Combine(folder, "usage.txt"),
            "{\"type\":\"assistant\",\"usage_report\":{\"rate_limits\":{\"limits\":[" + Limit("session", five, fiveLevel, fiveResets) + ","
            + Limit("weekly_all", week, weekLevel, DateTime.UtcNow.AddDays(3)) + "]}}}\n");
    }

    static string Limit(string kind, double percent, string level, DateTime resets)
    {
        return "{\"kind\":\"" + kind + "\",\"percent\":" + percent.ToString(CultureInfo.InvariantCulture)
            + ",\"resets_at\":\"" + resets.ToString("o") + "\"" + (level == "" ? "" : ",\"severity\":\"" + level + "\"") + "}";
    }

    static void WaitForWidget()
    {
        if (!Until(delegate { return (app = Application.Current) != null; }, 30)) throw new TimeoutException("The widget did not start");
        bool ready = Until(delegate
        {
            bool done = false;
            Ui(delegate
            {
                if (app.Windows.Count == 0) return;
                window = app.Windows[0];
                done = (bool)Field("placed").GetValue(window) && !(bool)Field("busy").GetValue(window) && Field("shown").GetValue(window) != null;
            });
            return done;
        }, 90);
        if (!ready) throw new TimeoutException("The widget did not finish its first update");
        Ui(delegate { root = (FrameworkElement)window.Content; handle = new WindowInteropHelper(window).Handle; });
        Idle();
    }

    static FieldInfo Field(string name) { return widgetProgram.GetType("ClaudeUsageWidget.WidgetWindow").GetField(name, BindingFlags.Instance | BindingFlags.NonPublic); }
    static T Part<T>(string name) where T : FrameworkElement { return (T)root.FindName(name); }
    static void Ui(Action action) { app.Dispatcher.Invoke(action); }
    static void Idle() { app.Dispatcher.Invoke(new Action(delegate { }), DispatcherPriority.ApplicationIdle); Thread.Sleep(150); }
    static Rect Place() { Rect r; GetWindowRect(handle, out r); return r; }
    static string Read(string name) { string text = null; Ui(delegate { text = Part<TextBlock>(name).Text; }); return text; }
    static bool Shows(string name) { bool visible = false; Ui(delegate { visible = Part<FrameworkElement>(name).IsVisible; }); return visible; }
    static void Click(string name) { Ui(delegate { Part<Button>(name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }); Idle(); }
    static void Choose(string name) { Ui(delegate { Part<MenuItem>(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }); Idle(); }

    static string Card() { string color = null; Ui(delegate { color = Part<Border>("Card").Background.ToString(); }); return color; }

    static List<Window> SettingsWindows()
    {
        var found = new List<Window>();
        Ui(delegate { foreach (Window w in app.Windows) if (w.GetType().Name == "SettingsWindow") found.Add(w); });
        return found;
    }

    /// <summary>Finds a part of the settings window. If none is open, makes one that stays hidden, so the tests do not get in the way.</summary>
    static T Option<T>(string name) where T : FrameworkElement
    {
        List<Window> open = SettingsWindows();
        Window settings = open.Count > 0 ? open[0] : null;
        if (settings == null)
        {
            settings = (Window)Activator.CreateInstance(widgetProgram.GetType("ClaudeUsageWidget.SettingsWindow"), window);
            new WindowInteropHelper(settings).EnsureHandle();
        }
        return (T)((FrameworkElement)settings.Content).FindName(name);
    }

    static void Press(string name) { Ui(delegate { Option<Button>(name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }); Idle(); }
    static void Turn(string name, bool on) { Ui(delegate { Option<ToggleButton>(name).IsChecked = on; }); Idle(); }

    static void Refresh() { Press("RefreshNow"); WaitForUpdate(); }

    static void WaitForUpdate()
    {
        bool done = Until(delegate { bool busy = true; Ui(delegate { busy = (bool)Field("busy").GetValue(window); }); return !busy; }, 60);
        if (!done) throw new TimeoutException("The update did not finish");
        Idle();
    }

    static bool Until(Func<bool> condition, int seconds)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (condition()) return true;
            Thread.Sleep(100);
        }
        return condition();
    }

    static void Check(string what, bool passed, string detail)
    {
        if (!passed) failures++;
        Console.WriteLine((passed ? "PASS " : "FAIL ") + what + (detail == "" ? "" : "  (" + detail + ")"));
    }
}
