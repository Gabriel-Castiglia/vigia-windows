// Vigia -- main window: updates that install themselves.
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 20, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace Vigia;

/// <summary>Help → Check for updates (and once a day by itself): when GitHub has a newer release, one question,
/// and then everything happens alone. The installer must carry the author's signature (ECDSA P-256 by one of the
/// author's keys, ReleaseSignature.cs): from 3.6.1 the installer's own, Vigia-Setup-<version>.exe.sig over its bytes;
/// a release without it falls back to the signed list of earlier versions (SHA256SUMS.txt with release.sig, from
/// 3.3.0) and the installer's line in it. A release without a valid signature, or a file that does not match, is
/// thrown away, never run.
/// Every other Vigía window is asked to close (each one saves or asks as when it is closed by hand) and notes how to
/// come back; the installer runs in silence keeping the install options, waits for this window to be gone, and
/// reopens every window that was open, each with its profile and its files. If a window does not close (its question
/// was answered "Cancel"), nothing is installed and the windows that had closed come back.</summary>
public partial class MainWindow
{
    private static string UpdateDir => Path.Combine(Path.GetTempPath(), "VigiaUpdate");
    private static string RelaunchDir => Path.Combine(UpdateDir, "relaunch");
    private static string UpdateEventName => @"Local\Vigia-" + Environment.UserName + "-update";
    private static string CheckStamp => Path.Combine(Settings.BaseDir, "update-check.txt");   // one daily check for all the profiles

    private EventWaitHandle? _updateSignal;
    private bool _updating, _checkingUpdates;

    /// <summary>Called from the constructor: every window listens for the signal of a window that is updating.</summary>
    private void InitUpdate()
    {
        try
        {
            _updateSignal = new EventWaitHandle(false, EventResetMode.ManualReset, UpdateEventName);
            var signal = _updateSignal;
            // Listens for good: a window whose close was cancelled, or an update that did not go on, must still hear
            // the next one. After each signal it waits for the updating window to reset it before listening again.
            new Thread(() =>
            {
                while (true)
                {
                    try { signal.WaitOne(); } catch { return; }
                    Dispatcher.BeginInvoke(CloseForUpdate);
                    try { while (signal.WaitOne(0)) Thread.Sleep(500); } catch { return; }
                }
            }) { IsBackground = true, Name = "update-signal" }.Start();
        }
        catch { }
        if (Environment.GetCommandLineArgs().Contains("--updated"))
            Loaded += (_, _) => Flash(string.Format(Strings.Get("UpdatedTo"), Version));
    }

    private static bool DailyCheckDue()
    {
        try { return !File.Exists(CheckStamp) || (DateTime.UtcNow - File.GetLastWriteTimeUtc(CheckStamp)).TotalHours > 24; }
        catch { return false; }
    }

    private static void StampCheck()
    {
        try { Directory.CreateDirectory(Settings.BaseDir); File.WriteAllText(CheckStamp, DateTime.UtcNow.ToString("o")); } catch { }
    }

    internal static bool IsNewer(string tag, string mine) =>
        System.Version.TryParse(tag.TrimStart('v', 'V'), out var a) && System.Version.TryParse(mine, out var b) && a > b;

