// The docs' behaviour: keys for this computer, the search (⌘K or /), the contents drawer, "On this page" following the
// scroll, and the screenshot lightbox. Every handler is a named function.

const isMac = /Mac|iPhone|iPad/.test(navigator.platform || navigator.userAgent);
let os = localStorage.getItem("sc-docs-os") || (isMac ? "mac" : "pc");

// ---------------------------------------------------------------- keys
// <span class="combo" data-keys="Primary+Shift+K"></span> is drawn as this computer's keys.
const symbols = {
    mac: { Primary: "⌘", Ctrl: "⌃", Alt: "⌥", Shift: "⇧", Enter: "↩", Backspace: "⌫", Delete: "⌦", Left: "←", Right: "→", Up: "↑", Down: "↓", PageUp: "PgUp", PageDown: "PgDn", Escape: "esc" },
    pc: { Primary: "Ctrl", Ctrl: "Ctrl", Alt: "Alt", Shift: "Shift", Enter: "Enter", Backspace: "Backspace", Delete: "Del", Left: "←", Right: "→", Up: "↑", Down: "↓", PageUp: "PgUp", PageDown: "PgDn", Escape: "Esc" },
};

function renderKeys() {
    for (const combo of document.querySelectorAll(".combo[data-keys]")) {
        combo.innerHTML = "";
        // "Primary+Plus" style names, split on the + between keys
        for (const part of combo.dataset.keys.split("+")) {
            const kbd = document.createElement("kbd");
            kbd.textContent = symbols[os][part] ?? (part === "Plus" ? "+" : part === "Period" ? "." : part === "Comma" ? "," : part === "Backslash" ? "\\" : part);
            combo.append(kbd);
        }
    }
    const flip = document.querySelector(".os-flip");
    if (flip)
        flip.textContent = os === "mac" ? "show Windows & Linux keys" : "show Mac keys";
    const key = document.querySelector(".search-key");
    if (key)
        key.textContent = os === "mac" ? "⌘K" : "Ctrl K";
}

function flipKeys() {
    os = os === "mac" ? "pc" : "mac";
    localStorage.setItem("sc-docs-os", os);
    renderKeys();
}

document.querySelector(".os-flip")?.addEventListener("click", flipKeys);
renderKeys();

// ---------------------------------------------------------------- contents drawer (narrow screens)
const sidebar = document.getElementById("sidebar");
const sideToggle = document.querySelector(".side-toggle");

function toggleSidebar() {
    const open = sidebar.classList.toggle("open");
    sideToggle.setAttribute("aria-expanded", String(open));
}

sideToggle.addEventListener("click", toggleSidebar);
sidebar.querySelector("a.on")?.scrollIntoView({ block: "center" });

// ---------------------------------------------------------------- on this page
const tocLinks = [...document.querySelectorAll(".toc a")];
const tocTargets = tocLinks.map(a => document.getElementById(a.hash.slice(1))).filter(Boolean);
let tocFrame = 0;

function markToc() {
    tocFrame = 0;
    const line = 120;
    let current = tocTargets[0];
    for (const target of tocTargets.filter(t => t.getBoundingClientRect().top < line))
        current = target;
    for (const link of tocLinks)
        link.classList.toggle("on", current && link.hash === `#${current.id}`);
}

function onTocScroll() {
    tocFrame ||= requestAnimationFrame(markToc);
}

if (tocLinks.length > 0) {
    addEventListener("scroll", onTocScroll, { passive: true });
    markToc();
}

// ---------------------------------------------------------------- lightbox
const lightbox = document.querySelector(".lightbox");
const lightboxImage = lightbox.querySelector("img");

function openLightbox(e) {
    lightboxImage.src = e.currentTarget.src;
    lightboxImage.alt = e.currentTarget.alt;
    lightbox.hidden = false;
}

function closeLightbox() {
    lightbox.hidden = true;
    lightboxImage.removeAttribute("src");
}

for (const image of document.querySelectorAll(".prose figure img"))
    image.addEventListener("click", openLightbox);
lightbox.addEventListener("click", closeLightbox);

