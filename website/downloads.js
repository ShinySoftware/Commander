/*
 * The Download buttons. Each link marked data-download becomes a split button: the button downloads the newest
 * release's file for the visitor's computer (macOS, Windows or Linux and, where the browser says, x64 or Arm64), and
 * the arrow beside it opens a menu with every other file of that release and every earlier release. The platform cards
 * (data-download-os) point at their platform's file the same way, with a chip for each of its other files.
 *
 * The releases come from downloads.json, which tools/website-downloads.py writes from GitHub when the site is deployed,
 * so a release needs no edit here. Without it the page asks GitHub's API for the same list; only when that fails too
 * (offline, rate limited) does every link keep the one it was written with: the Download section, or GitHub's latest.
 */
(() => {
    "use strict";

    const OS_NAMES = { mac: "macOS", windows: "Windows", linux: "Linux" };
    const ARCH_NAMES = { x64: "x64", arm64: "Arm64" };
    const ARROW = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 3v12m0 0-5-5m5 5 5-5M4 19h16"/></svg>';
    const CARET = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg>';
    const X64_HINT = "Not sure? Most PCs are x64.";
    const MAC_HINT = "The Mac version needs Apple silicon (M1 or later).";

    const esc = s => String(s).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
    const buttons = [...document.querySelectorAll("a[data-download]")];
    const cards = [...document.querySelectorAll("[data-download-os]")];

    // ---- the visitor's computer
    // What the user agent string says straight away. sure is whether it named the processor: most browsers say x64
    // whatever they run on, and every Mac says Intel. A phone or tablet gets no guess and picks from the menu.
    function guess() {
        const ua = navigator.userAgent || "";
        const platform = navigator.userAgentData?.platform || navigator.platform || "";
        const both = `${ua} ${platform}`;
        const touchMac = /Macintosh/.test(ua) && navigator.maxTouchPoints > 1;
        if (/Android|iPhone|iPad|iPod/i.test(both) || touchMac)
            return { os: null, arch: null, sure: false, ext: null };
        if (/Windows|Win32|Win64/i.test(both)) {
            const arm = /ARM64|aarch64/i.test(ua);
            return { os: "windows", arch: arm ? "arm64" : "x64", sure: arm, ext: "exe" };
        }
        if (/Mac/i.test(both))
            return { os: "mac", arch: "arm64", sure: false, ext: "zip" };
        if (/Linux|X11|CrOS/i.test(both)) {
            const arm = /aarch64|arm64|armv8/i.test(both);
            const rpm = /Fedora|Red Hat|CentOS|Rocky|AlmaLinux|SUSE|Mageia/i.test(ua);
            return { os: "linux", arch: arm ? "arm64" : "x64", sure: arm || /x86_64|amd64/i.test(both), ext: rpm ? "rpm" : "deb" };
        }
        return { os: null, arch: null, sure: false, ext: null };
    }

    // Chromium browsers say the processor when asked (user agent client hints, https only), which the user agent string
    // no longer does: an Arm laptop running Edge reports x64 there, and so does an Apple silicon Mac.
    async function refine(found) {
        const hints = navigator.userAgentData;
        if (!found.os || !hints?.getHighEntropyValues)
            return found;
        try {
            const values = await hints.getHighEntropyValues(["architecture", "bitness"]);
            if (values.architecture === "arm")
                return { ...found, arch: "arm64", sure: true };
            if (values.architecture === "x86")
                return { ...found, arch: "x64", sure: true };
        } catch {
            // not allowed here: the user agent string's guess stands
        }
        return found;
    }

    // ---- the split buttons, built at once so the page doesn't jump when the list arrives
    let open = null;

    const splits = buttons.map(main => {
        const split = document.createElement("div");
        split.className = "dl-split";
        main.parentNode.insertBefore(split, main);
        split.appendChild(main);
        main.classList.add("dl-main");
        const more = document.createElement("button");
        more.type = "button";
        more.className = "button primary dl-more";
        more.hidden = true;
        more.innerHTML = CARET;
        more.setAttribute("aria-haspopup", "true");
        more.setAttribute("aria-expanded", "false");
        more.setAttribute("aria-label", "Other downloads");
        more.title = "Other platforms and versions";
        const menu = document.createElement("div");
        menu.className = "dl-menu";
        menu.hidden = true;
        menu.setAttribute("role", "dialog");
        menu.setAttribute("aria-label", "Downloads");
        split.append(more, menu);
        return { split, main, more, menu, style: main.dataset.download };
    });

    function close() {
        if (!open)
            return;
        open.menu.hidden = true;
        open.more.setAttribute("aria-expanded", "false");
        open.split.classList.remove("dl-open");
        open = null;
    }

    function onPointerDown(e) {
        if (open && !open.split.contains(e.target))
            close();
    }

    function onKeyDown(e) {
        if (e.key !== "Escape" || !open)
            return;
        const more = open.more;
        close();
        more.focus();
    }

    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);

    // ---- filled in from downloads.json
    const size = bytes => {
        const mb = bytes / 1e6;
        return mb >= 100 ? `${Math.round(mb)} MB` : `${mb.toFixed(1)} MB`;
    };

    const versionName = release => release.version.replace(/-/, " ");

    // The file for this computer in a release: its system and processor, its kind of package, then any of its system's.
    function pick(release, found) {
        const mine = release.files.filter(f => f.os === found.os);
        return mine.find(f => f.arch === found.arch && f.ext === found.ext)
            ?? mine.find(f => f.arch === found.arch)
            ?? mine[0]
            ?? null;
    }

    const fileLabel = f => {
        if (f.os === "mac")
            return "Apple silicon · .zip";
        if (f.os === "windows")
            return `${ARCH_NAMES[f.arch]} installer`;
        return `${ARCH_NAMES[f.arch]} · .${f.ext}`;
    };

    const chipLabel = f => (f.os === "linux" ? `${ARCH_NAMES[f.arch]} .${f.ext}` : ARCH_NAMES[f.arch]);

    // An Intel Mac, when the browser says so: there is no Intel build, so it hears that before it downloads.
    const intelMac = found => found.os === "mac" && found.sure && found.arch === "x64";

    function hintFor(found) {
        if (intelMac(found))
            return MAC_HINT;
        if (found.os && found.os !== "mac" && !found.sure)
            return X64_HINT;
        return "";
    }

    function label(s, release, file, found) {
        const beta = release.pre ? " · beta" : "";
        if (!file) {
            // a phone, or a computer we can't tell: the button takes you to the platforms, the menu has every file
            const sub = `${versionName(release)} · macOS, Windows, Linux`;
            s.main.innerHTML = `${ARROW}<span class="dl-words"><span class="dl-title">Download</span><span class="dl-sub">${esc(sub)}</span></span>`;
            return;
        }
        const osName = OS_NAMES[file.os];
        const archNote = file.os === "mac" ? "Apple silicon" : ARCH_NAMES[file.arch] + (file.os === "linux" ? ` .${file.ext}` : "");
        const title = s.style === "version" ? `Download ShinyCommander ${release.version.replace(/-.*/, "")}` : `Download for ${osName}`;
        const sub = s.style === "version" ? `${osName} · ${archNote}${beta}` : `${versionName(release)} · ${archNote}`;
        s.main.innerHTML = `${ARROW}<span class="dl-words"><span class="dl-title">${esc(title)}</span><span class="dl-sub">${esc(sub)}</span></span>`;
        s.main.href = file.url;
        const hint = file.os === found.os ? hintFor(found) : "";
        s.main.title = file.name + (hint ? ` · ${hint}` : "");
    }

    function menuHtml(list, index, found, repo) {
        const release = list[index];
        const options = list.map((r, i) => {
            // a prerelease's version already says beta; one tagged without a suffix still gets marked
            const tags = [r.pre && !r.version.includes("-") ? "preview" : "", r === list.newest ? "latest" : ""].filter(Boolean).join(", ");
            return `<option value="${i}"${i === index ? " selected" : ""}>${esc(r.version)}${tags ? ` (${tags})` : ""}</option>`;
        }).join("");
        const yours = found.os ? pick(release, found) : null;
        const groups = ["mac", "windows", "linux"]
            .map(os => ({ os, files: release.files.filter(f => f.os === os) }))
            .filter(g => g.files.length > 0)
            .map(g => `<div class="dl-group"><p class="dl-os">${esc(OS_NAMES[g.os])}</p>${g.files.map(f =>
                `<a class="dl-file${f === yours ? " dl-yours" : ""}" href="${esc(f.url)}">
                    <span class="dl-what">${esc(fileLabel(f))}${f === yours ? "<em>This computer</em>" : ""}</span>
                    <span class="dl-size">${esc(size(f.size))}</span></a>`).join("")}</div>`)
            .join("");
        const sums = release.sums ? `<a href="${esc(release.sums)}">SHA256SUMS.txt</a>` : "";
        const hint = hintFor(found);
        return `<div class="dl-head"><label class="dl-ver">Version<select>${options}</select></label>
                ${release.title ? `<p class="dl-name">${esc(release.title)}</p>` : ""}</div>
            ${groups}${hint ? `<p class="dl-hint">${esc(hint)}</p>` : ""}
            <div class="dl-foot"><a href="${esc(release.page)}">What's in ${esc(release.version)}</a>${sums}
                <a href="https://github.com/${esc(repo)}/releases">All releases</a></div>`;
    }

    function wire(s, list, found, repo) {
        function show(index) {
            s.menu.innerHTML = menuHtml(list, index, found, repo);
            s.menu.querySelector("select").addEventListener("change", onVersion);
        }

        function onVersion(e) {
            show(Number(e.target.value));
            s.menu.querySelector("select").focus();
        }

        function onMore() {
            if (open === s) {
                close();
                return;
            }
            close();
            show(list.indexOf(list.newest));
            s.menu.hidden = false;
            s.more.setAttribute("aria-expanded", "true");
            s.split.classList.add("dl-open");
            open = s;
            // opened near the bottom of the window, the menu goes up instead
            const below = innerHeight - s.split.getBoundingClientRect().bottom;
            s.menu.classList.toggle("dl-up", below < Math.min(s.menu.offsetHeight + 16, 440));
            s.menu.querySelector("select").focus();
        }

        s.more.hidden = false;
        s.split.classList.add("dl-ready");
        s.more.addEventListener("click", onMore);
    }

    // A card's link downloads its platform's file for this computer (or the usual one, for another platform's card),
    // and a chip under it offers each of the platform's files.
    function fillCard(card, release, found) {
        const os = card.dataset.downloadOs;
        const usual = { os, arch: os === "mac" ? "arm64" : "x64", ext: os === "linux" ? "deb" : null };
        const file = pick(release, os === found.os ? found : usual);
        const link = card.querySelector(".platform-link");
        if (!file || !link)
            return;
        link.href = file.url;
        link.title = file.name;
        card.classList.toggle("platform-yours", os === found.os);
        const mine = release.files.filter(f => f.os === os);
        const chips = document.createElement("div");
        chips.className = "platform-files";
        chips.innerHTML = mine.map(f =>
            `<a class="platform-file${f === file ? " chosen" : ""}" href="${esc(f.url)}" title="${esc(`${f.name} · ${size(f.size)}`)}">${esc(chipLabel(f))}</a>`).join("");
        card.querySelector(".platform-files")?.remove();
        if (mine.length > 1)
            card.appendChild(chips);
        const note = card.querySelector(".platform-version") ?? document.createElement("small");
        note.className = "platform-version";
        note.textContent = `${versionName(release)}${os === found.os ? " · this computer" : ""}`;
        link.after(note);
    }

    // ---- where the list comes from
    const REPO = "ShinySoftware/Commander";
    // Each kind of file by what follows the product name and version in its name (release.yml's names).
    const KINDS = [
        ["mac", "arm64", "zip", "-macos-arm64.zip"],
        ["windows", "x64", "exe", "-windows-x64-setup.exe"],
        ["windows", "arm64", "exe", "-windows-arm64-setup.exe"],
        ["linux", "x64", "deb", "-linux-x64.deb"],
        ["linux", "x64", "rpm", "-linux-x64.rpm"],
        ["linux", "arm64", "deb", "-linux-arm64.deb"],
        ["linux", "arm64", "rpm", "-linux-arm64.rpm"],
    ];

    async function fromSite() {
        const response = await fetch("downloads.json", { cache: "no-cache" });
        return response.ok ? response.json() : null;
    }

    // Without downloads.json (a local copy, or a deploy that couldn't list them) the page asks GitHub itself, the same
    // way tools/website-downloads.py does, so the buttons still download a file rather than open the releases page.
    async function fromGitHub() {
        const response = await fetch(`https://api.github.com/repos/${REPO}/releases?per_page=100`, { headers: { Accept: "application/vnd.github+json" } });
        if (!response.ok)
            return null;
        const releases = await response.json();
        const toRelease = r => {
            const version = r.tag_name.replace(/^v/, "");
            const byName = new Map(r.assets.map(a => [a.name, a]));
            const files = KINDS
                .map(([os, arch, ext, suffix]) => ({ os, arch, ext, asset: byName.get(`ShinyCommander-${version}${suffix}`) }))
                .filter(k => k.asset)
                .map(k => ({ os: k.os, arch: k.arch, ext: k.ext, name: k.asset.name, url: k.asset.browser_download_url, size: k.asset.size }));
            return {
                version,
                title: (r.name || "").replace(/^ShinyCommander\s+v?[\d.]+\S*\s*:?\s*/, "").trim(),
                pre: r.prerelease,
                page: r.html_url,
                sums: byName.get("SHA256SUMS.txt")?.browser_download_url ?? null,
                files,
            };
        };
        // GitHub lists them newest first, which is the order wanted
        return { repo: REPO, releases: releases.filter(r => !r.draft).map(toRelease) };
    }

    async function releaseList() {
        try {
            const data = await fromSite();
            if (data?.releases?.length)
                return data;
        } catch {
            // not deployed with the list: ask GitHub
        }
        try {
            return await fromGitHub();
        } catch {
            return null; // offline, or rate limited: the links keep the ones they were written with
        }
    }

    async function start() {
        if (buttons.length === 0 && cards.length === 0)
            return;
        const data = await releaseList();
        if (!data)
            return;
        const list = (data.releases || []).filter(r => r.files?.length > 0);
        if (list.length === 0)
            return;
        // the newest stable release once there is one; until then, the newest beta
        list.newest = list.find(r => !r.pre) ?? list[0];
        const repo = data.repo || REPO;
        const found = await refine(guess());
        const file = found.os ? pick(list.newest, found) : null;
        for (const s of splits) {
            label(s, list.newest, file, found);
            wire(s, list, found, repo);
        }
        for (const card of cards)
            fillCard(card, list.newest, found);
    }

    start();
})();
