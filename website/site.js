// The product page's behaviour: the lightbox, the menu, the F-key bar, the tour, the light / dark slider, the keyboard
// section's Mac / PC switch, the gallery strip and the reveals. Every handler is a named function.

const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
const isMac = /Mac|iPhone|iPad/.test(navigator.platform || navigator.userAgent);

// ---------------------------------------------------------------- lightbox
const lightbox = document.querySelector(".lightbox");
const lightboxImage = lightbox.querySelector("img");

function openLightbox(e) {
    const source = e.currentTarget.querySelector("img");
    lightboxImage.src = source.src;
    lightboxImage.alt = source.alt;
    lightbox.hidden = false;
}

function closeLightbox() {
    lightbox.hidden = true;
    lightboxImage.removeAttribute("src");
}

for (const figure of document.querySelectorAll("[data-zoom]"))
    figure.addEventListener("click", openLightbox);
lightbox.addEventListener("click", closeLightbox);

// ---------------------------------------------------------------- top bar
const topbar = document.querySelector(".topbar");
const menuButton = document.querySelector(".menu-toggle");
const topLinks = document.getElementById("toplinks");

function onScroll() {
    topbar.classList.toggle("scrolled", scrollY > 8);
}

function toggleMenu() {
    const open = topLinks.classList.toggle("open");
    menuButton.setAttribute("aria-expanded", String(open));
}

function closeMenu() {
    topLinks.classList.remove("open");
    menuButton.setAttribute("aria-expanded", "false");
}

addEventListener("scroll", onScroll, { passive: true });
onScroll();
menuButton.addEventListener("click", toggleMenu);
for (const link of topLinks.querySelectorAll("a"))
    link.addEventListener("click", closeMenu);

// ---------------------------------------------------------------- the F-key bar
const fkeys = [...document.querySelectorAll(".fkey")];
const fbarOut = document.querySelector(".fbar-out");

function showKey(button) {
    for (const key of fkeys)
        key.classList.toggle("on", key === button);
    const name = button.textContent.replace(button.querySelector("kbd").textContent, "").trim();
    fbarOut.innerHTML = "";
    const strong = document.createElement("strong");
    strong.textContent = name;
    const sep = document.createElement("span");
    sep.className = "sep";
    sep.textContent = "—";
    const say = document.createElement("span");
    say.textContent = button.dataset.say;
    fbarOut.append(strong, sep, say);
}

function onFKeyClick(e) {
    showKey(e.currentTarget);
}

// pressing the real key lights its button - F5 would reload the page, so the bar keeps it
function onKeyDown(e) {
    if (e.key === "Escape" && !lightbox.hidden) {
        closeLightbox();
        return;
    }
    const target = e.target;
    const typing = target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement || target instanceof HTMLSelectElement;
    const name = (e.altKey ? "Alt+" : "") + e.key;
    const button = typing ? null : fkeys.find(x => x.dataset.key === name);
    if (button) {
        e.preventDefault();
        showKey(button);
        button.animate?.([{ transform: "scale(.94)" }, { transform: "scale(1)" }], { duration: 180, easing: "ease-out" });
    }
}

for (const key of fkeys)
    key.addEventListener("click", onFKeyClick);
document.addEventListener("keydown", onKeyDown);

// on a PC the Find key reads Alt+F7
if (!isMac) {
    const find = fkeys.find(x => x.dataset.key === "Alt+F7");
    if (find)
        find.querySelector("kbd").textContent = "Alt+F7";
}

// ---------------------------------------------------------------- tour
const tourTabs = [...document.querySelectorAll(".tour-tab")];

function selectTour(tab) {
    for (const t of tourTabs) {
        const on = t === tab;
        t.setAttribute("aria-selected", String(on));
        t.tabIndex = on ? 0 : -1;
        document.getElementById(t.getAttribute("aria-controls")).classList.toggle("on", on);
    }
}

function onTourClick(e) {
    selectTour(e.currentTarget);
}

