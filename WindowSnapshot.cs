using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WindowSnapshot
{
    public enum WindowState { Normal, Minimized, Maximized }

    public class SavedWindow
    {
        public string Title { get; set; }
        public string ClassName { get; set; }
        public string Exe { get; set; }
        public string Args { get; set; }
        public string AppId { get; set; }
        public string Relaunch { get; set; }
        public string Folder { get; set; }
        public List<string> Tabs { get; set; }
        public string Project { get; set; }
        public int Pid { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public WindowState State { get; set; }
        public int Desktop { get; set; }
        public string DesktopId { get; set; }

        [ScriptIgnore]
        public IntPtr Handle;

        [ScriptIgnore]
        public string ExeName
        {
            get { return Path.GetFileNameWithoutExtension(Exe ?? "").ToLowerInvariant(); }
        }

        // Two windows with the same key belong to the same app and can stand in for each other.
        [ScriptIgnore]
        public string Key
        {
            get
            {
                if (!string.IsNullOrEmpty(AppId)) return AppId.ToLowerInvariant();
                string webApp = Apps.WebAppId(Relaunch);
                return webApp == null ? ExeName : ExeName + "|" + webApp;
            }
        }
    }

    public class Snapshot
    {
        public DateTime Taken { get; set; }
        public string SignIn { get; set; }
        public bool Auto { get; set; }
        public int DesktopCount { get; set; }
        public List<SavedWindow> Windows { get; set; }

        [ScriptIgnore]
        public string FilePath;

        public string Describe()
        {
            return Taken.ToLocalTime().ToString("d MMM, HH:mm") + "  (" + Windows.Count +
                   (Windows.Count == 1 ? " window)" : " windows)");
        }
    }

    // ---------------------------------------------------------------- how each app gets reopened

    public class Launch
    {
        public string File;
        public string Args = "";
        public string Key;
        public int DelayMs;
        public bool OnlyIfStillMissing; // wait for the app's own restore first
        public SavedWindow Window;
    }

    public static class Apps
    {
        static readonly string[] Chromium = { "chrome", "msedge", "brave", "vivaldi", "chromium" };

        // VS Code and editors built on it.
        static readonly string[] Editors =
        {
            "code", "code - insiders", "vscodium", "cursor", "windsurf", "trae", "kiro", "antigravity"
        };

        // These reopen their own windows when started with no arguments.
        static readonly string[] RestoreThemselves = { "firefox", "opera", "sublime_text", "notepad++" };

        static readonly string[] Shells = { "cmd", "powershell", "pwsh" };

        static readonly Regex HiddenStart = new Regex(
            @"hidden|minimi[sz]ed|background|autostart|startup|silent|tray", RegexOptions.IgnoreCase);

        public static string WebAppId(string relaunch)
        {
            Match m = Regex.Match(relaunch ?? "", @"--app-id=""?([a-z]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        public static bool IsChromium(SavedWindow w)
        {
            return Chromium.Contains(w.ExeName) && WebAppId(w.Relaunch) == null;
        }

        public static bool IsEditor(SavedWindow w)
        {
            return Editors.Contains(w.ExeName);
        }

        // Opens one particular window, or returns null if there isn't enough saved about it.
        static Launch OneWindow(SavedWindow w)
        {
            if (!IsEditor(w)) return TabsKnown(w) ? NewBrowserWindow(w) : null;
            string args = "--new-window";
            if (w.Project != null)
                args += (w.Project.EndsWith(".code-workspace") ? " --file-uri \"" : " --folder-uri \"") + w.Project + "\"";
            return new Launch { File = w.Exe, Args = args, Key = w.Key, Window = w };
        }

        static Launch NewBrowserWindow(SavedWindow w)
        {
            const int MaxLength = 30000; // Windows allows about 32,000 characters
            var args = new StringBuilder();
            string profile = ProfileOf(w);
            if (profile != "") args.Append("--profile-directory=\"" + profile + "\" ");
            args.Append("--new-window");
            foreach (string url in w.Tabs)
            {
                if (args.Length + url.Length > MaxLength) break;
                args.Append(" \"" + url.Replace("\"", "%22") + "\"");
            }
            return new Launch { File = w.Exe, Args = args.ToString(), Key = w.Key, Window = w };
        }

        static bool TabsKnown(SavedWindow w)
        {
            return w.Tabs != null; // an empty list means only browser pages were open, so a blank window will do
        }

        public static string ProfileOf(SavedWindow w)
        {
            Match m = Regex.Match(w.Relaunch ?? "", @"--profile-directory=(?:""([^""]+)""|(\S+))");
            if (!m.Success) return "";
            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }

        public static string ArgsAfterExe(string commandLine)
        {
            string s = (commandLine ?? "").Trim();
            if (s.Length == 0) return "";
            int end = s[0] == '"' ? s.IndexOf('"', 1) + 1 : s.IndexOf(' ');
            if (s[0] != '"')
            {
                Match exe = Regex.Match(s, @"^.*?\.exe(?=\s|$)", RegexOptions.IgnoreCase);
                if (exe.Success) end = exe.Length;
            }
            return end <= 0 ? "" : s.Substring(end).Trim();
        }

        public static List<Launch> Plan(List<SavedWindow> saved, List<SavedWindow> open, List<SavedWindow> skipped)
        {
            var plan = new List<Launch>();
            foreach (var app in saved.GroupBy(w => w.Key))
            {
                SavedWindow first = app.First();
                List<SavedWindow> running = open.Where(w => w.Key == app.Key).ToList();

                if (first.ExeName == "explorer" && string.IsNullOrEmpty(first.AppId))
                {
                    var openFolders = running.Select(w => w.Folder).ToList();
                    foreach (SavedWindow w in app)
                    {
                        if (openFolders.Remove(w.Folder)) continue;
                        string target = w.Folder ?? "";
                        if (target.StartsWith("::")) target = "shell:" + target;
                        plan.Add(new Launch
                        {
                            File = "explorer.exe",
                            Args = target == "" ? "" : "\"" + target + "\"",
                            Key = app.Key
                        });
                    }
                    continue;
                }

                if (!string.IsNullOrEmpty(first.AppId))
                {
                    if (running.Count == 0)
                        plan.Add(new Launch { File = "explorer.exe", Args = @"shell:AppsFolder\" + first.AppId, Key = app.Key });
                    continue;
                }

                if (string.IsNullOrEmpty(first.Exe))
                {
                    if (running.Count == 0) skipped.AddRange(app);
                    continue;
                }

                string webApp = WebAppId(first.Relaunch);
                if (webApp != null)
                {
                    if (running.Count > 0) continue;
                    // The browser may bring this one back itself, so give it time before starting a second copy.
                    string profile = ProfileOf(first);
                    plan.Add(new Launch
                    {
                        File = first.Exe,
                        Args = (profile == "" ? "" : "--profile-directory=\"" + profile + "\" ") + "--app-id=" + webApp,
                        Key = app.Key,
                        DelayMs = 10000,
                        Window = first
                    });
                    continue;
                }

                if (IsChromium(first) || IsEditor(first))
                {
                    List<SavedWindow> windows = app.ToList();
                    if (running.Count > 0)
                    {
                        // These only restore their session on a fresh start, so open the missing windows one by one.
                        var stillOpen = Matcher.Pair(windows, running, 0);
                        for (int i = 0; i < windows.Count; i++)
                        {
                            if (stillOpen.ContainsKey(i)) continue;
                            Launch one = OneWindow(windows[i]);
                            if (one != null) plan.Add(one);
                            else skipped.Add(windows[i]);
                        }
                        continue;
                    }

                    if (IsEditor(first)) plan.Add(new Launch { File = first.Exe, Key = app.Key });
                    else
                    {
                        foreach (string profile in app.Select(ProfileOf).Distinct())
                        {
                            string args = "--restore-last-session";
                            if (profile != "") args = "--profile-directory=\"" + profile + "\" " + args;
                            plan.Add(new Launch { File = first.Exe, Args = args, Key = app.Key });
                        }
                    }

                    // Their own restore forgets windows that were closed one at a time before the app exited.
                    foreach (Launch extra in windows.Select(OneWindow).Where(l => l != null))
                    {
                        extra.OnlyIfStillMissing = true;
                        plan.Add(extra);
                    }
                    continue;
                }

                if (RestoreThemselves.Contains(first.ExeName))
                {
                    if (running.Count == 0) plan.Add(new Launch { File = first.Exe, Key = app.Key });
                    continue;
                }

                int alreadyRunning = running.Select(w => w.Pid).Distinct().Count();
                foreach (SavedWindow w in app.GroupBy(x => x.Pid).Select(g => g.First()).Skip(alreadyRunning))
                {
                    string args = w.Args ?? "";
                    bool isShell = Shells.Contains(w.ExeName);
                    // Running a script or console program again could repeat whatever it did.
                    if (w.ClassName == "ConsoleWindowClass" && !(isShell && args == ""))
                    {
                        skipped.Add(w);
                        continue;
                    }
                    if (HiddenStart.IsMatch(args)) args = "";
                    plan.Add(new Launch { File = w.Exe, Args = args, Key = app.Key });
                }
            }
            return plan;
        }
    }

    // ---------------------------------------------------------------- browser tabs

    // Browsers don't let other programs read their tabs, so the small extension in the "extension" folder
    // sends them here. The browser starts a second copy of this program and talks to it over
    // standard input (Chrome calls this native messaging).
    public static class BrowserTabs
    {
        public class TabWindow
        {
            public string ActiveTitle { get; set; }
            public List<string> Tabs { get; set; }
        }

        public class TabList
        {
            public List<TabWindow> Windows { get; set; }
        }

        const string HostName = "com.windowsnapshot.tabs";
        const string ExtensionId = "bjikbemfdjngfenakbmnjiamcmolfjij";

        static readonly string[] HostKeys =
        {
            @"Software\Google\Chrome\NativeMessagingHosts\",
            @"Software\Microsoft\Edge\NativeMessagingHosts\",
            @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\",
            @"Software\Vivaldi\NativeMessagingHosts\"
        };

        static readonly string AppFolder = Path.GetDirectoryName(Store.Folder);
        static readonly string TabsFolder = Path.Combine(AppFolder, "tabs");

        public static readonly string ExtensionFolder = Path.Combine(AppFolder, "extension");

        public static bool IsHostCall(string[] args)
        {
            return args.Length > 0 && args[0].StartsWith("chrome-extension://" + ExtensionId);
        }

        public static void Register()
        {
            string manifest = Path.Combine(AppFolder, HostName + ".json");
            File.WriteAllText(manifest, new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            {
                { "name", HostName },
                { "description", "Window Snapshot" },
                { "path", Application.ExecutablePath },
                { "type", "stdio" },
                { "allowed_origins", new[] { "chrome-extension://" + ExtensionId + "/" } }
            }));
            foreach (string key in HostKeys)
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key + HostName))
                    k.SetValue("", manifest);
        }

        // Each message is a 4 byte length followed by that much JSON. The input ends when the browser closes.
        public static void RunHost(Stream input)
        {
            Directory.CreateDirectory(TabsFolder);
            string path = Path.Combine(TabsFolder, Process.GetCurrentProcess().Id + ".json");
            try
            {
                while (true)
                {
                    byte[] length = ReadExactly(input, 4);
                    if (length == null) break;
                    byte[] message = ReadExactly(input, BitConverter.ToInt32(length, 0));
                    if (message == null) break;
                    Store.WriteFile(path, Encoding.UTF8.GetString(message));
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        static byte[] ReadExactly(Stream input, int count)
        {
            var bytes = new byte[count];
            int done = 0;
            while (done < count)
            {
                int n = input.Read(bytes, done, count - done);
                if (n == 0) return null;
                done += n;
            }
            return bytes;
        }

        public static List<TabWindow> Current()
        {
            var all = new List<TabWindow>();
            if (!Directory.Exists(TabsFolder)) return all;
            foreach (string path in Directory.GetFiles(TabsFolder, "*.json"))
            {
                try
                {
                    if (!IsRunning(int.Parse(Path.GetFileNameWithoutExtension(path))))
                    {
                        File.Delete(path);
                        continue;
                    }
                    all.AddRange(new JavaScriptSerializer().Deserialize<TabList>(File.ReadAllText(path)).Windows);
                }
                catch (Exception e)
                {
                    Log.Write("Could not read browser tabs: " + e.Message);
                }
            }
            return all;
        }

        static bool IsRunning(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid)) return !p.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        public static void Fill(List<SavedWindow> windows)
        {
            List<SavedWindow> browser = windows.Where(Apps.IsChromium).ToList();
            if (browser.Count == 0) return;
            Match(browser, Current());
            int without = browser.Count(w => w.Tabs == null);
            if (without > 0) Log.Write("No tabs known for " + without + " of " + browser.Count + " browser windows");
        }

        public static void Match(List<SavedWindow> windows, List<TabWindow> tabWindows)
        {
            var left = new List<TabWindow>(tabWindows);
            foreach (SavedWindow w in windows)
            {
                TabWindow found = left.Where(t => !string.IsNullOrEmpty(t.ActiveTitle) && w.Title.StartsWith(t.ActiveTitle))
                    .OrderByDescending(t => t.ActiveTitle.Length).FirstOrDefault();
                if (found == null) continue;
                w.Tabs = found.Tabs;
                left.Remove(found);
            }
            List<SavedWindow> unmatched = windows.Where(w => w.Tabs == null).ToList();
            if (unmatched.Count == 1 && left.Count == 1) unmatched[0].Tabs = left[0].Tabs;
        }
    }

    // ---------------------------------------------------------------- editor folders

    // VS Code and the editors built on it note every folder they have opened in a small workspace.json.
    // The window title has the folder's name, and together they give the full path.
    public static class EditorProjects
    {
        public class Project
        {
            public string Uri, Name;
            public DateTime LastUsed;
        }

        public static void Fill(List<SavedWindow> windows)
        {
            foreach (var app in windows.Where(Apps.IsEditor).GroupBy(w => w.ExeName))
            {
                List<Project> known = Known(app.Key);
                foreach (SavedWindow w in app) w.Project = Find(w.Title, known);
            }
        }

        public static string Find(string title, List<Project> known)
        {
            string[] parts = title.Split(new[] { " - " }, StringSplitOptions.None);
            // The name can contain " - " itself, so try every run of parts except the app's own name at the end.
            var candidates = new List<string>();
            for (int from = parts.Length - 2; from >= 0; from--)
                for (int count = 1; from + count < parts.Length; count++)
                    candidates.Add(string.Join(" - ", parts.Skip(from).Take(count)).Trim('\u25cf', ' '));

            foreach (string name in candidates)
            {
                Project p = known.Where(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(k => k.LastUsed).FirstOrDefault();
                if (p != null) return p.Uri;
            }
            return null;
        }

        static List<Project> Known(string exeName)
        {
            var list = new List<Project>();
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), exeName, "User", "workspaceStorage");
            if (!Directory.Exists(folder)) return list;
            foreach (string item in Directory.GetDirectories(folder))
            {
                try
                {
                    string file = Path.Combine(item, "workspace.json");
                    if (!File.Exists(file)) continue;
                    var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                    object uri;
                    if (!data.TryGetValue("folder", out uri) && !data.TryGetValue("workspace", out uri)) continue;
                    string state = Path.Combine(item, "state.vscdb");
                    list.Add(new Project
                    {
                        Uri = (string)uri,
                        Name = NameOf((string)uri),
                        LastUsed = File.GetLastWriteTimeUtc(File.Exists(state) ? state : file)
                    });
                }
                catch (Exception e)
                {
                    Log.Write("Could not read an editor folder: " + e.Message);
                }
            }
            return list;
        }

        public static string NameOf(string uri)
        {
            string name = Uri.UnescapeDataString(uri.TrimEnd('/').Split('/').Last());
            const string Workspace = ".code-workspace";
            return name.EndsWith(Workspace) ? name.Substring(0, name.Length - Workspace.Length) + " (Workspace)" : name;
        }
    }

    // ---------------------------------------------------------------- pairing saved windows with open ones

    public static class Matcher
    {
        public const int Exact = 500;

        public static int Score(SavedWindow saved, SavedWindow open)
        {
            if (saved.Key != open.Key) return -1;
            if (saved.Folder != null && saved.Folder == open.Folder) return 1000;
            if (saved.Title == open.Title) return Exact;
            HashSet<string> a = Words(saved.Title), b = Words(open.Title);
            if (a.Count + b.Count == 0) return 0;
            return 200 * a.Intersect(b).Count() / (a.Count + b.Count);
        }

        static HashSet<string> Words(string title)
        {
            return new HashSet<string>(Regex.Split((title ?? "").ToLowerInvariant(), @"\W+").Where(w => w.Length > 0));
        }

        public static Dictionary<int, int> Pair(List<SavedWindow> saved, List<SavedWindow> open, int minScore)
        {
            var pairs = from s in Enumerable.Range(0, saved.Count)
                        from o in Enumerable.Range(0, open.Count)
                        let score = Score(saved[s], open[o])
                        where score >= minScore
                        orderby score descending, s, o
                        select new { s, o };
            var result = new Dictionary<int, int>();
            var used = new HashSet<int>();
            foreach (var p in pairs)
            {
                if (result.ContainsKey(p.s) || used.Contains(p.o)) continue;
                result[p.s] = p.o;
                used.Add(p.o);
            }
            return result;
        }
    }

    // ---------------------------------------------------------------- virtual desktops

    // Reading a window's desktop is a public Windows API. Listing desktops and moving another
    // app's window is not, so those calls use internal interfaces that a Windows update can change.
    // If that happens windows still reopen, but all on the current desktop.
    class Desktops
    {
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
        interface IServiceProvider
        {
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object QueryService(ref Guid service, ref Guid iid);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
        interface IObjectArray
        {
            void GetCount(out int count);
            void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")]
        interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, out int onCurrent);
            [PreserveSig] int GetWindowDesktopId(IntPtr window, out Guid id);
            [PreserveSig] int MoveWindowToDesktop(IntPtr window, ref Guid id);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5")]
        interface IApplicationViewCollection
        {
            [PreserveSig] int GetViews(out IntPtr array);
            [PreserveSig] int GetViewsByZOrder(out IntPtr array);
            [PreserveSig] int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr array);
            [PreserveSig] int GetViewForHwnd(IntPtr window, out IntPtr view);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
        interface IVirtualDesktop
        {
            [PreserveSig] int IsViewVisible(IntPtr view, out int visible);
            Guid GetId();
        }

        // The order of these methods has to match Windows exactly, including the ones not used here.
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("53F5CA0B-158F-4124-900C-057158060B27")]
        interface IVirtualDesktopManagerInternal
        {
            int GetCount();
            void MoveViewToDesktop(IntPtr view, IVirtualDesktop desktop);
            [PreserveSig] int CanViewMoveDesktops(IntPtr view, out int canMove);
            IVirtualDesktop GetCurrentDesktop();
            void GetDesktops(out IObjectArray desktops);
            [PreserveSig] int GetAdjacentDesktop(IVirtualDesktop from, int direction, out IVirtualDesktop desktop);
            void SwitchDesktop(IVirtualDesktop desktop);
            void SwitchDesktopAndMoveForegroundView(IVirtualDesktop desktop);
            IVirtualDesktop CreateDesktop();
        }

        const int FirstSupportedBuild = 26100; // Windows 11 24H2

        readonly IVirtualDesktopManager manager;
        readonly IVirtualDesktopManagerInternal inner;
        readonly IApplicationViewCollection views;

        public bool Supported { get { return inner != null; } }

        public Desktops()
        {
            manager = (IVirtualDesktopManager)Create("AA509086-5CA9-4C25-8F95-589D3C07B48A");
            if (WindowsBuild() < FirstSupportedBuild) return;
            try
            {
                var shell = (IServiceProvider)Create("C2F03A33-21F5-47FA-B4BB-156362A2F239");
                Guid viewsId = typeof(IApplicationViewCollection).GUID;
                views = (IApplicationViewCollection)shell.QueryService(ref viewsId, ref viewsId);
                var service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
                Guid innerId = typeof(IVirtualDesktopManagerInternal).GUID;
                inner = (IVirtualDesktopManagerInternal)shell.QueryService(ref service, ref innerId);
            }
            catch (Exception e)
            {
                Log.Write("Virtual desktops unavailable: " + e.Message);
            }
        }

        static object Create(string clsid)
        {
            return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid)));
        }

        static int WindowsBuild()
        {
            object build = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0");
            int n;
            return int.TryParse(build as string, out n) ? n : 0;
        }

        List<IVirtualDesktop> All()
        {
            var list = new List<IVirtualDesktop>();
            if (!Supported) return list;
            IObjectArray array;
            inner.GetDesktops(out array);
            int count;
            array.GetCount(out count);
            Guid iid = typeof(IVirtualDesktop).GUID;
            for (int i = 0; i < count; i++)
            {
                object item;
                array.GetAt(i, ref iid, out item);
                list.Add((IVirtualDesktop)item);
            }
            return list;
        }

        public List<string> Ids()
        {
            return All().Select(d => d.GetId().ToString()).ToList();
        }

        public string IdOf(IntPtr window)
        {
            Guid id;
            return manager.GetWindowDesktopId(window, out id) == 0 ? id.ToString() : null;
        }

        public bool IsOnCurrent(IntPtr window)
        {
            int on;
            return manager.IsWindowOnCurrentVirtualDesktop(window, out on) != 0 || on != 0;
        }

        public string CurrentId()
        {
            return Supported ? inner.GetCurrentDesktop().GetId().ToString() : null;
        }

        public void EnsureCount(int count)
        {
            if (!Supported) return;
            for (int have = All().Count; have < count; have++) inner.CreateDesktop();
        }

        public bool Move(IntPtr window, string desktopId)
        {
            if (!Supported || desktopId == null) return false;
            IntPtr view = IntPtr.Zero;
            try
            {
                IVirtualDesktop target = All().FirstOrDefault(d => d.GetId().ToString() == desktopId);
                if (target == null || views.GetViewForHwnd(window, out view) != 0 || view == IntPtr.Zero) return false;
                inner.MoveViewToDesktop(view, target);
                return true;
            }
            catch (Exception e)
            {
                Log.Write("Could not move a window to its desktop: " + e.Message);
                return false;
            }
            finally
            {
                if (view != IntPtr.Zero) Marshal.Release(view);
            }
        }
    }

    // ---------------------------------------------------------------- reading the open windows

    static class WindowReader
    {
        static readonly string[] IgnoredClasses =
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow"
        };

        public static Snapshot Take(bool auto)
        {
            var desktops = new Desktops();
            List<string> ids = desktops.Ids();
            List<SavedWindow> windows = OpenWindows(desktops, ids);
            BrowserTabs.Fill(windows);
            EditorProjects.Fill(windows);
            return new Snapshot
            {
                Taken = DateTime.UtcNow,
                SignIn = Native.SignInId(),
                Auto = auto,
                DesktopCount = Math.Max(1, ids.Count),
                Windows = windows
            };
        }

        public static List<SavedWindow> OpenWindows(Desktops desktops, List<string> desktopIds)
        {
            var result = new List<SavedWindow>();
            int ownPid = Process.GetCurrentProcess().Id;
            Native.EnumWindows((h, unused) =>
            {
                try
                {
                    SavedWindow w = Read(h, ownPid, desktops, desktopIds);
                    if (w != null) result.Add(w);
                }
                catch (Exception e)
                {
                    Log.Write("Skipped a window: " + e.Message);
                }
                return true;
            }, IntPtr.Zero);

            if (result.Any(IsFolderWindow)) AddFolders(result);
            return result;
        }

        static bool IsFolderWindow(SavedWindow w)
        {
            return w.ClassName == "CabinetWClass";
        }

        static SavedWindow Read(IntPtr h, int ownPid, Desktops desktops, List<string> desktopIds)
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return null;
            if ((Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return null;
            string title = Native.Text(h), className = Native.ClassName(h);
            if (title == "" || IgnoredClasses.Contains(className)) return null;

            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == ownPid) return null;

            // Windows hides ("cloaks") windows on other desktops. A cloaked window on this
            // desktop is something else, usually a suspended Store app with nothing to show.
            if (Native.IsCloaked(h) && desktops.IsOnCurrent(h)) return null;

            var w = new SavedWindow { Handle = h, Title = title, ClassName = className, Pid = pid };
            Native.ReadProcess(pid, w);
            if (w.ExeName == "explorer" && !IsFolderWindow(w)) return null;
            string windowAppId;
            string relaunch;
            Native.ReadWindowProperties(h, out windowAppId, out relaunch);
            if (className == "ApplicationFrameWindow") w.AppId = windowAppId;
            w.Relaunch = relaunch;

            Native.WINDOWPLACEMENT p = Native.Placement(h);
            Native.RECT r;
            Native.GetWindowRect(h, out r);
            w.State = p.ShowCmd == Native.SW_SHOWMINIMIZED ? WindowState.Minimized
                    : p.ShowCmd == Native.SW_SHOWMAXIMIZED ? WindowState.Maximized
                    : WindowState.Normal;
            // For a tiled window the "normal" rectangle is where it was before tiling, so use the real one.
            if (w.State == WindowState.Minimized) r = p.Normal;
            w.Left = r.Left;
            w.Top = r.Top;
            w.Width = r.Right - r.Left;
            w.Height = r.Bottom - r.Top;

            w.DesktopId = desktops.IdOf(h);
            w.Desktop = desktopIds.IndexOf(w.DesktopId);
            return w;
        }

        static void AddFolders(List<SavedWindow> windows)
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                foreach (dynamic view in shell.Windows())
                {
                    try
                    {
                        var handle = new IntPtr(Convert.ToInt64(view.HWND));
                        SavedWindow w = windows.FirstOrDefault(x => x.Handle == handle);
                        if (w == null) continue;
                        string path = view.Document.Folder.Self.Path;
                        // Every tab reports the same window. Prefer the tab named in the title.
                        string name = view.LocationName;
                        if (w.Folder == null || w.Title.StartsWith(name)) w.Folder = path;
                    }
                    catch (Exception e)
                    {
                        Log.Write("Could not read a folder window: " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Write("Could not list folder windows: " + e.Message);
            }
        }
    }

    // ---------------------------------------------------------------- putting everything back

    class Restorer
    {
        class Slot
        {
            public SavedWindow Saved;
            public IntPtr Handle;
            public DateTime PlacedAt;
            public int Tries;
            public bool ClosedByUser;
        }

        static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(90);
        static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
        static readonly TimeSpan SettleWhenShort = TimeSpan.FromSeconds(10);
        static readonly TimeSpan Watch = TimeSpan.FromSeconds(6);
        static readonly TimeSpan GiveUpWhenNothingNew = TimeSpan.FromSeconds(45);
        static readonly TimeSpan OwnRestoreTime = TimeSpan.FromSeconds(12);
        const int MaxTries = 5;

        readonly Desktops desktops = new Desktops();
        readonly List<Slot> slots;
        readonly List<SavedWindow> skipped = new List<SavedWindow>();
        readonly HashSet<string> started = new HashSet<string>();
        readonly Dictionary<IntPtr, DateTime> firstSeen = new Dictionary<IntPtr, DateTime>();
        readonly Snapshot snapshot;
        List<string> desktopIds;

        public Restorer(Snapshot snapshot)
        {
            this.snapshot = snapshot;
            slots = snapshot.Windows.Select(w => new Slot { Saved = w }).ToList();
        }

        public string Run()
        {
            Log.Write("Restoring " + snapshot.Describe());
            desktops.EnsureCount(snapshot.DesktopCount);
            desktopIds = desktops.Ids();

            List<SavedWindow> open = WindowReader.OpenWindows(desktops, desktopIds);
            List<Launch> launches = Apps.Plan(snapshot.Windows, open, skipped);
            foreach (Launch l in launches) started.Add(l.Key);
            DateTime start = DateTime.UtcNow;

            while (DateTime.UtcNow - start < GiveUpAfter)
            {
                StartDue(launches, open, DateTime.UtcNow - start);
                Assign(open);
                foreach (Slot s in slots.Where(NeedsPlacing)) Place(s);
                if (launches.Count == 0 && slots.All(IsFinished)) break;
                if (DateTime.UtcNow - LastNewWindow(start) > GiveUpWhenNothingNew) break;
                Thread.Sleep(500);
                open = WindowReader.OpenWindows(desktops, desktopIds);
            }

            FixStacking();
            return Report();
        }

        void StartDue(List<Launch> launches, List<SavedWindow> open, TimeSpan elapsed)
        {
            foreach (Launch l in launches.ToList())
            {
                if (l.DelayMs > 0 || l.OnlyIfStillMissing)
                {
                    if (slots.Any(s => s.Saved == l.Window && (s.Handle != IntPtr.Zero || s.ClosedByUser)))
                    {
                        launches.Remove(l);
                        continue;
                    }
                    if (elapsed.TotalMilliseconds < l.DelayMs) continue;
                    if (l.OnlyIfStillMissing && !HasGoneQuiet(l.Key, open)) continue;
                }
                launches.Remove(l);
                try
                {
                    Log.Write("Starting " + l.File);
                    var info = new ProcessStartInfo(l.File, l.Args) { UseShellExecute = true };
                    if (Path.IsPathRooted(l.File)) info.WorkingDirectory = Path.GetDirectoryName(l.File);
                    using (Process.Start(info)) { }
                }
                catch (Exception e)
                {
                    Log.Write("Could not start " + l.File + ": " + e.Message);
                }
            }
        }

        bool HasGoneQuiet(string key, List<SavedWindow> open)
        {
            var seen = open.Where(w => w.Key == key && firstSeen.ContainsKey(w.Handle)).Select(w => firstSeen[w.Handle]).ToList();
            return seen.Count > 0 && DateTime.UtcNow - seen.Max() > OwnRestoreTime;
        }

        DateTime LastNewWindow(DateTime start)
        {
            return firstSeen.Count == 0 ? start : firstSeen.Values.Max();
        }

        // Windows of an app that was already running and didn't need starting are either open now or not coming.
        bool IsWaiting(Slot s)
        {
            if (s.Handle != IntPtr.Zero || s.ClosedByUser || skipped.Contains(s.Saved)) return false;
            return started.Contains(s.Saved.Key) || DateTime.UtcNow - LastNewWindow(DateTime.UtcNow) < SettleWhenShort + Settle;
        }

        bool IsFinished(Slot s)
        {
            return !IsWaiting(s) && (s.Handle == IntPtr.Zero || DateTime.UtcNow - s.PlacedAt > Watch);
        }

        void Assign(List<SavedWindow> open)
        {
            DateTime now = DateTime.UtcNow;
            foreach (SavedWindow w in open.Where(w => !firstSeen.ContainsKey(w.Handle))) firstSeen[w.Handle] = now;

            // A splash screen can get picked first and then close, so free its place again.
            foreach (Slot s in slots.Where(s => s.Handle != IntPtr.Zero && !Native.IsWindow(s.Handle)))
            {
                s.Handle = IntPtr.Zero;
                s.Tries = 0;
                s.ClosedByUser = now - s.PlacedAt > Watch;
            }

            var taken = new HashSet<IntPtr>(slots.Select(s => s.Handle));
            foreach (var app in slots.Where(IsWaiting).GroupBy(s => s.Saved.Key))
            {
                List<Slot> waiting = app.ToList();
                List<SavedWindow> free = open.Where(w => w.Key == app.Key && !taken.Contains(w.Handle)).ToList();
                if (free.Count == 0) continue;

                // Titles are often still loading. Take exact matches now and guess only once no new windows arrive.
                TimeSpan quiet = now - free.Max(w => firstSeen[w.Handle]);
                bool settled = quiet > (free.Count >= waiting.Count ? Settle : SettleWhenShort);
                var pairs = Matcher.Pair(waiting.Select(s => s.Saved).ToList(), free, settled ? 0 : Matcher.Exact);
                foreach (var p in pairs)
                {
                    waiting[p.Key].Handle = free[p.Value].Handle;
                    waiting[p.Key].PlacedAt = now;
                }
            }
        }

        string TargetDesktop(SavedWindow w)
        {
            if (w.Desktop < 0) return null;
            if (desktopIds.Contains(w.DesktopId)) return w.DesktopId;
            return w.Desktop < desktopIds.Count ? desktopIds[w.Desktop] : null;
        }

        bool NeedsPlacing(Slot s)
        {
            if (s.Handle == IntPtr.Zero || s.Tries >= MaxTries) return false;
            if (DateTime.UtcNow - s.PlacedAt > Watch || Native.IsHungAppWindow(s.Handle)) return false;
            string target = TargetDesktop(s.Saved);
            if (target != null && desktops.IdOf(s.Handle) != target) return true;
            return !IsInPosition(s);
        }

        static bool IsInPosition(Slot s)
        {
            int show = Native.Placement(s.Handle).ShowCmd;
            if (s.Saved.State == WindowState.Minimized) return show == Native.SW_SHOWMINIMIZED;
            if (s.Saved.State == WindowState.Maximized) return show == Native.SW_SHOWMAXIMIZED;
            if (show != Native.SW_SHOWNORMAL) return false;
            Native.RECT r;
            Native.GetWindowRect(s.Handle, out r);
            Rectangle want = Native.OnScreen(s.Saved);
            return Math.Abs(r.Left - want.Left) <= 2 && Math.Abs(r.Top - want.Top) <= 2
                && Math.Abs(r.Right - want.Right) <= 2 && Math.Abs(r.Bottom - want.Bottom) <= 2;
        }

        void Place(Slot s)
        {
            s.Tries++;
            if (!IsInPosition(s))
            {
                // Maximizing activates a window, which would pull the user over to its desktop.
                if (!desktops.IsOnCurrent(s.Handle)) desktops.Move(s.Handle, desktops.CurrentId());

                Rectangle r = Native.OnScreen(s.Saved);
                if (Native.Placement(s.Handle).ShowCmd != Native.SW_SHOWNORMAL)
                    Native.ShowWindowAsync(s.Handle, Native.SW_SHOWNOACTIVATE);
                if (s.Saved.State == WindowState.Maximized) r.Inflate(-r.Width / 8, -r.Height / 8);
                Native.SetWindowPos(s.Handle, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
                    Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
                if (s.Saved.State == WindowState.Maximized) Native.ShowWindowAsync(s.Handle, Native.SW_SHOWMAXIMIZED);
                if (s.Saved.State == WindowState.Minimized) Native.ShowWindowAsync(s.Handle, Native.SW_SHOWMINNOACTIVE);
                Thread.Sleep(80);
            }

            string target = TargetDesktop(s.Saved);
            if (target != null && desktops.IdOf(s.Handle) != target) desktops.Move(s.Handle, target);
        }

        // Windows were saved front to back, so raising them back to front gives the same overlap.
        void FixStacking()
        {
            foreach (Slot s in Enumerable.Reverse(slots))
            {
                if (s.Handle == IntPtr.Zero || s.Saved.State == WindowState.Minimized) continue;
                Native.SetWindowPos(s.Handle, IntPtr.Zero, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
            }
        }

        string Report()
        {
            List<string> missing = slots.Where(s => s.Handle == IntPtr.Zero && !s.ClosedByUser).Select(s => s.Saved.Title).ToList();
            string text = "Restored " + (slots.Count - missing.Count) + " of " + slots.Count + " windows.";
            if (missing.Count > 0) text += "\nNot restored: " + string.Join(", ", missing.Take(4)) + (missing.Count > 4 ? "..." : "");
            if (slots.Any(s => s.Handle == IntPtr.Zero && !s.ClosedByUser && Apps.IsChromium(s.Saved) && s.Saved.Tabs == null))
                text += "\nTo reopen single browser windows, use \"Set up browser tabs\" in the menu, then save again.";
            if (!desktops.Supported) text += "\nThis Windows version isn't supported for moving windows between desktops.";
            Log.Write(text.Replace("\n", " "));
            return text;
        }
    }

    // ---------------------------------------------------------------- files

    public static class Store
    {
        const int KeepSaved = 10;
        const int KeepSessions = 5;

        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowSnapshot", "snapshots");

        public static void Write(Snapshot s)
        {
            Directory.CreateDirectory(Folder);
            // One automatic file per sign-in, so a fresh desktop never overwrites the previous session.
            string name = s.Auto ? "auto-" + s.SignIn : "saved-" + s.Taken.ToString("yyyyMMdd-HHmmss");
            WriteFile(Path.Combine(Folder, name + ".json"), new JavaScriptSerializer().Serialize(s));

            foreach (Snapshot old in All().Where(x => x.Auto == s.Auto).Skip(s.Auto ? KeepSessions : KeepSaved))
                File.Delete(old.FilePath);
        }

        // Writes to a temporary file first, so a crash halfway never leaves a broken one.
        public static void WriteFile(string path, string text)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, text);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        public static List<Snapshot> All()
        {
            var list = new List<Snapshot>();
            if (!Directory.Exists(Folder)) return list;
            foreach (string path in Directory.GetFiles(Folder, "*.json"))
            {
                try
                {
                    var s = new JavaScriptSerializer().Deserialize<Snapshot>(File.ReadAllText(path));
                    s.FilePath = path;
                    if (s.Windows != null) list.Add(s);
                }
                catch (Exception e)
                {
                    Log.Write("Could not read " + path + ": " + e.Message);
                }
            }
            return list.OrderByDescending(s => s.Taken).ToList();
        }
    }

    static class Log
    {
        static readonly object Gate = new object();

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    string folder = Path.GetDirectoryName(Store.Folder), path = Path.Combine(folder, "log.txt");
                    Directory.CreateDirectory(folder);
                    if (File.Exists(path) && new FileInfo(path).Length > 500000) File.Delete(path);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + line + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // ---------------------------------------------------------------- tray icon

    class Tray : Form
    {
        const int WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16;
        const int AutoSaveMinutes = 3;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly NotifyIcon icon = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        volatile bool restoring;
        bool endingSession;
        Snapshot offered;

        public Tray()
        {
            IntPtr created = Handle; // the window stays hidden but has to exist to hear about shutdown
            Native.SetProcessShutdownParameters(0x3FF, 0);

            icon.Icon = DrawIcon();
            icon.Text = "Window Snapshot";
            icon.ContextMenuStrip = new ContextMenuStrip();
            icon.ContextMenuStrip.Opening += (s, e) => { BuildMenu(); e.Cancel = false; };
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowMenu(); };
            icon.BalloonTipClicked += (s, e) => { if (offered != null) Restore(offered); };
            icon.Visible = true;

            timer.Interval = AutoSaveMinutes * 60 * 1000;
            timer.Tick += (s, e) => { if (!restoring) InBackground(() => Save(true), null); };
            timer.Start();
            Welcome();
        }

        void Welcome()
        {
            using (RegistryKey own = Registry.CurrentUser.CreateSubKey(@"Software\WindowSnapshot"))
            {
                if (own.GetValue("Asked") == null)
                {
                    own.SetValue("Asked", 1);
                    StartsWithWindows = MessageBox.Show(
                        "Start Window Snapshot when you sign in, so it can offer to bring your windows back?",
                        "Window Snapshot", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                }
            }
            Snapshot last = LastSession(Store.All());
            if (last == null) Tell("Running in the tray. Click the icon to save a snapshot.");
            else Tell("Click here to bring back your last session: " + last.Describe(), last);
        }

        static Snapshot LastSession(List<Snapshot> all)
        {
            string now = Native.SignInId();
            return all.FirstOrDefault(s => s.Auto && s.SignIn != now && s.Windows.Count > 0);
        }

        void ShowMenu()
        {
            Native.SetForegroundWindow(Handle);
            BuildMenu();
            icon.ContextMenuStrip.Show(Cursor.Position);
        }

        void BuildMenu()
        {
            ToolStripItemCollection items = icon.ContextMenuStrip.Items;
            items.Clear();
            List<Snapshot> all = Store.All();
            Snapshot lastSave = all.FirstOrDefault(s => !s.Auto), lastSession = LastSession(all);

            Add(items, "Save snapshot", !restoring, () => InBackground(() => Save(false), Tell));
            items.Add(new ToolStripSeparator());
            AddRestore(items, "Restore last save", lastSave);
            AddRestore(items, "Restore last session", lastSession);

            var older = new ToolStripMenuItem("Other snapshots");
            foreach (Snapshot s in all.Where(s => s != lastSave && s != lastSession))
            {
                Snapshot chosen = s;
                Add(older.DropDownItems, (s.Auto ? "Auto:  " : "Saved:  ") + s.Describe(), !restoring, () => Restore(chosen));
            }
            older.Enabled = older.DropDownItems.Count > 0;
            items.Add(older);

            items.Add(new ToolStripSeparator());
            var startup = new ToolStripMenuItem("Start with Windows") { Checked = StartsWithWindows };
            startup.Click += (s, e) => StartsWithWindows = !StartsWithWindows;
            items.Add(startup);
            Add(items, "Set up browser tabs...", true, SetUpBrowser);
            Add(items, "Open data folder", true, () =>
            {
                Directory.CreateDirectory(Store.Folder);
                Process.Start(Path.GetDirectoryName(Store.Folder));
            });
            Add(items, "Quit", true, () => { icon.Visible = false; Application.Exit(); });
        }

        static void SetUpBrowser()
        {
            BrowserTabs.Register();
            Clipboard.SetText(BrowserTabs.ExtensionFolder);
            MessageBox.Show(
                "To let Window Snapshot save the tabs in each browser window:\n\n" +
                "1. Open chrome://extensions in your browser\n" +
                "2. Turn on Developer mode (top right)\n" +
                "3. Click Load unpacked, paste this path and choose the folder:\n\n" +
                BrowserTabs.ExtensionFolder + "\n\n" +
                "The path has been copied. Your tabs stay on this PC.", "Window Snapshot");
        }

        static void Add(ToolStripItemCollection items, string text, bool enabled, Action click)
        {
            var item = new ToolStripMenuItem(text) { Enabled = enabled };
            item.Click += (s, e) => click();
            items.Add(item);
        }

        void AddRestore(ToolStripItemCollection items, string text, Snapshot s)
        {
            Add(items, s == null ? text : text + ":  " + s.Describe(), s != null && !restoring, () => Restore(s));
        }

        static string Save(bool auto)
        {
            Snapshot s = WindowReader.Take(auto);
            if (s.Windows.Count == 0) return "No open windows to save.";
            Store.Write(s);
            return "Saved " + s.Windows.Count + " windows on " + s.DesktopCount + " desktops.";
        }

        void Restore(Snapshot s)
        {
            if (restoring) return;
            offered = null;
            restoring = true;
            icon.Text = "Window Snapshot: restoring...";
            InBackground(() => new Restorer(s).Run(), text =>
            {
                restoring = false;
                icon.Text = "Window Snapshot";
                Tell(text);
            });
        }

        void Tell(string text)
        {
            Tell(text, null);
        }

        void Tell(string text, Snapshot offer)
        {
            offered = offer;
            icon.ShowBalloonTip(8000, "Window Snapshot", text, ToolTipIcon.None);
        }

        Thread InBackground(Func<string> work, Action<string> done)
        {
            var thread = new Thread(() =>
            {
                string text;
                try
                {
                    text = work();
                }
                catch (Exception e)
                {
                    Log.Write(e.ToString());
                    text = "Something went wrong: " + e.Message;
                }
                if (done != null && !endingSession) BeginInvoke(new Action(() => done(text)));
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return thread;
        }

        static bool StartsWithWindows
        {
            get
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                    return run != null && run.GetValue("WindowSnapshot") != null;
            }
            set
            {
                using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) run.SetValue("WindowSnapshot", "\"" + Application.ExecutablePath + "\"");
                    else run.DeleteValue("WindowSnapshot", false);
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_QUERYENDSESSION)
            {
                if (!endingSession && !restoring)
                {
                    endingSession = true;
                    timer.Stop();
                    // COM is off limits on this thread during this message, so save on another one.
                    InBackground(() => Save(true), null).Join(4000);
                }
                m.Result = new IntPtr(1);
                return;
            }
            if (m.Msg == WM_ENDSESSION && m.WParam == IntPtr.Zero)
            {
                endingSession = false;
                timer.Start();
            }
            base.WndProc(ref m);
        }

        static Icon DrawIcon()
        {
            using (var image = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(image))
            using (var back = new SolidBrush(Color.FromArgb(36, 99, 235)))
            {
                g.FillRectangle(back, 1, 3, 30, 26);
                g.FillRectangle(Brushes.White, 5, 7, 10, 18);
                g.FillRectangle(Brushes.White, 17, 7, 10, 8);
                g.FillRectangle(Brushes.White, 17, 17, 10, 8);
                return Icon.FromHandle(image.GetHicon());
            }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (BrowserTabs.IsHostCall(args))
            {
                BrowserTabs.RunHost(Console.OpenStandardInput());
                return 0;
            }
            if (args.Contains("--save"))
            {
                Store.Write(WindowReader.Take(false));
                return 0;
            }
            if (args.Contains("--restore"))
            {
                Snapshot last = Store.All().FirstOrDefault(s => !s.Auto);
                if (last == null) return 1;
                new Restorer(last).Run();
                return 0;
            }

            bool first;
            using (new Mutex(true, "WindowSnapshot.Tray", out first))
            {
                Application.EnableVisualStyles();
                if (!first)
                {
                    MessageBox.Show("Window Snapshot is already running. Look for its icon near the clock.", "Window Snapshot");
                    return 0;
                }
                using (new Tray()) Application.Run();
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------- Windows API

    static class Native
    {
        public const uint GW_OWNER = 4;
        public const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;
        public const int SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_ASYNCWINDOWPOS = 0x4000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int Length, Flags, ShowCmd, MinX, MinY, MaxX, MaxY;
            public RECT Normal;
        }

        public delegate bool EnumProc(IntPtr h, IntPtr param);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr param);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint command);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h, int command);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder text, int max);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] public static extern bool SetProcessShutdownParameters(uint level, uint flags);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr p, ref int size, StringBuilder id);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr p, int kind, IntPtr buffer, int size, out int needed);
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] static extern bool WTSQuerySessionInformation(IntPtr server, int session, int kind, out IntPtr buffer, out int size);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr buffer);

        public static string Text(IntPtr h)
        {
            var s = new StringBuilder(512);
            GetWindowText(h, s, s.Capacity);
            return s.ToString();
        }

        public static string ClassName(IntPtr h)
        {
            var s = new StringBuilder(256);
            GetClassName(h, s, s.Capacity);
            return s.ToString();
        }

        public static bool IsCloaked(IntPtr h)
        {
            int value;
            return DwmGetWindowAttribute(h, 14, out value, 4) == 0 && value != 0;
        }

        public static WINDOWPLACEMENT Placement(IntPtr h)
        {
            var p = new WINDOWPLACEMENT();
            p.Length = Marshal.SizeOf(p);
            GetWindowPlacement(h, ref p);
            return p;
        }

        // If the monitor a window was on is gone, bring the window onto the main one.
        public static Rectangle OnScreen(SavedWindow w)
        {
            var r = new Rectangle(w.Left, w.Top, w.Width, w.Height);
            Rectangle grab = r;
            grab.Inflate(-Math.Min(40, r.Width / 4), -Math.Min(40, r.Height / 4));
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(grab))) return r;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            r.Width = Math.Min(r.Width, area.Width);
            r.Height = Math.Min(r.Height, area.Height);
            r.X = area.X + (area.Width - r.Width) / 2;
            r.Y = area.Y + (area.Height - r.Height) / 2;
            return r;
        }

        public static void ReadProcess(int pid, SavedWindow w)
        {
            IntPtr p = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (p == IntPtr.Zero) return;
            try
            {
                var text = new StringBuilder(1024);
                int size = text.Capacity;
                if (QueryFullProcessImageName(p, 0, text, ref size)) w.Exe = text.ToString();
                size = text.Capacity;
                if (GetApplicationUserModelId(p, ref size, text) == 0) w.AppId = text.ToString();
                w.Args = Apps.ArgsAfterExe(CommandLine(p));
            }
            finally
            {
                CloseHandle(p);
            }
        }

        static string CommandLine(IntPtr process)
        {
            const int ProcessCommandLineInformation = 60;
            int size;
            NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out size);
            if (size <= 0) return "";
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, size, out size) != 0) return "";
                int bytes = (ushort)Marshal.ReadInt16(buffer);
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return bytes == 0 ? "" : Marshal.PtrToStringUni(text, bytes / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropertyKey
        {
            public Guid Format;
            public int Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PropVariant
        {
            public short Type, R1, R2, R3;
            public IntPtr Value, Value2;
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        interface IPropertyStore
        {
            void GetCount(out int count);
            void GetAt(int index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [DllImport("shell32.dll")]
        static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

        [DllImport("ole32.dll")]
        static extern int PropVariantClear(ref PropVariant value);

        public static void ReadWindowProperties(IntPtr h, out string appId, out string relaunch)
        {
            appId = relaunch = null;
            Guid iid = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            if (SHGetPropertyStoreForWindow(h, ref iid, out store) != 0 || store == null) return;
            try
            {
                relaunch = ReadProperty(store, 2);
                appId = ReadProperty(store, 5);
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        static string ReadProperty(IPropertyStore store, int id)
        {
            const short VT_LPWSTR = 31;
            var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = id };
            PropVariant value;
            if (store.GetValue(ref key, out value) != 0) return null;
            string text = value.Type == VT_LPWSTR ? Marshal.PtrToStringUni(value.Value) : null;
            PropVariantClear(ref value);
            return text;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WTSINFO
        {
            public int State, SessionId, BytesIn, BytesOut, FramesIn, FramesOut, CompressedIn, CompressedOut;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Station;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)] public string Domain;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)] public string User;
            public long Connected, Disconnected, LastInput, Logon, Current;
        }

        static string signInId;

        // Sign-in time rather than boot time, because Fast Startup keeps the old boot time after a shutdown.
        public static string SignInId()
        {
            if (signInId != null) return signInId;
            IntPtr buffer;
            int size;
            if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 24, out buffer, out size)) return signInId = "unknown";
            try
            {
                return signInId = ((WTSINFO)Marshal.PtrToStructure(buffer, typeof(WTSINFO))).Logon.ToString();
            }
            finally
            {
                WTSFreeMemory(buffer);
            }
        }
    }
}