// ---------------------------------------------------------------- search
const search = document.querySelector(".search");
const searchInput = search.querySelector("input");
const results = search.querySelector(".search-results");
const empty = search.querySelector(".search-empty");
let entries = null;
let hits = [];
let chosen = 0;

async function loadIndex() {
    if (entries)
        return;
    try {
        const response = await fetch("search.json");
        entries = response.ok ? await response.json() : [];
    } catch {
        entries = [];
    }
}

function escapeHtml(text) {
    return text.replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);
}

function highlight(text, words) {
    let out = escapeHtml(text);
    for (const word of words)
        out = out.replace(new RegExp(`(${word.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")})`, "gi"), "<mark>$1</mark>");
    return out;
}

// a snippet of the text around the first word found
function snippet(text, words) {
    const lower = text.toLowerCase();
    const found = words.map(w => lower.indexOf(w)).filter(i => i >= 0);
    const at = found.length > 0 ? Math.max(0, Math.min(...found) - 40) : 0;
    return (at > 0 ? "…" : "") + text.slice(at, at + 160);
}

function score(entry, words) {
    const title = entry.t.toLowerCase();
    const head = entry.h.toLowerCase();
    const body = entry.x.toLowerCase();
    let total = 0;
    for (const word of words) {
        const inHead = head.includes(word) ? 6 : 0;
        const inTitle = title.includes(word) ? 4 : 0;
        const inBody = body.includes(word) ? 1 : 0;
        if (!inHead && !inTitle && !inBody)
            return 0;
        total += inHead + inTitle + inBody;
    }
    return total;
}

function runSearch() {
    const query = searchInput.value.trim().toLowerCase();
    const words = query.split(/\s+/).filter(Boolean);
    hits = words.length === 0 || !entries ? [] : entries
        .map(entry => ({ entry, score: score(entry, words) }))
        .filter(x => x.score > 0)
        .sort((a, b) => b.score - a.score)
        .slice(0, 12)
        .map(x => x.entry);
    chosen = 0;
    results.innerHTML = hits.map((hit, i) => {
        const href = `${hit.p}.html${hit.a ? `#${hit.a}` : ""}`;
        const head = hit.h ? `${highlight(hit.h, words)}<small>${escapeHtml(hit.t)}</small>` : highlight(hit.t, words);
        return `<li><a href="${href}" class="${i === 0 ? "on" : ""}"><b>${head}</b><span>${highlight(snippet(hit.x, words), words)}</span></a></li>`;
    }).join("");
    empty.hidden = !(words.length > 0 && hits.length === 0);
}

function moveChoice(step) {
    const links = [...results.querySelectorAll("a")];
    if (links.length === 0)
        return;
    links[chosen]?.classList.remove("on");
    chosen = (chosen + step + links.length) % links.length;
    links[chosen].classList.add("on");
    links[chosen].scrollIntoView({ block: "nearest" });
}

async function openSearch() {
    search.hidden = false;
    searchInput.value = "";
    results.innerHTML = "";
    empty.hidden = true;
    searchInput.focus();
    await loadIndex();
}

function closeSearch() {
    search.hidden = true;
}

function onSearchKey(e) {
    if (e.key === "ArrowDown") {
        e.preventDefault();
        moveChoice(1);
    } else if (e.key === "ArrowUp") {
        e.preventDefault();
        moveChoice(-1);
    } else if (e.key === "Enter") {
        const link = results.querySelectorAll("a")[chosen];
        if (link)
            location.href = link.href;
    }
}

function onSearchBackdrop(e) {
    if (e.target === search)
        closeSearch();
}

function onGlobalKey(e) {
    const typing = e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement;
    if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        if (search.hidden)
            openSearch();
        else
            closeSearch();
    } else if (e.key === "/" && !typing && search.hidden) {
        e.preventDefault();
        openSearch();
    } else if (e.key === "Escape") {
        if (!search.hidden)
            closeSearch();
        if (!lightbox.hidden)
            closeLightbox();
    }
}

document.querySelector(".search-open").addEventListener("click", openSearch);
searchInput.addEventListener("input", runSearch);
searchInput.addEventListener("keydown", onSearchKey);
search.addEventListener("click", onSearchBackdrop);
document.addEventListener("keydown", onGlobalKey);
