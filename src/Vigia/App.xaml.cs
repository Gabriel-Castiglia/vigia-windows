// Vigia -- start-up: command line, profiles, one instance per profile.
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 10, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.IO;
using System.IO.Pipes;
using System.Windows;

namespace Vigia;

public partial class App : Application
{
    // One running instance per profile: the main one, and each dedicated instance (--profile "Name").
    // The same name is the lock of that instance ("Local\" + name) and the pipe its files are handed over by.
    private static string PipeName => InstanceName(Settings.Profile);

    /// <summary>The name of the instance of a profile (null: the main one). MainWindow.Update.cs waits on its lock.</summary>
    internal static string InstanceName(string? profile) =>
        "Vigia-" + Environment.UserName + (profile == null ? "" : "-p-" + Settings.SafeName(profile.Trim()).ToLowerInvariant());
    private Mutex? _mutex;

    /// <summary>--profile "Name" or --profile=Name: a dedicated instance with its own settings and session.</summary>
    private static string? ProfileArg(string[] args, out int skip)
    {
        skip = -1;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--profile=", StringComparison.OrdinalIgnoreCase)) return args[i][10..].Trim('"');
            if (args[i].Equals("--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { skip = i + 1; return args[i + 1]; }
        }
        return null;
    }

    /// <summary>An error nothing else caught: written to error.log and the drafts of every window saved. An error on the
    /// window's thread is then let go, so the window stays open with what was typed; an error elsewhere still ends the
    /// program, with the log written first.</summary>
    private void CatchUnexpected()
    {
        DispatcherUnhandledException += (_, ev) =>
        {
            Vigia.MainWindow.LogError("window", ev.Exception);
            SaveDrafts();
            ev.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            Vigia.MainWindow.LogError("task", ev.Exception);
            ev.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            Vigia.MainWindow.LogError("program" + (ev.IsTerminating ? " (ending)" : ""), ev.ExceptionObject as Exception);
            try { Dispatcher.Invoke(SaveDrafts); } catch { }
        };
    }

    private void SaveDrafts()
    {
        foreach (var w in Windows.OfType<MainWindow>())
            try { _ = w.SaveAllRecoveryAsync(); } catch { /* best effort */ }
    }

    private void OnStartup(object sender, StartupEventArgs e)
    {
        CatchUnexpected();
        Settings.MigrateFromGryphmark();   // before anything writes under %APPDATA%\Vigia (Settings.cs)
        if (e.Args.Contains("--after-update"))   // run by the installer after an update (MainWindow.Update.cs)
        {
            Vigia.MainWindow.RelaunchAfterUpdate();
            Shutdown();
            return;
        }
        int rc = Array.IndexOf(e.Args, "--render-chrome");
        if (rc >= 0 && rc + 1 < e.Args.Length)
        {
            // a throw-away profile: the pictures open folders and change panes, never the user's own settings
            Settings.Profile = "RenderChrome-" + Guid.NewGuid().ToString("N")[..8];
            var w = new MainWindow(null)
            {
                Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                WindowState = WindowState.Normal, Width = 1200, Height = 820,
            };
            w.Show();
            SelfTest.RenderChrome(w, e.Args[rc + 1]);
            w.Close();
            try { Directory.Delete(Settings.Dir, true); } catch { }
            Shutdown();
            return;
        }
        int st = Array.IndexOf(e.Args, "--self-test");
        if (st >= 0)
        {
            // out of sight: off the screen, never activated, a throw-away profile (MainWindow.SelfTest.cs)
            Settings.Profile = "SelfTest-" + Guid.NewGuid().ToString("N")[..8];
            var t = new MainWindow(null)
            {
                Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                WindowState = WindowState.Normal, Width = 1200, Height = 820,   // never the saved maximised window
                SelfTestLog = st + 1 < e.Args.Length ? e.Args[st + 1] : Path.Combine(Path.GetTempPath(), "vigia-selftest.log"),
            };
            t.Show();
            return;
        }
        // leftovers of the self-test and the pictures (Settings.cs), and the installers of past updates
        _ = Task.Run(() => { Settings.CleanupTestProfiles(); Vigia.MainWindow.CleanupDownloads(); });
        var profile = ProfileArg(e.Args, out int skip);
        if (!string.IsNullOrWhiteSpace(profile)) Settings.Profile = profile.Trim();
        // every file and folder named on the command line (an update reopens all the tabs this way)
        var paths = new List<string>();
        foreach (var a in e.Args.Where((a, i) => i != skip).Select(PathArg).Where(a => !IsOption(a)))
            try { paths.Add(Path.GetFullPath(a)); } catch { /* not a path */ }
        bool newWindow = e.Args.Contains("--new-window");

        // Single instance per profile: hand the files to the running one and leave
        _mutex = new Mutex(true, "Local\\" + PipeName, out bool first);
        if (!first && !newWindow && TrySend(paths))
        {
            Shutdown();
            return;
        }
        Settings.IsSecondary = !first;   // an extra window: the session belongs to the first one
        if (first) StartServer();   // before the window, which takes a while: what others hand over meanwhile waits for it
        var main = new MainWindow(paths);
        main.Show();
        _main = main;
        foreach (var p in _early) main.ActivateFromOtherInstance(p);
        _early.Clear();
    }

    private MainWindow? _main;
    private readonly List<List<string>> _early = new();   // handed over before the window was made

    /// <summary>Explorer passes a drive's root as "D:\", which the command line reads as D:" (a backslash before a quote
    /// makes it a letter): the quote, which no path can have, is the backslash it was.</summary>
    internal static string PathArg(string a) => a.Length > 1 && a.EndsWith('"') ? a[..^1] + "\\" : a;

    /// <summary>An argument that starts with a hyphen is an option, unless a file has that very name ("-notes.md").</summary>
    internal static bool IsOption(string a) => a.StartsWith('-') && (a.StartsWith("--", StringComparison.Ordinal) || !File.Exists(a));

    /// <summary>One path per line; no line at all just brings the running window to the front.</summary>
    private static bool TrySend(List<string> paths)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            c.Connect(5000);   // the first instance may still be starting, or taking the files of another one
            using var w = new StreamWriter(c) { AutoFlush = true };
            foreach (var p in paths) w.WriteLine(p);
            return true;
        }
        catch { return false; }
    }

    private void StartServer()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
                    s.WaitForConnection();
                    using var r = new StreamReader(s);
                    var paths = new List<string>();
                    for (string? line; (line = r.ReadLine()) != null && paths.Count < 256;) if (line.Length > 0) paths.Add(line);
                    Dispatcher.BeginInvoke(() => { if (_main != null) _main.ActivateFromOtherInstance(paths); else _early.Add(paths); });
                }
                catch { Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "single-instance" };
        t.Start();
    }
}
