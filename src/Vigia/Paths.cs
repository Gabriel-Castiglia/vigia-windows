// Vigia -- paths: how they are compared, what is inside what, and which files are Markdown.
// Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
// Date: December 16, 2026
// SPDX-License-Identifier: GPL-2.0-only

using System.IO;

namespace Vigia;

/// <summary>The rules every part of the program uses for paths. Windows does not tell upper from lower case in them.</summary>
internal static class Paths
{
    public static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> MarkdownExt = new(Cmp) { ".md", ".markdown", ".mdown", ".mkd" };

    /// <summary>True when the name has a Markdown extension. Takes a name or a path.</summary>
    public static bool IsMarkdown(string nameOrPath) => MarkdownExt.Contains(Path.GetExtension(nameOrPath));

    /// <summary>True for what a folder holds, at any depth; the folder itself is not under itself.</summary>
    public static bool IsUnder(string path, string dir) =>
        path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    public static bool IsOrUnder(string path, string dir) => Cmp.Equals(path, dir) || IsUnder(path, dir);

    /// <summary>True when an operation on <paramref name="item"/> reaches this path: the item itself or, for a folder,
    /// what it holds.</summary>
    public static bool Reaches(string item, bool isDir, string? path) =>
        path != null && (isDir ? IsOrUnder(path, item) : Cmp.Equals(path, item));

    /// <summary>True for a path on another computer (\\server\share or a drive mapped to one). Asking whether it exists
    /// may wait many seconds for a server that does not answer.</summary>
    public static bool IsRemote(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return path.Length >= 2 && path[1] == ':' && new DriveInfo(path[..1]).DriveType == DriveType.Network; }
        catch { return false; }
    }
}