function onTourKey(e) {
    const step = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[e.key];
    if (!step)
        return;
    e.preventDefault();
    const next = tourTabs[(tourTabs.indexOf(e.currentTarget) + step + tourTabs.length) % tourTabs.length];
    selectTour(next);
    next.focus();
}

for (const tab of tourTabs) {
    tab.addEventListener("click", onTourClick);
    tab.addEventListener("keydown", onTourKey);
}
if (tourTabs.length > 0)
    selectTour(tourTabs[0]);

// ---------------------------------------------------------------- light / dark slider
const compare = document.querySelector(".compare");
const compareRange = compare?.querySelector("input");

function onCompare() {
    compare.style.setProperty("--split", `${compareRange.value}%`);
}

compareRange?.addEventListener("input", onCompare);

// ---------------------------------------------------------------- keys for this computer
const symbols = {
    mac: { Primary: "⌘", Ctrl: "⌃", Alt: "⌥", Shift: "⇧", Enter: "↩", Backspace: "⌫", Left: "←", Right: "→", Up: "↑", Down: "↓", Tab: "⇥ Tab" },
    pc: { Primary: "Ctrl", Ctrl: "Ctrl", Alt: "Alt", Shift: "Shift", Enter: "Enter", Backspace: "Backspace", Left: "←", Right: "→", Up: "↑", Down: "↓", Tab: "Tab" },
};

function renderKeys(os) {
    for (const combo of document.querySelectorAll(".combo[data-keys]")) {
        combo.innerHTML = "";
        for (const part of combo.dataset.keys.split("+")) {
            const kbd = document.createElement("kbd");
            kbd.textContent = symbols[os][part] ?? part;
            combo.append(kbd);
        }
    }
    for (const button of document.querySelectorAll(".os-switch button"))
        button.setAttribute("aria-pressed", String(button.dataset.os === os));
}

function onOsClick(e) {
    renderKeys(e.currentTarget.dataset.os);
}

for (const button of document.querySelectorAll(".os-switch button"))
    button.addEventListener("click", onOsClick);
renderKeys(isMac ? "mac" : "pc");

// ---------------------------------------------------------------- gallery strip
const strip = document.querySelector(".strip");

function onStripNav(e) {
    const step = Number(e.currentTarget.dataset.strip);
    strip.scrollBy({ left: step * Math.min(strip.clientWidth * 0.8, 1080), behavior: still ? "auto" : "smooth" });
}

for (const button of document.querySelectorAll("[data-strip]"))
    button.addEventListener("click", onStripNav);

// ---------------------------------------------------------------- motion
// Decoration only: with reduced motion asked for, everything shows at once and nothing tilts.
function onReveal(entries, observer) {
    for (const entry of entries.filter(x => x.isIntersecting)) {
        entry.target.classList.add("in");
        observer.unobserve(entry.target);
    }
}

const appWindow = document.querySelector(".appwin");
let tiltFrame = 0;

function tilt() {
    tiltFrame = 0;
    const box = appWindow.getBoundingClientRect();
    const progress = Math.min(Math.max((innerHeight - box.top) / (innerHeight + box.height * 0.3), 0), 1);
    appWindow.style.setProperty("--rx", `${(1 - progress) * 14}deg`);
}

function onTiltScroll() {
    tiltFrame ||= requestAnimationFrame(tilt);
}

if (!still) {
    const groups = document.querySelectorAll(".bento, .details, .doc-cards, .keygroups, .stack");
    for (const group of groups) {
        [...group.children].forEach((child, i) => {
            child.classList.add("reveal");
            child.style.setProperty("--delay", `${Math.min(i, 8) * 0.06}s`);
        });
    }
    for (const element of document.querySelectorAll(".section-head, .tour, .compare"))
        element.classList.add("reveal");
    const reveals = new IntersectionObserver(onReveal, { rootMargin: "0px 0px -6% 0px", threshold: 0.08 });
    for (const element of document.querySelectorAll(".reveal"))
        reveals.observe(element);

    if (appWindow) {
        addEventListener("scroll", onTiltScroll, { passive: true });
        tilt();
    }
}
