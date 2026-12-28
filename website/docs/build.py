#!/usr/bin/env python3
"""Builds the documentation pages: each pages/<slug>.html fragment goes into one shared layout, with the sidebar, an
"On this page" list from its headings, previous / next links and a search index (search.json) - no dependencies, so
the Pages workflow needs nothing beyond python3.

    python3 website/docs/build.py <out-dir>      writes <out-dir>/*.html, docs.css, docs.js and search.json
"""
import html
import json
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent

# The sidebar, in reading order: (group, [(slug, title, one-line summary)])
NAV = [
    ("Getting started", [
        ("index", "Introduction", "What ShinyCommander is, and a two-minute tour."),
        ("install", "Install & update", "macOS, Windows and Linux - and how updates arrive."),
        ("basics", "The window", "Ribbon, panels, tabs, the path row, the footer and the command line."),
    ]),
    ("Working with files", [
        ("navigation", "Moving around", "The cursor, folders, history, tabs, drives, the hotlist and the tree."),
        ("selecting", "Marking files", "Insert, Space, groups by mask, and the mouse."),
        ("operations", "File operations", "Copy, move, delete, rename, conflicts, the clipboard and background jobs."),
        ("archives", "Archives", "Archives as folders, Pack and Unpack."),
        ("tools", "Find, rename & compare", "Find files, multi-rename, synchronize folders and compare files."),
    ]),
    ("Seeing files", [
        ("views", "Views & columns", "Details and thumbnails, the Columns screen, custom columns and folder setups."),
        ("preview", "Preview, lister & editors", "The preview panel, F3 and the editors behind F4."),
    ]),
    ("Connecting", [
        ("remote", "Servers & cloud storage", "SFTP, FTP, WebDAV, SMB, Amazon S3 and Azure Blob in a panel."),
        ("git", "Git in the panels", "Branches, badges, commits, pulls and pushes."),
        ("hosting", "Code hosting", "GitHub, GitLab, Gitea and Azure DevOps: repositories, pull requests and CI."),
        ("sharing", "Sharing", "Serve a folder to any browser, the Sharing window and the share sheet."),
    ]),
    ("Reference", [
        ("keyboard", "Keyboard reference", "Every shortcut, for Mac and PC."),
        ("command-line", "Command line & palette", "The command line, the command palette and the terminal."),
        ("settings", "Settings", "Every setting, and how to make the app your own."),
        ("faq", "FAQ & troubleshooting", "Permissions, platform differences and the odd surprise."),
    ]),
]

PAGES = [(group, slug, title, summary) for group, items in NAV for slug, title, summary in items]


def slugify(text):
    text = re.sub(r"<[^>]+>", "", text)
    text = html.unescape(text).lower()
    text = re.sub(r"[^a-z0-9]+", "-", text).strip("-")
    return text or "section"


def add_ids(body):
    """Gives every h2 / h3 an id (unless it has one) and a # link; returns the body and its headings."""
    headings = []
    used = set()

    def repl(m):
        level, attrs, inner = m.group(1), m.group(2) or "", m.group(3)
        found = re.search(r'id="([^"]+)"', attrs)
        hid = found.group(1) if found else slugify(inner)
        base, n = hid, 2
        while hid in used:
            hid = f"{base}-{n}"
            n += 1
        used.add(hid)
        if not found:
            attrs = f' id="{hid}"' + attrs
        text = html.unescape(re.sub(r"<[^>]+>", "", inner)).strip()
        headings.append((int(level), hid, text))
        return f'<h{level}{attrs}>{inner}<a class="anchor" href="#{hid}" aria-label="Link to this section">#</a></h{level}>'

    body = re.sub(r"<h([23])((?:\s[^>]*)?)>(.*?)</h\1>", repl, body, flags=re.S)
    return body, headings


def plain(body):
    text = re.sub(r"<(script|style)[^>]*>.*?</\1>", " ", body, flags=re.S)
    text = re.sub(r"<[^>]+>", " ", text)
    return re.sub(r"\s+", " ", html.unescape(text)).strip()


def sections(body):
    """The page split at its h2 / h3s, for the search index: (id, heading, text)."""
    parts = re.split(r'(<h[23][^>]*id="[^"]+"[^>]*>.*?</h[23]>)', body, flags=re.S)
    out = [("", "", plain(parts[0]))]
    for i in range(1, len(parts), 2):
        hid = re.search(r'id="([^"]+)"', parts[i]).group(1)
        head = plain(re.sub(r'<a class="anchor".*?</a>', "", parts[i]))
        out.append((hid, head, plain(parts[i + 1] if i + 1 < len(parts) else "")))
    return out


def sidebar(current):
    out = []
    here = ' class="on" aria-current="page"'
    for group, items in NAV:
        links = "".join(
            f'<li><a href="{slug}.html"{here if slug == current else ""}>{html.escape(title)}</a></li>'
            for slug, title, _ in items)
        out.append(f'<div class="side-group"><h6>{html.escape(group)}</h6><ul>{links}</ul></div>')
    return "".join(out)


def toc(headings):
    if len(headings) < 2:
        return ""
    items = "".join(
        f'<li class="l{level}"><a href="#{hid}">{html.escape(text)}</a></li>' for level, hid, text in headings)
    return f'<nav class="toc" aria-label="On this page"><h6>On this page</h6><ul>{items}</ul></nav>'


def pager(i):
    links = []
    if i > 0:
        _, slug, title, _ = PAGES[i - 1]
        links.append(f'<a class="prev" href="{slug}.html"><small>Previous</small><b>{html.escape(title)}</b></a>')
    else:
        links.append("<span></span>")
    if i + 1 < len(PAGES):
        _, slug, title, _ = PAGES[i + 1]
        links.append(f'<a class="next" href="{slug}.html"><small>Next</small><b>{html.escape(title)}</b></a>')
    return f'<nav class="pager">{"".join(links)}</nav>'


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    layout = (HERE / "layout.html").read_text()
    index = []
    for i, (group, slug, title, summary) in enumerate(PAGES):
        body = (HERE / "pages" / f"{slug}.html").read_text()
        body, headings = add_ids(body)
        page = (layout
                .replace("{{title}}", html.escape(title))
                .replace("{{summary}}", html.escape(summary))
                .replace("{{group}}", html.escape(group))
                .replace("{{slug}}", slug)
                .replace("{{sidebar}}", sidebar(slug))
                .replace("{{toc}}", toc(headings))
                .replace("{{pager}}", pager(i))
                .replace("{{body}}", body))
        (out / f"{slug}.html").write_text(page)
        for hid, head, text in sections(body):
            index.append({"p": slug, "t": title, "h": head, "a": hid, "x": text[:600]})
    for name in ("docs.css", "docs.js"):
        (out / name).write_text((HERE / name).read_text())
    (out / "search.json").write_text(json.dumps(index, ensure_ascii=False, separators=(",", ":")))
    print(f"docs: {len(PAGES)} pages, {len(index)} search entries -> {out}")


if __name__ == "__main__":
    main()
