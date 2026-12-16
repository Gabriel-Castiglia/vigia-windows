"""Builds a file:// page from wwwroot with a sample document, for the pictures of the views in the manuals
(docs/img/visual_*, source_* and preview_*):

    python tools/make_test_page.py visual|source|preview light|dark en|es|ja page.html

Copyright (C) 2026 Gabriel Castiglia. Licensed under the GNU GPL, version 2 only.
Date: November 10, 2026
SPDX-License-Identifier: GPL-2.0-only
"""
import sys, json, pathlib
from common import ROOT as root, inline_page
mode, theme, lang, out = sys.argv[1], sys.argv[2], sys.argv[3], pathlib.Path(sys.argv[4])
# the sample in the page's language (sample.es.md, sample.ja.md), English otherwise
sample = root / "tools" / f"sample.{lang}.md"
md = (sample if sample.exists() else root / "tools" / "sample.md").read_text(encoding="utf-8")
start = "<script>mdApp.init(%s,%s,%s);mdApp.load(%s,null);</script>" % (json.dumps(lang), json.dumps(theme), json.dumps(mode), json.dumps(md))
out.write_text(inline_page(start), encoding="utf-8")
print(out.as_uri())
