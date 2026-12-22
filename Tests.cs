using System;
using System.Collections.Generic;
using System.Linq;

namespace WindowSnapshot
{
    static class Tests
    {
        static int failed;

        static void Check(string name, bool ok)
        {
            Console.WriteLine((ok ? "ok    " : "FAIL  ") + name);
            if (!ok) failed++;
        }

        static SavedWindow Win(string exe, string title, int pid)
        {
            return new SavedWindow { Exe = exe + ".exe", Title = title, Pid = pid, Args = "" };
        }

        static BrowserTabs.TabWindow Tabs(string title, string url)
        {
            return new BrowserTabs.TabWindow { ActiveTitle = title, Tabs = new List<string> { url } };
        }

        static EditorProjects.Project Project(string uri, int age)
        {
            return new EditorProjects.Project { Uri = uri, Name = EditorProjects.NameOf(uri), LastUsed = new DateTime(2026, 1, 1).AddDays(age) };
        }

        static List<Launch> Plan(params SavedWindow[] saved)
        {
            return Apps.Plan(saved.ToList(), new List<SavedWindow>(), new List<SavedWindow>());
        }

        static int Main()
        {
            Check("args after a quoted path", Apps.ArgsAfterExe("\"C:\\My Apps\\a.exe\" -x \"b c\"") == "-x \"b c\"");
            Check("args after an unquoted path with spaces", Apps.ArgsAfterExe("C:\\My Apps\\a.exe -x") == "-x");
            Check("no args", Apps.ArgsAfterExe("a.exe") == "" && Apps.ArgsAfterExe("") == "");

            var plan = Plan(Win("chrome", "Mail", 1), Win("chrome", "Docs", 1));
            Check("two chrome windows start chrome once", plan.Count == 1 && plan[0].Args == "--restore-last-session");

            var second = Win("chrome", "Docs", 1);
            second.Relaunch = "\"C:\\chrome.exe\" --profile-directory=\"Profile 1\"";
            plan = Plan(Win("chrome", "Mail", 1), second);
            Check("each chrome profile is started", plan.Count == 2 && plan[1].Args.Contains("\"Profile 1\""));

            var app = Win("chrome", "YT Music", 1);
            app.Relaunch = "\"C:\\chrome_proxy.exe\" --profile-directory=Default --app-id=abcdef";
            plan = Plan(app);
            Check("web app gets its own delayed start", plan.Count == 1 && plan[0].DelayMs > 0 && plan[0].Args.EndsWith("--app-id=abcdef"));

            var code = Win("Code", "main.py", 5);
            code.Args = "C:\\repo";
            plan = Plan(code);
            Check("vs code restores itself first, then fills gaps", plan.Count == 2 && plan[0].Args == "" && plan[1].OnlyIfStillMissing);

            var tray = Win("Spotify", "Spotify", 9);
            tray.Args = "--autostart --minimized";
            Check("start-hidden flags are dropped", Plan(tray).Single().Args == "");

            var skipped = new List<SavedWindow>();
            var script = Win("python", "deploy", 7);
            script.ClassName = "ConsoleWindowClass";
            script.Args = "deploy.py";
            plan = Apps.Plan(new List<SavedWindow> { script }, new List<SavedWindow>(), skipped);
            Check("scripts are not run again", plan.Count == 0 && skipped.Single() == script);

            var open = new List<SavedWindow> { Win("chrome", "Mail", 2) };
            plan = Apps.Plan(new List<SavedWindow> { Win("chrome", "Mail", 1) }, open, skipped);
            Check("an open app is not started twice", plan.Count == 0);

            var kept = Win("chrome", "Mail - Google Chrome", 1);
            var closed = Win("chrome", "GitHub - Google Chrome", 1);
            closed.Tabs = new List<string> { "https://github.com", "https://a.com/?q=\"x\"" };
            open = new List<SavedWindow> { Win("chrome", "Mail - Google Chrome", 1) };
            plan = Apps.Plan(new List<SavedWindow> { closed, kept }, open, new List<SavedWindow>());
            Check("a closed chrome window reopens while another is open", plan.Count == 1 && !plan[0].OnlyIfStillMissing
                && plan[0].Args == "--new-window \"https://github.com\" \"https://a.com/?q=%22x%22\"");
            closed.Tabs = new List<string>();
            plan = Apps.Plan(new List<SavedWindow> { closed, kept }, open, new List<SavedWindow>());
            Check("a window with only browser pages reopens blank", plan.Count == 1 && plan[0].Args == "--new-window");
            plan = Plan(closed, kept);
            Check("a fresh chrome start restores first, then fills gaps", plan.Count == 2
                && plan[0].Args == "--restore-last-session" && plan[1].OnlyIfStillMissing);

            var github = Win("chrome", "GitHub - Google Chrome", 1);
            var video = Win("chrome", "GitHub tutorial - YouTube - Google Chrome", 1);
            BrowserTabs.Match(new List<SavedWindow> { github, video }, new List<BrowserTabs.TabWindow>
            {
                Tabs("GitHub", "https://github.com/"), Tabs("GitHub tutorial - YouTube", "https://youtube.com/")
            });
            Check("tabs go to the right window", github.Tabs[0].Contains("github.com") && video.Tabs[0].Contains("youtube"));

            var known = new List<EditorProjects.Project>
            {
                Project("file:///c%3A/dev/tutr", 1), Project("file:///c%3A/old/tutr", 0), Project("file:///c%3A/dev/my%20app", 0),
                Project("file:///c%3A/dev/all.code-workspace", 0)
            };
            Check("editor folder found from the title", EditorProjects.Find("main.py - tutr - Visual Studio Code", known) == known[0].Uri);
            Check("editor folder with a space, unsaved file", EditorProjects.Find("\u25cf a.md - My App - Cursor", known) == known[2].Uri);
            Check("editor workspace", EditorProjects.Find("a.md - all (Workspace) - Visual Studio Code", known) == known[3].Uri);
            Check("editor window with no folder", EditorProjects.Find("notes.md - Visual Studio Code", known) == null);

            var codeA = Win("Code", "main.py - tutr - Visual Studio Code", 5);
            codeA.Project = known[0].Uri;
            var codeB = Win("Code", "Visual Studio Code", 5);
            plan = Apps.Plan(new List<SavedWindow> { codeA, codeB }, new List<SavedWindow> { Win("Code", "Visual Studio Code", 5) }, new List<SavedWindow>());
            Check("a closed editor window reopens in its folder", plan.Count == 1
                && plan[0].Args == "--new-window --folder-uri \"file:///c%3A/dev/tutr\"");

            var folderA = Win("explorer", "Docs", 3);
            folderA.Folder = @"C:\Docs";
            var folderB = Win("explorer", "This PC", 3);
            folderB.Folder = "::{20D04FE0}";
            plan = Plan(folderA, folderB);
            Check("each folder reopens", plan.Count == 2 && plan[0].Args == "\"C:\\Docs\"" && plan[1].Args == "\"shell:::{20D04FE0}\"");

            var saved = new List<SavedWindow> { Win("chrome", "(2) Inbox - Chrome", 1), Win("chrome", "LeetCode - Chrome", 1) };
            var now = new List<SavedWindow> { Win("chrome", "LeetCode - Chrome", 2), Win("chrome", "(5) Inbox - Chrome", 2), Win("Code", "x", 3) };
            var pairs = Matcher.Pair(saved, now, 0);
            Check("changed titles still pair up", pairs[0] == 1 && pairs[1] == 0);
            pairs = Matcher.Pair(saved, now, Matcher.Exact);
            Check("only exact titles before things settle", pairs.Count == 1 && pairs[1] == 0);

            Console.WriteLine(failed == 0 ? "All passed" : failed + " failed");
            return failed;
        }
    }
}
