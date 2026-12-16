#!/usr/bin/env python3
"""
The website's downloads (downloads.json), listed from the repository's GitHub releases: every published release,
newest first, with the file each platform downloads. website/downloads.js reads it to point the Download buttons at
the visitor's own file (their system and, where the browser says, their processor) and to offer every other file and
release in the button's menu.

The Website workflow (.github/workflows/pages.yml) runs this before it assembles the site, and the release workflow
runs that once a release is published, so the buttons offer a new release with no edit for it. The file isn't
committed; run this, then website/build.sh --serve, to try the buttons on a local copy of the site.

  tools/website-downloads.py [out.json]     writes website/downloads.json, or out.json
  tools/website-downloads.py --check        lists what it would write, and fails if the newest release lacks a platform

A GitHub token (GH_TOKEN or GITHUB_TOKEN) is used when there is one, for the higher rate limit; the releases are public,
so it isn't needed. Drafts are left out. Prereleases (v1.2.0-beta) are listed and marked: until there is a stable
release they are all there is, and once there is one the buttons offer the newest stable release first.

The names are the release workflow's (release.yml): ShinyCommander-<version>-macos-arm64.zip,
ShinyCommander-<version>-windows-<arch>-setup.exe and ShinyCommander-<version>-linux-<arch>.deb / .rpm.
"""
import json, os, re, sys, urllib.request
from datetime import datetime, timezone
from pathlib import Path

REPO = 'ShinySoftware/Commander'
OUT = Path(__file__).resolve().parent.parent / 'website' / 'downloads.json'

# Each kind of file by what follows the product name and version in its name. The order is the menu's.
KINDS = (
    ('mac', 'arm64', 'zip', '-macos-arm64.zip'),
    ('windows', 'x64', 'exe', '-windows-x64-setup.exe'),
    ('windows', 'arm64', 'exe', '-windows-arm64-setup.exe'),
    ('linux', 'x64', 'deb', '-linux-x64.deb'),
    ('linux', 'x64', 'rpm', '-linux-x64.rpm'),
    ('linux', 'arm64', 'deb', '-linux-arm64.deb'),
    ('linux', 'arm64', 'rpm', '-linux-arm64.rpm'),
)


def fetch(url):
    request = urllib.request.Request(url, headers={'Accept': 'application/vnd.github+json', 'User-Agent': 'website-downloads'})
    token = os.environ.get('GH_TOKEN') or os.environ.get('GITHUB_TOKEN')
    if token:
        request.add_header('Authorization', f'Bearer {token}')
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def releases():
    page, out = 1, []
    while True:
        batch = fetch(f'https://api.github.com/repos/{REPO}/releases?per_page=100&page={page}')
        out.extend(batch)
        if len(batch) < 100:
            return out
        page += 1


def files(release, version):
    by_name = {a['name']: a for a in release['assets']}
    return [{'os': os_, 'arch': arch, 'ext': ext, 'name': a['name'], 'url': a['browser_download_url'], 'size': a['size']}
            for os_, arch, ext, suffix in KINDS
            for a in [by_name.get(f'ShinyCommander-{version}{suffix}')] if a]


def order(version):
    """1.2.0 after 1.2.0-beta2 after 1.2.0-beta1 after 1.1.9."""
    core, _, suffix = version.partition('-')
    numbers = [int(p) if p.isdigit() else 0 for p in core.split('.')]
    tail = [int(p) if p.isdigit() else p for p in re.findall(r'\d+|[a-z]+', suffix.lower())]
    return numbers + [0] * (4 - len(numbers)), not suffix, [(isinstance(p, int), p) for p in tail]


def listing():
    out = []
    for release in releases():
        tag = release['tag_name']
        version = tag[1:] if tag.startswith('v') else tag
        made = files(release, version) if not release['draft'] else []
        if made:
            sums = next((a['browser_download_url'] for a in release['assets'] if a['name'] == 'SHA256SUMS.txt'), None)
            title = re.sub(r'^ShinyCommander\s+v?[\d.]+\S*\s*:?\s*', '', release.get('name') or '').strip()
            out.append({'version': version, 'title': title, 'pre': bool(release['prerelease']),
                        'date': (release.get('published_at') or '')[:10], 'page': release['html_url'], 'sums': sums,
                        'files': made})
    out.sort(key=lambda r: order(r['version']), reverse=True)
    return out


def main(args):
    found = listing()
    if not found:
        print('No published release has any files.', file=sys.stderr)
        return 1
    newest = next((r for r in found if not r['pre']), found[0])
    platforms = sorted({f['os'] for f in newest['files']})
    print(f'{len(found)} releases; the one offered first, {newest["version"]}, has {len(newest["files"])} files for {", ".join(platforms)}')
    if args[:1] == ['--check']:
        for f in newest['files']:
            print(f'  {f["os"]:8} {f["arch"]:6} {f["name"]}')
        return 0 if len(platforms) == 3 else 1
    out = Path(args[0]) if args else OUT
    document = {'repo': REPO, 'made': datetime.now(timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ'), 'releases': found}
    out.write_text(json.dumps(document, ensure_ascii=False, separators=(',', ':')) + '\n')
    print(f'wrote {out}')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
