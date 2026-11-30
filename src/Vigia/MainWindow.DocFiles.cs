// Vigia -- main window: the document's files for the page (pictures, links), as on the Mac.
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: November 16, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Vigia;

/// <summary>The page reaches the document's files at https://doc.local/&lt;absolute path&gt; (C%3A/Docs/…, or
/// UNC/server/share/… for a network path), served here, as the Mac serves gm-doc://doc/&lt;path&gt;. Before 2.0.0
/// doc.local was the document's folder itself, so ../picture.png and [link](../other.md) pointed into that folder
/// and never reached the file. What is served: what the document may reach (its folder, and every folder of the
/// Files panel when it is inside one of them, as Wiki.swift's reach), and a picture from anywhere on the computer;
/// nothing else.</summary>
public partial class MainWindow
{
    private const string DocHost = "https://doc.local/";
    private static readonly string[] PictureExt = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg", ".avif", ".ico" };
    private static readonly Dictionary<string, string> Mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
        [".webp"] = "image/webp", [".bmp"] = "image/bmp", [".svg"] = "image/svg+xml", [".avif"] = "image/avif",
        [".ico"] = "image/x-icon", [".pdf"] = "application/pdf", [".md"] = "text/plain; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8",
    };

    private static bool IsPicture(string p) => PictureExt.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase);

    /// <summary>The page's address of a file or folder: https://doc.local/C%3A/a%20b/c.</summary>
    internal static string DocUrl(string fullPath)
    {
        var p = Path.GetFullPath(fullPath);
        var segs = p.StartsWith(@"\\") ? new[] { "UNC" }.Concat(p[2..].Split('\\')) : p.Split('\\');
        return DocHost + string.Join("/", segs.Where(s => s.Length > 0).Select(Uri.EscapeDataString));
    }

    /// <summary>The page base for a document: its folder's address with a final slash, as JavaScript ("null": none).</summary>
    private static string DocBaseJs(string? docPath) =>
        docPath == null ? "null" : Q(DocUrl(Path.GetDirectoryName(Path.GetFullPath(docPath))!) + "/");

    /// <summary>The file a doc.local address stands for, or null.</summary>
    internal static string? DocPath(string uri)
    {
        if (!uri.StartsWith(DocHost, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = uri[DocHost.Length..];
        int cut = rest.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) rest = rest[..cut];
        var segs = rest.Split('/').Where(s => s.Length > 0).Select(Uri.UnescapeDataString).ToList();
        if (segs.Count == 0) return null;
        string joined;
        if (segs[0].Equals("UNC", StringComparison.OrdinalIgnoreCase) && segs.Count >= 3) joined = @"\\" + string.Join("\\", segs.Skip(1));
        else if (segs[0].Length == 2 && char.IsAsciiLetter(segs[0][0]) && segs[0][1] == ':') joined = segs[0] + "\\" + string.Join("\\", segs.Skip(1));
        else return null;
        if (joined.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        try { return Path.GetFullPath(joined); } catch { return null; }
    }

    /// <summary>True when the shown document may reach this path (its folder, or the panel's folders it is in).</summary>
    private bool InReach(string path) => InReach(path, _path);

    /// <summary>The same for any document: each tab's page asks for its own document's files.</summary>
    private bool InReach(string path, string? docPath) =>
        docPath != null && Wiki.Reach(Path.GetDirectoryName(docPath), _roots).Any(r => Wiki.Inside(path, r));

    /// <summary>A picture on this computer shows from anywhere, as before. One on another computer (\\server\share\...)
    /// only from the document's folder or the folders of the Files panel: reaching a server makes Windows send it the
    /// user's credentials, and a document downloaded from the internet could name any server.</summary>
    private bool PictureAllowed(string path, string? docPath)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        if (docPath != null && Path.GetDirectoryName(docPath) is { } dir && Wiki.Inside(path, dir)) return true;
        return _roots.Any(r => Wiki.Inside(path, r)) || InReach(path, docPath);
    }

    private void InitDocFiles(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter(DocHost + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnDocRequest;
    }

    private async void OnDocRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (sender is not CoreWebView2 core) return;
            var env = core.Environment;
            var path = DocPath(e.Request.Uri);
            var docPath = TabOf(core)?.Path;
            if (path == null || !((IsPicture(path) && PictureAllowed(path, docPath)) || InReach(path, docPath)))
            {
                e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            var deferral = e.GetDeferral();
            try
            {
                var bytes = await Task.Run(() => File.Exists(path) ? File.ReadAllBytes(path) : null);   // a large picture: off the window's thread
                if (bytes == null) { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); return; }
                var type = Mime.TryGetValue(Path.GetExtension(path), out var t) ? t : "application/octet-stream";
                e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", $"Content-Type: {type}\r\nCache-Control: no-cache");
            }
            catch { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); }
            finally { deferral.Complete(); }
        }
        catch (Exception ex) { LogError("OnDocRequest", ex); }
    }

    /// <summary>An exported page's pictures from this computer, written into it as data: addresses, so the page shows
    /// them anywhere: a doc.local address means nothing outside Vigía. A ![[name]] is looked for as the page does; a
    /// picture that is missing, not allowed (PictureAllowed) or over 25 MB keeps its address.</summary>
    private string EmbedPictures(string body, string? docPath)
    {
        string? docDir = docPath != null ? Path.GetDirectoryName(docPath) : null;
        var panel = _roots.ToList();
        return System.Text.RegularExpressions.Regex.Replace(body, @"<img\b[^>]*>", m =>
        {
            var tag = m.Value;
            var src = System.Text.RegularExpressions.Regex.Match(tag, @"\ssrc=""([^""]*)""");
            if (!src.Success) return tag;
            try
            {
                var file = DocPath(System.Net.WebUtility.HtmlDecode(src.Groups[1].Value));
                if ((file == null || !File.Exists(file)) && System.Text.RegularExpressions.Regex.Match(tag, @"\sdata-embed=""([^""]*)""") is { Success: true } embed)
                    file = Wiki.FindFile(System.Net.WebUtility.HtmlDecode(embed.Groups[1].Value), docDir, panel);
                if (file == null || !IsPicture(file) || !PictureAllowed(file, docPath) || !File.Exists(file) || new FileInfo(file).Length > 25_000_000) return tag;
                var data = $"data:{Mime[Path.GetExtension(file)]};base64,{Convert.ToBase64String(File.ReadAllBytes(file))}";
                return tag[..src.Groups[1].Index] + data + tag[(src.Groups[1].Index + src.Groups[1].Length)..];
            }
            catch { return tag; }   // unreadable: the address stays
        });
    }

    /// <summary>KaTeX's style sheet with its fonts written into it as data: addresses, so an exported page with formulas
    /// shows them without a network connection too (it used to load the sheet from a CDN). Only the WOFF2 file of each
    /// font is kept, the format every current browser reads.</summary>
    internal static string KatexCssInline(string libDir)
    {
        var css = File.ReadAllText(Path.Combine(libDir, "katex.min.css"));
        return System.Text.RegularExpressions.Regex.Replace(css,
            @"url\(fonts/([\w-]+)\.woff2\) format\(""woff2""\)(,url\(fonts/[^)]+\) format\(""[^""]+""\))*",
            m => "url(data:font/woff2;base64," +
                 Convert.ToBase64String(File.ReadAllBytes(Path.Combine(libDir, "fonts", m.Groups[1].Value + ".woff2")))
                 + ") format(\"woff2\")");
    }

    /// <summary>A ![[name]] picture that did not load beside the document: the file of that name in the open folders.</summary>
    private async Task FindFileAsync(string name)
    {
        var asker = _cur;   // the answer goes to this page, even if another tab is shown by then
        string? docDir = _path != null ? Path.GetDirectoryName(_path) : null;
        var panel = _roots.ToList();
        var f = await Task.Run(() => Wiki.FindFile(name, docDir, panel));   // a disk walk: off the window's thread
        if (asker.Ready) await JsIn(asker, $"mdApp.fileFound({Q(name)},{(f != null ? Q(DocUrl(f)) : "null")})");
    }
}
