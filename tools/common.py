"""What the tools share: the Chromium browser they draw and print with, and the editor page as one file.
Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
Date: December 16, 2026
SPDX-License-Identifier: GPL-2.0-only

    python tools/common.py     prints the path of the browser (build.ps1 prints the manuals with it)
"""
import os
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
WWW = ROOT / "src" / "Vigia" / "wwwroot"
BROWSERS = (
    r"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe", r"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe",
    r"%ProgramFiles%\Google\Chrome\Application\chrome.exe", r"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe",
    r"%ProgramFiles%\BraveSoftware\Brave-Browser\Application\brave.exe", r"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\Application\brave.exe",
    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/Applications/Brave Browser.app/Contents/MacOS/Brave Browser",
)


def find_browser():
    """The first Chromium browser installed; the program ends with a message when there is none."""
    for p in map(os.path.expandvars, BROWSERS):
        if os.path.exists(p):
            return p
    sys.exit("No Chromium browser (Edge, Chrome or Brave) found")


def inline_page(after, before=""):
    """index.html with app.js inside it, to be opened from a file: `before` goes in ahead of the scripts and `after`
    follows app.js. The page's Content-Security-Policy, which allows only the program's own addresses, is taken out
    (the self-test checks it inside the program)."""
    here = WWW.as_uri()
    html = (WWW / "index.html").read_text(encoding="utf-8").replace("https://app.local/", here + "/")
    html = re.sub(r'<meta http-equiv="Content-Security-Policy"[^>]*>', "", html)
    js = (WWW / "app.js").read_text(encoding="utf-8").replace("https://app.local/", here + "/")
    bundle = f'<script src="{here}/lib/bundle.js"></script>'
    html = html.replace(bundle, before + bundle)
    return html.replace(f'<script src="{here}/app.js"></script>', "<script>" + js + "</script>" + after)


if __name__ == "__main__":
    print(find_browser())