    /// <summary>The hash of one file in a SHA256SUMS.txt ("hash  name" or "hash *name" per line), or null.</summary>
    internal static string? HashFor(string sums, string fileName)
    {
        foreach (var raw in sums.TrimStart('﻿').Split('\n'))   // a BOM is not white space to Trim
        {
            var line = raw.Trim();
            int sp = line.IndexOfAny(new[] { ' ', '\t' });
            if (sp != 64) continue;
            var name = line[sp..].Trim().TrimStart('*');
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) return line[..64].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>The files of a release an update needs: the installer, its own signature, and the signed list of
    /// earlier releases. A name becomes a file name in %TEMP%: letters, digits, dot, hyphen and underscore only.</summary>
    internal static (string? Setup, string? SetupName, string? SetupSig, string? Sums, string? Sig) UpdateAssets(IEnumerable<(string Name, string? Url)> assets)
    {
        string? setup = null, setupName = null, sums = null, sig = null;
        var list = assets.ToList();
        foreach (var (name, url) in list)
        {
            if (name.StartsWith("Vigia-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') && url?.StartsWith("https://", StringComparison.Ordinal) == true)
            { setup = url; setupName = name; }
            else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sums = url;
            else if (name.Equals(ReleaseSignature.AssetName, StringComparison.OrdinalIgnoreCase)) sig = url;
        }
        var setupSig = setupName == null ? null
                     : list.FirstOrDefault(a => a.Name.Equals(setupName + ".sig", StringComparison.OrdinalIgnoreCase)).Url;
        return (setup, setupName, setupSig, sums, sig);
    }

    private async Task CheckUpdatesAsync(bool interactive)
    {
        if (_updating || _checkingUpdates) return;   // one check at a time (the daily one and a click, or two clicks)
        if (!interactive && !DailyCheckDue()) return;
        _checkingUpdates = true;
        try
        {
            StampCheck();   // even if it fails (no network): at most one try a day
            using var http = NewHttp(TimeSpan.FromSeconds(10));
            var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
            var page = root.TryGetProperty("html_url", out var hu) ? hu.GetString() : null;
            if (!IsNewer(tag, Version))
            {
                if (interactive) MessageBox.Show(this, string.Format(Strings.Get("UpToDate"), Version), "Vigía", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var assets = UpdateAssets(root.GetProperty("assets").EnumerateArray()
                .Select(a => (a.GetProperty("name").GetString() ?? "", a.GetProperty("browser_download_url").GetString())));
            if (assets.Setup == null || assets.SetupName == null || (assets.SetupSig == null && (assets.Sums == null || assets.Sig == null)))
            {
                // a release without its installer or its signature: only the page can be offered
                if (MessageBox.Show(this, string.Format(Strings.Get("UpdateAvailable"), tag, Version), "Vigía", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes && page != null)
                    OpenLink(page);
                return;
            }
            int r = ChoiceDialog.Ask(this, string.Format(Strings.Get("UpdateAsk"), tag, Version),
                                     new[] { Strings.Get("UpdateLater"), Strings.Get("UpdateNotes"), Strings.Get("UpdateNow") }, 2);
            if (r == 1 && page != null) { OpenLink(page); return; }
            if (r != 2) return;
            await InstallUpdateAsync(tag, assets.Setup, assets.SetupName, assets.SetupSig, assets.Sums, assets.Sig);
        }
        catch (Exception ex)
        {
            if (interactive) MessageBox.Show(this, string.Format(Strings.Get("UpdateError"), ex.Message), "Vigía", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _checkingUpdates = false; }
    }

    private static HttpClient NewHttp(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Vigia/{Version}");
        return http;
    }

    private void UpdateStatusText(string text) { _statusTimer.Stop(); StatusState.Text = text; }

    private async Task InstallUpdateAsync(string tag, string setupUrl, string setupName, string? setupSigUrl, string? sumsUrl, string? sigUrl)
    {
        _updating = true;
        try
        {
            Directory.CreateDirectory(UpdateDir);
            var file = Path.Combine(UpdateDir, setupName);
            using (var http = NewHttp(TimeSpan.FromMinutes(15)))
            {
                // the signature first: without one nothing is downloaded or run. The installer's own when the release
                // has it; else the signed list of earlier releases, which must be valid before the download
                string? setupSignature = null, expected = null;
                if (setupSigUrl != null) setupSignature = await http.GetStringAsync(setupSigUrl);
                else
                {
                    var signature = await http.GetStringAsync(sigUrl!);
                    var sums = await http.GetByteArrayAsync(sumsUrl!);
                    if (!ReleaseSignature.Valid(sums, signature)) throw new InvalidOperationException(Strings.Get("UpdateBadSignature"));
                    expected = HashFor(System.Text.Encoding.UTF8.GetString(sums), setupName)
                               ?? throw new InvalidOperationException(Strings.Get("UpdateNoHash"));
                }
                using (var resp = await http.GetAsync(setupUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? -1, done = 0;
                    await using var input = await resp.Content.ReadAsStreamAsync();
                    await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
                    var buf = new byte[81920];
                    int n, lastPct = -1;
                    while ((n = await input.ReadAsync(buf)) > 0)
                    {
                        await output.WriteAsync(buf.AsMemory(0, n));
                        done += n;
                        int pct = total > 0 ? (int)(done * 100 / total) : -1;
                        if (pct != lastPct) { lastPct = pct; UpdateStatusText(string.Format(Strings.Get("UpdateDownloading"), tag, pct >= 0 ? pct + " %" : (done >> 20) + " MB")); }
                    }
                }
                if (setupSignature != null)
                {
                    if (!ReleaseSignature.Valid(await File.ReadAllBytesAsync(file), setupSignature))
                    {
                        try { File.Delete(file); } catch { }
                        throw new InvalidOperationException(Strings.Get("UpdateBadSignature"));
                    }
                }
                else
                {
                    string actual;
                    await using (var fs = File.OpenRead(file)) actual = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                    if (actual != expected)
                    {
                        try { File.Delete(file); } catch { }
                        throw new InvalidOperationException(Strings.Get("UpdateBadHash"));
                    }
                }
            }

            // the other windows close (each saves or asks, as by hand) and note how to come back
            UpdateStatusText(Strings.Get("UpdateClosing"));
            try { if (Directory.Exists(RelaunchDir)) Directory.Delete(RelaunchDir, true); } catch { }
            Directory.CreateDirectory(RelaunchDir);
            var others = OtherWindows();
            if (others.Count > 0)
            {
                _updateSignal?.Set();
                var end = DateTime.UtcNow.AddMinutes(2);
                while (DateTime.UtcNow < end && others.Any(p => { try { return !p.HasExited; } catch { return false; } }))
                    await Task.Delay(300);
                _updateSignal?.Reset();
                if (others.Any(p => { try { return !p.HasExited; } catch { return false; } }))
                {
                    RelaunchClosed();
                    throw new InvalidOperationException(Strings.Get("UpdateOtherOpen"));
                }
            }
            // and this one: unsaved changes are saved or asked about now
            if (!await ConfirmDiscardAllAsync()) { RelaunchClosed(); _updating = false; UpdateStatus(); return; }
            WriteRelaunch();

            var psi = new ProcessStartInfo(file) { UseShellExecute = true };
            foreach (var a in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/GMWAITPID=" + Environment.ProcessId, "/GMRELAUNCH=1" })
                psi.ArgumentList.Add(a);
            Process.Start(psi);
            SaveTabSession();   // OnClosing skips it once the close is confirmed
            _closingConfirmed = true;
            Close();
        }
        catch (Exception ex)
        {
            _updating = false;
            _updateSignal?.Reset();
            RelaunchClosed();   // whatever closed for the update comes back
            UpdateStatus();
            MessageBox.Show(this, string.Format(Strings.Get("UpdateFailed"), ex.Message), "Vigía", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>The other Vigia processes of this same installation.</summary>
    private static List<Process> OtherWindows()
    {
        var me = Environment.ProcessPath;
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(me ?? "Vigia")))
        {
            try
            {
                if (p.Id == Environment.ProcessId) continue;
                if (string.Equals(p.MainModule?.FileName, me, StringComparison.OrdinalIgnoreCase)) list.Add(p);
            }
            catch { }
        }
        return list;
    }

    /// <summary>Another window is updating: note how to reopen this one, then close as by hand.</summary>
    private void CloseForUpdate()
    {
        if (_updating || SelfTestLog != null) return;
        WriteRelaunch();
        Close();   // a question about unsaved changes may stop it: the update then waits, and gives up after a while
    }

    private string RelaunchFile(int pid) => Path.Combine(RelaunchDir, pid + ".json");

    private void WriteRelaunch()
    {
        try
        {
            Directory.CreateDirectory(RelaunchDir);
            var args = new List<string>();
            if (Settings.Profile != null) { args.Add("--profile"); args.Add(Settings.Profile); }
            if (Settings.IsSecondary) args.Add("--new-window");
            args.AddRange(TabFiles());   // every tab comes back, the shown one last (and shown)
            File.WriteAllText(RelaunchFile(Environment.ProcessId), JsonSerializer.Serialize(args));
        }
        catch { }
    }

    /// <summary>The update did not go on: the windows that had closed for it come back, the others keep going.</summary>
    private static void RelaunchClosed()
    {
        var alive = Process.GetProcesses().Select(p => p.Id).ToHashSet();
        foreach (var f in SafeFiles(RelaunchDir))
        {
            bool parsed = int.TryParse(Path.GetFileNameWithoutExtension(f), out var pid);
            if (pid != Environment.ProcessId && (!parsed || !alive.Contains(pid))) StartSelf(ReadArgs(f).ToArray());   // that window had closed
            try { File.Delete(f); } catch { }
        }
    }

    private static string[] SafeFiles(string dir) { try { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : Array.Empty<string>(); } catch { return Array.Empty<string>(); } }

    private static List<string> ReadArgs(string f)
    {
        try { return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(f)) ?? new(); } catch { return new(); }
    }

    /// <summary>Vigia --after-update (run by the installer): reopens every window that was open. The first window of
    /// each instance (the main one and each dedicated one) first, and the extra windows once their instance is up, so
    /// an extra window never takes the place of its instance's first window.</summary>
    internal static void RelaunchAfterUpdate()
    {
        var files = SafeFiles(RelaunchDir).Select(f => (File: f, Args: ReadArgs(f))).ToList();
        if (files.Count == 0) { StartSelf("--updated"); return; }
        static string? ProfileOf(List<string> a) { int i = a.IndexOf("--profile"); return i >= 0 && i + 1 < a.Count ? a[i + 1] : null; }
        var first = files.Where(x => !x.Args.Contains("--new-window")).ToList();
        var extra = files.Where(x => x.Args.Contains("--new-window")).ToList();
        foreach (var x in first) StartSelf(x.Args.Append("--updated").ToArray());
        // the extra windows need the lock of their instance to exist, or the first of them would become that instance
        var wanted = extra.Select(x => ProfileOf(x.Args)).Where(p => first.Any(f => ProfileOf(f.Args) == p))
                          .Select(p => @"Local\" + App.InstanceName(p)).Distinct().ToList();
        var end = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < end && wanted.Count > 0)
        {
            wanted.RemoveAll(name => { if (!Mutex.TryOpenExisting(name, out var m)) return false; m.Dispose(); return true; });
            if (wanted.Count > 0) Thread.Sleep(200);
        }
        foreach (var x in extra) StartSelf(x.Args.Append("--updated").ToArray());
        foreach (var x in files) try { File.Delete(x.File); } catch { }
    }
}
