// Claude usage widget: shows the 5-hour and weekly plan limits on the desktop.
//
// It never reads or stores a Claude login itself. It runs the official Claude Code
// program (the copy inside the Claude desktop app) with the /usage command, which
// uses no tokens, and reads the documented "usage_report" field from the output:
// https://code.claude.com/docs/en/agent-sdk/typescript#sdkusagereport

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("Claude usage widget")]
[assembly: AssemblyProduct("Claude usage widget")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace ClaudeUsageWidget
{
    enum FetchState { Ok, SignedOut, NotFound, OldWindows, Failed }

    class Limit
    {
        public double Percent;
        public DateTime? ResetsUtc;
        public string Severity;
    }

    class FetchResult
    {
        public FetchState State;
        public Limit FiveHour;
        public Limit Weekly;
    }

    /// <summary>Runs the official Claude Code program and reads its answers.</summary>
    static class ClaudeCli
    {
        const string UsageArgs =
            "-p \"/usage\" --output-format stream-json --verbose --no-session-persistence --safe-mode --strict-mcp-config --tools \"\"";

        public static string OverridePath;

        // Claude Code needs Windows 10 version 1809 (build 17763) or newer:
        // https://code.claude.com/docs/en/setup#system-requirements
        static readonly Version OldestWindows = new Version(10, 0, 17763);
        public static Version Windows = Environment.OSVersion.Version;

        public static string Find()
        {
            if (OverridePath != null) return File.Exists(OverridePath) ? OverridePath : null;

            // The desktop app keeps each version in its own folder, so look again every time.
            var roots = new List<string>();
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            try
            {
                if (Directory.Exists(data))
                    roots.AddRange(Directory.GetDirectories(data).Select(d => Path.Combine(d, "claude-code")));
            }
            catch (Exception) { }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code"));
            // Windows can redirect a packaged app's roaming folder to here.
            string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            try
            {
                if (Directory.Exists(packages))
                    roots.AddRange(Directory.GetDirectories(packages, "Claude_*").Select(d => Path.Combine(d, "LocalCache", "Roaming", "Claude", "claude-code")));
            }
            catch (Exception) { }

            var found = new List<FileInfo>();
            foreach (string root in roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string version in Directory.GetDirectories(root))
                    {
                        AddIfExists(found, Path.Combine(version, "claude.exe"));
                        foreach (string build in Directory.GetDirectories(version))
                            AddIfExists(found, Path.Combine(build, "claude.exe"));
                    }
                }
                catch (Exception) { }
            }
            if (found.Count > 0) return found.OrderByDescending(f => f.LastWriteTimeUtc).First().FullName;

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string native = Path.Combine(home, ".local", "bin", "claude.exe");
            if (File.Exists(native)) return native;
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    if (dir.Trim().Length == 0) continue;
                    string path = Path.Combine(dir.Trim().Trim('"'), "claude.exe");
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        static void AddIfExists(List<FileInfo> list, string path)
        {
            if (File.Exists(path)) list.Add(new FileInfo(path));
        }

        public static FetchResult Fetch()
        {
            FetchResult result = TryFetch();
            bool noAnswer = result.State == FetchState.NotFound || result.State == FetchState.Failed;
            if (noAnswer && Windows < OldestWindows) result.State = FetchState.OldWindows;
            return result;
        }

        static FetchResult TryFetch()
        {
            string exe = Find();
            if (exe == null) return new FetchResult { State = FetchState.NotFound };
            try
            {
                FetchResult usage = ParseUsage(Run(exe, UsageArgs));
                if (usage != null) return usage;
                return new FetchResult { State = IsSignedOut(Run(exe, "auth status")) ? FetchState.SignedOut : FetchState.Failed };
            }
            catch (Exception)
            {
                return new FetchResult { State = FetchState.Failed };
            }
        }

        public static void SignOut()
        {
            string exe = Find();
            if (exe != null) Run(exe, "auth logout");
        }

        /// <summary>Opens Claude's own sign-in in its own console window and waits for it to close.</summary>
        public static void SignIn()
        {
            string exe = Find();
            if (exe == null) return;
            var info = new ProcessStartInfo(exe, "auth login --claudeai") { UseShellExecute = false, WorkingDirectory = Paths.ClaudeConfig };
            using (Process p = Process.Start(info)) p.WaitForExit();
        }

        static string Run(string exe, string args)
        {
            var info = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Paths.ClaudeConfig
            };
            using (Process p = Process.Start(info))
            {
                p.StandardInput.Close();
                Task<string> output = p.StandardOutput.ReadToEndAsync();
                Task<string> errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(45000))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    throw new TimeoutException();
                }
                Task.WaitAll(new Task[] { output, errors }, 5000);
                return output.IsCompleted ? output.Result : "";
            }
        }

        static Dictionary<string, object> ParseObject(string json)
        {
            try { return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.DeserializeObject(json) as Dictionary<string, object>; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        static object Get(object source, string key)
        {
            var map = source as Dictionary<string, object>;
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        static bool IsSignedOut(string json)
        {
            return false.Equals(Get(ParseObject(json), "loggedIn"));
        }

        static FetchResult ParseUsage(string output)
        {
            foreach (string line in output.Split('\n'))
            {
                if (line.IndexOf("\"usage_report\"", StringComparison.Ordinal) < 0) continue;
                var limits = Get(Get(Get(ParseObject(line), "usage_report"), "rate_limits"), "limits") as IEnumerable;
                if (limits == null) continue;

                var result = new FetchResult { State = FetchState.Ok };
                foreach (object row in limits)
                {
                    string kind = Get(row, "kind") as string;
                    if (kind == "session") result.FiveHour = ReadLimit(row);
                    else if (kind == "weekly_all") result.Weekly = ReadLimit(row);
                }
                if (result.FiveHour != null || result.Weekly != null) return result;
            }
            return null;
        }

        static Limit ReadLimit(object row)
        {
            object percent = Get(row, "percent");
            if (percent == null) return null;
            var limit = new Limit
            {
                Percent = Math.Max(0, Convert.ToDouble(percent, CultureInfo.InvariantCulture)),
                Severity = Get(row, "severity") as string
            };
            DateTimeOffset resets;
            if (DateTimeOffset.TryParse(Get(row, "resets_at") as string, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out resets))
                limit.ResetsUtc = resets.UtcDateTime;
            return limit;
        }
    }

    static class Paths
    {
        public static string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude-usage-widget");
        // Claude Code keeps the widget's sign-in here, apart from any other Claude Code setup.
        public static string ClaudeConfig { get { return Path.Combine(Home, "claude"); } }
        public static string Settings { get { return Path.Combine(Home, "widget.json"); } }
    }

    class Settings
    {
        public int? X { get; set; }
        public int? Y { get; set; }
        public bool AlwaysOnTop { get; set; }
        public bool Compact { get; set; }
        public string Theme { get; set; } // "Light", "Dark", or anything else to follow Windows

        public static Settings Load()
        {
            try { return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(Paths.Settings)) ?? new Settings(); }
            catch (Exception) { return new Settings(); }
        }

        public void Save()
        {
            try { File.WriteAllText(Paths.Settings, new JavaScriptSerializer().Serialize(this)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "ClaudeUsageWidget";

        static string Command { get { return "\"" + Assembly.GetExecutingAssembly().Location + "\""; } }

        public static bool Enabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && key.GetValue(Name) != null;
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(Name, Command);
                    else key.DeleteValue(Name, false);
                }
            }
        }

        /// <summary>Keeps the entry pointing at this file after it has been moved.</summary>
        public static void Repair()
        {
            if (Enabled) Enabled = true;
        }
    }

    static class Native
    {
        public const int WM_WINDOWPOSCHANGING = 0x0046;
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1), HWND_NOTOPMOST = new IntPtr(-2);
        const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint which);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public RECT Monitor, Work; public uint Flags; }

        /// <summary>
        /// When the window changes size, keeps the edges nearest to the screen's own edges in place,
        /// so a widget in the bottom right corner grows up and to the left, not off the screen.
        /// </summary>
        public static void KeepNearestEdges(IntPtr hwnd, ref WINDOWPOS pos)
        {
            RECT now;
            var screen = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetWindowRect(hwnd, out now) || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref screen)) return;
            bool right = now.Left + now.Right > screen.Monitor.Left + screen.Monitor.Right;
            bool bottom = now.Top + now.Bottom > screen.Monitor.Top + screen.Monitor.Bottom;
            pos.x = right ? now.Right - pos.cx : now.Left;
            pos.y = bottom ? now.Bottom - pos.cy : now.Top;
            pos.flags &= ~SWP_NOMOVE;
        }

        /// <summary>
        /// Finds the window that the widget has to follow to be directly above the desktop.
        /// The desktop is not always the lowest window: Windows 10 raises it for "Show desktop".
        /// </summary>
        public static IntPtr WindowAboveDesktop(IntPtr widget, out bool alreadyThere)
        {
            RECT own;
            GetWindowRect(widget, out own);
            int x = (own.Left + own.Right) / 2, y = (own.Top + own.Bottom) / 2;
            IntPtr above = IntPtr.Zero, lastVisible = IntPtr.Zero;
            IntPtr window = GetTopWindow(IntPtr.Zero);
            for (int i = 0; i < 10000 && window != IntPtr.Zero; i++, window = GetWindow(window, 2))
            {
                bool visible = IsWindowVisible(window);
                if (visible && window != widget && IsDesktop(window, x, y))
                {
                    alreadyThere = lastVisible == widget;
                    return above;
                }
                if (window != widget) above = window;
                if (visible) lastVisible = window;
            }
            alreadyThere = false;
            return HWND_BOTTOM;
        }

        static bool IsDesktop(IntPtr window, int x, int y)
        {
            var name = new StringBuilder(32);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "Progman" && name.ToString() != "WorkerW") return false;
            RECT r;
            return GetWindowRect(window, out r) && r.Left <= x && x < r.Right && r.Top <= y && y < r.Bottom;
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Colors the window frame. Windows versions without this option ignore it.</summary>
        public static void SetDarkFrame(IntPtr hwnd, bool dark)
        {
            int value = dark ? 1 : 0;
            // Windows 10 used number 19 before version 2004.
            if (DwmSetWindowAttribute(hwnd, 20, ref value, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref value, 4);
            const uint SWP_FRAMECHANGED = 0x20;
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int index, int width, int height, out IntPtr icon, out uint id, uint count, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

        /// <summary>Reads this program's own icon in the given size.</summary>
        public static ImageSource ProgramIcon(int size)
        {
            IntPtr icon;
            uint id;
            if (PrivateExtractIcons(Assembly.GetExecutingAssembly().Location, 0, size, size, out icon, out id, 1, 0) != 1) return null;
            try { return Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
            finally { DestroyIcon(icon); }
        }

        /// <summary>Centers a window on the screen that another window is on.</summary>
        public static void CenterOnScreenOf(IntPtr other, IntPtr hwnd)
        {
            RECT r;
            var screen = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetWindowRect(hwnd, out r) || !GetMonitorInfo(MonitorFromWindow(other, 2), ref screen)) return;
            SetWindowPos(hwnd, IntPtr.Zero, (screen.Work.Left + screen.Work.Right - (r.Right - r.Left)) / 2, (screen.Work.Top + screen.Work.Bottom - (r.Bottom - r.Top)) / 2,
                0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);

        public static IntPtr WatchActiveWindow(WinEventProc proc)
        {
            const uint EVENT_SYSTEM_FOREGROUND = 3;
            return SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, 0);
        }

        public static void HideFromAltTab(IntPtr hwnd)
        {
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
        }
    }

    class WidgetWindow : Window
    {
        const double FullWidth = 330, BarWidth = 266, CompactWidth = 228, CompactBarWidth = 70;
        static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);

        readonly Settings settings = Settings.Load();
        readonly Dictionary<string, FrameworkElement> parts = new Dictionary<string, FrameworkElement>();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        readonly DispatcherTimer layerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        readonly Native.WinEventProc activeWindowChanged; // kept here so it is not garbage collected
        IntPtr handle, activeWindowWatch;
        int layerChecks;
        SettingsWindow settingsWindow;

        /// <summary>Raised after anything that the settings window shows may have changed.</summary>
        public event Action Changed;
        public IntPtr Handle { get { return handle; } }
        public bool IsDark { get; private set; }
        public bool CanRefresh { get { return !busy && !signingIn; } }
        public bool CanSignOut { get { return CanRefresh && shown != null && shown.State == FetchState.Ok; } }
        public string StatusText { get { return Part<TextBlock>("Status").Text; } }

        public bool AlwaysOnTop
        {
            get { return settings.AlwaysOnTop; }
            set { settings.AlwaysOnTop = value; settings.Save(); ApplyLayer(); }
        }

        public string ThemeChoice
        {
            get { return settings.Theme == "Light" || settings.Theme == "Dark" ? settings.Theme : "System"; }
            set { settings.Theme = value; settings.Save(); ApplyTheme(); }
        }
        FetchResult shown;
        DateTime updatedUtc, attemptUtc, nextFetchUtc;
        bool busy, signingIn, lastFailed, placed;

        public WidgetWindow()
        {
            Title = "Claude usage";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            SizeToContent = SizeToContent.Height;
            Width = settings.Compact ? CompactWidth : FullWidth;
            Left = SystemParameters.WorkArea.Right - Width - 4;
            Top = SystemParameters.WorkArea.Top + 4;
            ApplyTheme();

            using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Widget.xaml"))
                Content = XamlReader.Load(xaml);

            Border card = Part<Border>("Card");
            card.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                DragMove();
                SavePosition();
            };
            Part<MenuItem>("MenuSettings").Click += delegate { OpenSettings(); };
            Part<MenuItem>("MenuExit").Click += delegate { Application.Current.Shutdown(); };
            Part<Button>("MessageButton").Click += delegate
            {
                if (shown != null && shown.State == FetchState.SignedOut) SignIn();
                else if (shown != null && shown.State == FetchState.OldWindows) OpenUsagePage();
                else Refresh();
            };

            Part<Button>("CompactButton").Click += delegate { SetCompact(true); };
            Part<Button>("ExpandButton").Click += delegate { SetCompact(false); };

            timer.Tick += delegate { Tick(); };
            // Windows can move the desktop shortly after it changes the active window, so check for a moment.
            activeWindowChanged = delegate { layerChecks = 8; layerTimer.Start(); StayAboveDesktop(); };
            layerTimer.Tick += delegate
            {
                StayAboveDesktop();
                if (--layerChecks <= 0) layerTimer.Stop();
            };
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Closed += delegate
            {
                timer.Stop();
                layerTimer.Stop();
                Native.UnhookWinEvent(activeWindowWatch);
                if (settingsWindow != null) settingsWindow.Close();
                SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            };
            SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(this).Handle;
                Native.HideFromAltTab(handle);
                HwndSource.FromHwnd(handle).AddHook(WndProc);
                RestorePosition();
                ApplyLayer();
                activeWindowWatch = Native.WatchActiveWindow(activeWindowChanged);
            };
            Loaded += delegate { timer.Start(); Refresh(); };
            ContentRendered += delegate { placed = true; };
            Render();
        }

        void OpenSettings()
        {
            if (settingsWindow == null)
            {
                settingsWindow = new SettingsWindow(this);
                settingsWindow.Closed += delegate { settingsWindow = null; };
                settingsWindow.Show();
            }
            settingsWindow.Activate();
        }

        public static void OpenUsagePage()
        {
            Process.Start("https://claude.ai/settings/usage");
        }

        T Part<T>(string name) where T : FrameworkElement
        {
            FrameworkElement part;
            if (!parts.TryGetValue(name, out part)) parts[name] = part = (FrameworkElement)((FrameworkElement)Content).FindName(name);
            return (T)part;
        }

        // ---- Window placement -------------------------------------------------

        /// <summary>
        /// On the desktop: directly above it and behind every other window, also during "Show desktop".
        /// Or on top of everything, if the user chose that.
        /// </summary>
        void ApplyLayer()
        {
            new WindowInteropHelper(this).Owner = settings.AlwaysOnTop ? IntPtr.Zero : Native.FindWindow("Progman", null);
            Topmost = settings.AlwaysOnTop;
            if (!settings.AlwaysOnTop)
                Native.SetWindowPos(handle, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            StayAboveDesktop();
        }

        void StayAboveDesktop()
        {
            if (settings.AlwaysOnTop) return;
            bool alreadyThere;
            IntPtr after = Native.WindowAboveDesktop(handle, out alreadyThere);
            if (!alreadyThere)
                Native.SetWindowPos(handle, after, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_WINDOWPOSCHANGING)
            {
                var pos = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
                // Going to the bottom also ends "always on top", so let that through.
                bool toBottom = pos.hwndInsertAfter == Native.HWND_BOTTOM || pos.hwndInsertAfter == Native.HWND_NOTOPMOST;
                if (!settings.AlwaysOnTop && (pos.flags & Native.SWP_NOZORDER) == 0 && !toBottom)
                {
                    bool alreadyThere;
                    pos.hwndInsertAfter = Native.WindowAboveDesktop(hwnd, out alreadyThere);
                    if (alreadyThere) pos.flags |= Native.SWP_NOZORDER;
                }
                bool onlyResizing = (pos.flags & Native.SWP_NOSIZE) == 0 && (pos.flags & Native.SWP_NOMOVE) != 0;
                if (placed && onlyResizing) Native.KeepNearestEdges(hwnd, ref pos);
                Marshal.StructureToPtr((object)pos, lParam, false); // the generic form needs .NET 4.5.1
            }
            return IntPtr.Zero;
        }

        void SetCompact(bool compact)
        {
            settings.Compact = compact;
            Render();
            // Save once the window has its new size and place.
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(SavePosition));
        }

        void SavePosition()
        {
            Native.RECT r;
            if (!Native.GetWindowRect(handle, out r)) return;
            settings.X = r.Left;
            settings.Y = r.Top;
            settings.Save();
        }

        void RestorePosition()
        {
            Native.RECT r;
            if (settings.X == null || settings.Y == null || !Native.GetWindowRect(handle, out r)) return;
            var target = new Native.RECT { Left = settings.X.Value + 40, Top = settings.Y.Value + 40, Right = settings.X.Value + 200, Bottom = settings.Y.Value + 80 };
            if (Native.MonitorFromRect(ref target, 0) == IntPtr.Zero) return; // that monitor is gone
            Native.SetWindowPos(handle, IntPtr.Zero, settings.X.Value, settings.Y.Value, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        // ---- Colors -----------------------------------------------------------
        // Blue, yellow and red are the colors of the usage indicator in the Claude app (its fill-accent, fill-warning and fill-danger).

        static ResourceDictionary ThemeColors(bool dark)
        {
            string[] c = dark
                ? new[] { "#F7222326", "#FF2C2D31", "#26FFFFFF", "#FFF3F3F4", "#FFA9ABB2", "#FF3C3E44", "#FF0AAC23", "#FF257DE0", "#FFFBB315", "#FFDC3C3D", "#FFFBB315", "#FFFFFFFF", "#FF202020" }
                : new[] { "#F9FFFFFF", "#FFFFFFFF", "#1F000000", "#FF1B1C1F", "#FF5D6068", "#FFE4E5E9", "#FF0AAC23", "#FF257DE0", "#FFFBB315", "#FFC83839", "#FF895902", "#FFFFFFFF", "#FFF3F3F3" };
            string[] names = { "Card", "Menu", "CardBorder", "Text", "Subtle", "Track", "Low", "Normal", "Warning", "Critical", "NoteText", "ButtonText", "TitleBar" };
            var colors = new ResourceDictionary();
            for (int i = 0; i < names.Length; i++)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c[i]));
                brush.Freeze();
                colors[names[i]] = brush;
            }
            return colors;
        }

        void ApplyTheme()
        {
            // Windows 7 and 8 do not have this setting, and get the light colors.
            object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            IsDark = ThemeChoice == "System" ? 0.Equals(light) : ThemeChoice == "Dark";
            // On the application, so the menu and tooltips, which are windows of their own, get the colors too.
            Application.Current.Resources.MergedDictionaries.Clear();
            Application.Current.Resources.MergedDictionaries.Add(ThemeColors(IsDark));
            if (Changed != null) Changed();
        }

        void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(new Action(ApplyTheme));
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            // Give the network a moment to come back after sleep.
            if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(new Action(delegate { nextFetchUtc = DateTime.UtcNow.AddSeconds(10); }));
        }

        // ---- Data -------------------------------------------------------------

        void Tick()
        {
            StayAboveDesktop();
            DateTime now = DateTime.UtcNow;
            bool due = now >= nextFetchUtc;
            if (!due && shown != null && shown.State == FetchState.Ok && now - attemptUtc > TimeSpan.FromMinutes(1))
                due = HasReset(shown.FiveHour, now) || HasReset(shown.Weekly, now);
            // Only the user can change these, so do not ask again and again.
            if (shown != null && (shown.State == FetchState.SignedOut || shown.State == FetchState.OldWindows)) due = false;
            if (due) Refresh(); else Render();
        }

        static bool HasReset(Limit limit, DateTime now)
        {
            return limit != null && limit.ResetsUtc != null && limit.ResetsUtc.Value <= now;
        }

        public async void Refresh()
        {
            if (busy || signingIn) return;
            busy = true;
            attemptUtc = DateTime.UtcNow;
            Render();
            FetchResult result = await Task.Run(() => ClaudeCli.Fetch());
            busy = false;
            nextFetchUtc = DateTime.UtcNow + RefreshEvery;
            lastFailed = result.State == FetchState.Failed;
            if (result.State == FetchState.Ok) updatedUtc = DateTime.UtcNow;
            // After a failed try, keep showing the last good numbers.
            if (!lastFailed || shown == null || shown.State != FetchState.Ok) shown = result;
            Render();
        }

        async void SignIn()
        {
            if (busy || signingIn) return;
            signingIn = true;
            Render();
            try { await Task.Run(() => ClaudeCli.SignIn()); }
            catch (Exception) { }
            signingIn = false;
            Refresh();
        }

        public async void SignOut()
        {
            if (busy || signingIn) return;
            busy = true;
            try { await Task.Run(() => ClaudeCli.SignOut()); }
            catch (Exception) { }
            busy = false;
            Refresh();
        }

        // ---- Display ----------------------------------------------------------

        void Render()
        {
            Draw();
            if (Changed != null) Changed();
        }

        void Draw()
        {
            DateTime now = DateTime.UtcNow;
            bool hasNumbers = shown == null || shown.State == FetchState.Ok;
            bool compact = settings.Compact && hasNumbers; // messages need the full size
            Part<Grid>("Mini").Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            Part<StackPanel>("Full").Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Part<Button>("CompactButton").Visibility = hasNumbers ? Visibility.Visible : Visibility.Collapsed;
            Part<StackPanel>("MiniRows").Opacity = lastFailed ? 0.5 : 1;
            Width = compact ? CompactWidth : FullWidth;
            Part<StackPanel>("Rows").Visibility = hasNumbers ? Visibility.Visible : Visibility.Collapsed;
            Part<StackPanel>("MessagePanel").Visibility = hasNumbers ? Visibility.Collapsed : Visibility.Visible;
            Part<TextBlock>("Status").Text = busy ? "Updating\u2026" : hasNumbers && shown != null ? "Updated " + Ago(now - updatedUtc) : "";

            if (hasNumbers)
            {
                RenderLimit("Five", shown == null ? null : shown.FiveHour, now, true);
                RenderLimit("Week", shown == null ? null : shown.Weekly, now, false);
                TextBlock note = Part<TextBlock>("Note");
                note.Text = "Couldn\u2019t update. Showing the last numbers.";
                note.Visibility = lastFailed ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            Button button = Part<Button>("MessageButton");
            button.Visibility = signingIn ? Visibility.Collapsed : Visibility.Visible;
            button.IsEnabled = !busy;
            if (signingIn)
                Message("Finish signing in", "Use the browser page that Claude opened. If it asks for a code, paste it into the black window.", "");
            else if (shown.State == FetchState.SignedOut)
                Message("Sign in to see your limits", "Claude\u2019s sign-in page opens in your browser. You only do this once.", "Sign in");
            else if (shown.State == FetchState.OldWindows)
                Message("Claude needs Windows 10 or 11", "The widget gets your usage from Claude\u2019s own program, which needs Windows 10 version 1809 or newer.", "Open usage page");
            else if (shown.State == FetchState.NotFound)
                Message("Claude Code not found", "Open the Code tab in the Claude desktop app once, then try again.", "Try again");
            else
                Message("Couldn\u2019t get your usage", "Check your internet connection. The widget also tries again every 5 minutes.", "Try again");
        }

        void Message(string title, string body, string action)
        {
            Part<TextBlock>("MessageTitle").Text = title;
            Part<TextBlock>("MessageBody").Text = body;
            Part<Button>("MessageButton").Content = action;
        }

        void RenderLimit(string row, Limit limit, DateTime now, bool fiveHour)
        {
            string percent = "\u2013", reset, time = "";
            if (limit == null)
                reset = shown == null ? "Loading\u2026" : "Not reported";
            else
            {
                percent = Math.Round(limit.Percent).ToString("0", CultureInfo.CurrentCulture) + "%";
                if (limit.ResetsUtc == null)
                    reset = fiveHour ? "Starts with your next message" : "No reset time yet";
                else if (limit.ResetsUtc.Value <= now)
                    reset = "Just reset, updating soon";
                else
                {
                    DateTime local = limit.ResetsUtc.Value.ToLocalTime();
                    reset = "Resets in " + Span(limit.ResetsUtc.Value - now);
                    time = (local.Date == DateTime.Today ? "" : local.ToString("ddd ")) + local.ToString("t");
                }
            }

            Part<TextBlock>(row + "Percent").Text = Part<TextBlock>(row + "MiniPercent").Text = percent;
            Part<TextBlock>(row + "Reset").Text = reset;
            Part<TextBlock>(row + "Time").Text = time;
            SetBar(row + "Bar", BarWidth, limit);
            SetBar(row + "MiniBar", CompactBarWidth, limit);
            Part<ToolTip>(row + "Tip").Content = reset + (time == "" ? "" : " \u00B7 " + time)
                + (lastFailed ? "\nCouldn\u2019t update. Last checked " + Ago(now - updatedUtc) + "." : "");
        }

        void SetBar(string name, double fullWidth, Limit limit)
        {
            Border bar = Part<Border>(name);
            bar.Width = limit == null || limit.Percent <= 0 ? 0 : Math.Max(6, fullWidth * Math.Min(100, limit.Percent) / 100);
            if (limit != null) bar.SetResourceReference(Border.BackgroundProperty, Level(limit));
        }

        /// <summary>
        /// Yellow and red follow the level Claude sends with each limit, as the desktop app's own indicator does.
        /// If the level is missing, this uses the cutoffs in the app's code: yellow from 75%, red from 90%.
        /// Green below 50% is this widget's own addition.
        /// </summary>
        static string Level(Limit limit)
        {
            double percent = Math.Round(limit.Percent);
            bool sent = limit.Severity == "normal" || limit.Severity == "warning" || limit.Severity == "critical";
            if (sent ? limit.Severity == "critical" : percent >= 90) return "Critical";
            if (sent ? limit.Severity == "warning" : percent >= 75) return "Warning";
            return percent < 50 ? "Low" : "Normal";
        }

        static string Span(TimeSpan t)
        {
            if (t.TotalDays >= 1) return (int)t.TotalDays + "d " + t.Hours + "h";
            if (t.TotalHours >= 1) return t.Hours + "h " + t.Minutes + "m";
            return t.TotalMinutes >= 1 ? t.Minutes + "m" : "less than 1m";
        }

        static string Ago(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return "just now";
            return t.TotalHours < 1 ? (int)t.TotalMinutes + "m ago" : t.TotalDays < 1 ? (int)t.TotalHours + "h ago" : (int)t.TotalDays + "d ago";
        }
    }

    class SettingsWindow : Window
    {
        readonly WidgetWindow widget;
        readonly FrameworkElement root;
        bool updating;

        public SettingsWindow(WidgetWindow widget)
        {
            this.widget = widget;
            Title = "Claude usage settings";
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            SetResourceReference(BackgroundProperty, "Menu");
            using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
                Content = root = (FrameworkElement)XamlReader.Load(xaml);
            // The window draws its own title bar, because Windows puts the icon too close to the corner.
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = Part<Grid>("TitleBar").Height, ResizeBorderThickness = new Thickness(0),
                GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
            });

            foreach (string theme in new[] { "Light", "Dark", "System" })
            {
                string choice = theme;
                Part<RadioButton>("Theme" + theme).Checked += delegate { if (!updating) widget.ThemeChoice = choice; };
            }
            OnSwitch("AlwaysOnTop", on => widget.AlwaysOnTop = on);
            OnSwitch("StartWithWindows", on =>
            {
                try { Startup.Enabled = on; } catch (Exception) { Update(); } // a company policy can block it
            });
            Part<Button>("RefreshNow").Click += delegate { widget.Refresh(); };
            Part<Button>("OpenPage").Click += delegate { WidgetWindow.OpenUsagePage(); };
            Part<Button>("SignOut").Click += delegate { widget.SignOut(); };
            Part<Button>("CloseButton").Click += delegate { Close(); };
            PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };

            Action update = Update;
            widget.Changed += update;
            Closed += delegate { widget.Changed -= update; };
            Loaded += delegate { Native.CenterOnScreenOf(widget.Handle, new WindowInteropHelper(this).Handle); };
            SourceInitialized += delegate
            {
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(WndProc);
                ShowIcon();
                Update();
                InvalidateMeasure(); // otherwise the window keeps room for the title bar that Windows would draw
            };
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DPICHANGED = 0x02E0;
            if (msg == WM_DPICHANGED) Dispatcher.BeginInvoke(new Action(ShowIcon)); // after the window has its new size
            return IntPtr.Zero;
        }

        /// <summary>Uses the icon size that fits the screen's scaling exactly, so it stays sharp.</summary>
        void ShowIcon()
        {
            PresentationSource source = PresentationSource.FromVisual(this);
            if (source == null) return; // closed in the meantime
            var icon = Part<Image>("TitleIcon");
            icon.Source = Native.ProgramIcon((int)Math.Round(icon.Width * source.CompositionTarget.TransformToDevice.M11));
        }

        T Part<T>(string name) where T : FrameworkElement
        {
            return (T)root.FindName(name);
        }

        /// <summary>Uses Checked and Unchecked because screen readers change a switch without a click.</summary>
        void OnSwitch(string name, Action<bool> set)
        {
            Part<CheckBox>(name).Checked += delegate { if (!updating) set(true); };
            Part<CheckBox>(name).Unchecked += delegate { if (!updating) set(false); };
        }

        void Update()
        {
            updating = true;
            Part<RadioButton>("Theme" + widget.ThemeChoice).IsChecked = true;
            Part<CheckBox>("AlwaysOnTop").IsChecked = widget.AlwaysOnTop;
            Part<CheckBox>("StartWithWindows").IsChecked = Startup.Enabled;
            updating = false;
            Part<Button>("RefreshNow").IsEnabled = widget.CanRefresh;
            Part<Button>("SignOut").IsEnabled = widget.CanSignOut;
            Part<TextBlock>("Status").Text = widget.StatusText;
            Native.SetDarkFrame(new WindowInteropHelper(this).Handle, widget.IsDark);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool first;
            using (new Mutex(true, "ClaudeUsageWidget.SingleInstance", out first))
            {
                int i = Array.IndexOf(args, "--claude"); // for tests: use this program in place of Claude Code
                if (i >= 0 && i + 1 < args.Length) ClaudeCli.OverridePath = Path.GetFullPath(args[i + 1]);
                if (ClaudeCli.OverridePath != null) Paths.Home = Path.Combine(Path.GetDirectoryName(ClaudeCli.OverridePath), "home");
                else if (!first) return;

                Directory.CreateDirectory(Paths.ClaudeConfig);
                // Claude Code must use the widget's own sign-in, not settings inherited from whatever started the widget.
                foreach (string name in Environment.GetEnvironmentVariables().Keys.Cast<string>().ToList())
                    if (name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase))
                        Environment.SetEnvironmentVariable(name, null);
                Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Paths.ClaudeConfig);
                Environment.SetEnvironmentVariable("DISABLE_AUTOUPDATER", "1");
                try { if (ClaudeCli.OverridePath == null) Startup.Repair(); } catch (Exception) { }

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Open();
                app.Run();
            }
        }

        static void Open()
        {
            var window = new WidgetWindow();
            window.Closed += delegate
            {
                // Windows closes the widget along with the desktop when Explorer restarts. Bring it back.
                var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                wait.Tick += delegate { wait.Stop(); Open(); };
                wait.Start();
            };
            window.Show();
        }
    }
}
