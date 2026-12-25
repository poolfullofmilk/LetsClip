for (const [type, input] of [["pointerdown", "pointer"], ["keydown", "keys"]]) {
    document.addEventListener(type, () => (document.documentElement.dataset.input = input), true);
}

const PRESSABLE = 'button, a[href], [role="button"]';
const STOPS = ':is(button, input, select, textarea, a[href], [tabindex]):not(:disabled, [tabindex="-1"])';

const anchorOf = (popover) => document.getElementById(popover.id.replace("popovercontent-", "popover-"))?.parentElement;

document.addEventListener("keydown", (event) => {
    if (event.key !== "Tab" || event.defaultPrevented) return;
    const popover = [...document.querySelectorAll(".form-popover.mud-popover-open")].filter((open) => open.checkVisibility()).at(-1);
    const focused = document.activeElement;
    const above = focused.closest(".mud-dialog, .mud-popover-open:not(.form-popover)");
    if (!popover || (above && !above.contains(anchorOf(popover)))) return;
    const stops = [...popover.querySelectorAll(STOPS)].filter((stop) => stop.checkVisibility());
    const index = stops.indexOf(focused);
    if (event.shiftKey ? index > 0 : index >= 0 && index < stops.length - 1) return;
    event.preventDefault();
    stops.at(event.shiftKey ? -1 : 0)?.focus();
});

document.addEventListener("keydown", (event) => {
    if (/^Arrow(Up|Down)$/.test(event.key) && document.activeElement.closest('.mud-menu [aria-expanded="true"]')) event.preventDefault();
});

if (navigator.standalone) {
    document.querySelector('meta[name="viewport"]').content += ", maximum-scale=1, user-scalable=no";

    const stayDown = () => {
        if (scrollY < 0) scrollTo(0, 0);
    };
    stayDown();
    addEventListener("scroll", stayDown, { passive: true });
    addEventListener("touchstart", () => removeEventListener("scroll", stayDown), { passive: true });
}

window.addEventListener(
    "keydown",
    (event) => {
        if (event.key !== "Escape") return;
        const activator = document.querySelector('.mud-menu button[aria-expanded="true"]');
        const dialog = [...document.querySelectorAll(".mud-dialog-container:not(.leaving)")].at(-1);
        const popover = [...document.querySelectorAll(".form-popover.mud-popover-open")].at(-1);
        const isInFront = popover && (!dialog || dialog.contains(anchorOf(popover)));
        const overlay = !isInFront || document.querySelector(".mud-popover-open:not(.form-popover, .mud-tooltip)") ? null : document.querySelector(".form-popover-overlay");
        if (!activator && !overlay) {
            const content = document.querySelector('.mud-menu div[role="button"][aria-expanded="true"]');
            if (content && document.querySelectorAll(".mud-popover-open .mud-menu-list").length === 1) setTimeout(() => (content.querySelector("button") ?? content).focus());
            return;
        }
        event.preventDefault();
        event.stopImmediatePropagation();
        (activator ?? overlay).click();
        activator?.focus();
    },
    true
);

document.addEventListener("click", (event) => {
    if (event.target instanceof Element && !event.target.closest("button")) event.target.closest(".mud-input-adorned-start")?.querySelector("input")?.focus();
});

let pressedOverlay = null;
document.addEventListener("pointerdown", ({ target }) => (pressedOverlay = target.closest?.(".mud-popover-provider .mud-overlay")), true);
for (const type of ["mousedown", "click"]) {
    document.addEventListener(
        type,
        (event) => {
            if (!pressedOverlay || !event.detail || event.target === pressedOverlay) return;
            event.preventDefault();
            event.stopPropagation();
        },
        true
    );
}

const scrolls = new WeakMap();
document.addEventListener(
    "scroll",
    ({ target }) => {
        if (!(target instanceof Element)) return;
        scrolls.set(target, target.scrollTop);
        if (target.classList.contains("page-scroll")) target.closest(".scroll-header")?.toggleAttribute("data-scrolled", target.scrollTop > 0);
    },
    true
);

window.letsConnect = (holdsReload = () => false) => {
    const card = document.getElementById("reconnect-modal");
    let state = "hide";
    let askedAt = 0;
    const askServer = async () => {
        if (state !== "rejected" && Date.now() - askedAt < 3000) return;
        askedAt = Date.now();
        const answer = await fetch("/Health", { cache: "no-store", redirect: "manual" }).catch(() => null);
        if (answer?.type === "opaqueredirect") return location.reload();
        const text = await answer?.text().catch(() => "");
        if (state !== "hide") card.classList.toggle("updating", !!answer && (!answer.ok || !text.includes(card.dataset.build)));
    };
    card.addEventListener("components-reconnect-state-changed", (event) => {
        state = event.detail?.state;
        if (state === "hide") card.classList.remove("updating");
        else void askServer();
        if (!holdsReload(state) && state === "rejected") location.reload();
    });
    card.querySelector("[data-reload]").addEventListener("click", () => location.reload());
    return Blazor.start({
        circuit: {
            reconnectionOptions: {
                dialogId: card.id,
                maxRetries: 1000,
                retryIntervalMilliseconds: (attempt) => (attempt < 10 ? 0 : 3000)
            }
        }
    });
};

const trackDevicePixel = () => {
    const ratio = devicePixelRatio;
    document.documentElement.style.setProperty("--device-pixel", `${1 / ratio}px`);
    matchMedia(`(min-resolution: ${ratio - 0.001}dppx) and (max-resolution: ${ratio + 0.001}dppx)`).addEventListener("change", trackDevicePixel, { once: true });
};
trackDevicePixel();

window.letsFade = (element) => {
    const look = getComputedStyle(document.documentElement);
    const duration = parseFloat(look.getPropertyValue("--fade-time"));
    return element.animate({ opacity: 0 }, { duration, easing: look.getPropertyValue("--ease"), fill: "forwards" }).finished.then(() => element.remove());
};

const fadeGone = (element) => {
    element.classList.add("leaving");
    element.inert = true;
    document.body.append(element);
    const parts = element.matches(".mud-dialog-container") ? [...element.querySelectorAll(".mud-overlay-scrim, .mud-dialog")] : [element];
    Promise.all(parts.map(letsFade)).then(() => element.remove());
};

(() => {
    const margin = 8;
    const keepInside = (tip) => {
        const left = parseFloat(tip.style.left);
        if (Number.isNaN(left)) return;
        const right = left + tip.offsetWidth;
        const shift = right > innerWidth - margin ? innerWidth - margin - right : left < margin ? margin - left : 0;
        if (tip.style.getPropertyValue("--tip-shift") !== `${shift}px`) tip.style.setProperty("--tip-shift", `${shift}px`);
    };
    const standIns = new WeakMap();
    const openings = new WeakMap();
    const observer = new MutationObserver((records) => {
        const left = new Set(records.filter(({ attributeName, oldValue }) => attributeName === "class" && /\bmud-popover-open\b/.test(oldValue)).map((record) => record.target));
        for (const target of new Set(records.map((record) => record.target))) {
            const own = records.filter((record) => record.target === target);
            if (target.matches(".mud-popover-open")) {
                standIns.get(target)?.remove();
                if (target.matches(".mud-tooltip")) keepInside(target);
                const hasOpened = own.some(({ attributeName, oldValue }) => attributeName === "class" && !/\bmud-popover-open\b/.test(oldValue));
                if (hasOpened) openings.set(target, target.getAnimations()[0]);
                if (hasOpened && target.matches(".form-popover") && document.documentElement.dataset.input === "keys") target.querySelector(STOPS)?.focus({ preventScroll: true });
                continue;
            }
            const strength = openings.get(target)?.effect.getComputedTiming().progress ?? 1;
            if (left.has(target) && target.matches(".form-popover") && document.activeElement === document.body) anchorOf(target)?.querySelector(PRESSABLE)?.focus({ preventScroll: true });
            if (!left.has(target) || !target.isConnected || getComputedStyle(target).visibility === "hidden") continue;
            const copy = target.cloneNode(true);
            copy.removeAttribute("id");
            copy.style.cssText = own.find((record) => record.attributeName === "style")?.oldValue ?? copy.style.cssText;
            copy.append(...own.flatMap((record) => [...record.removedNodes]).filter((node) => !node.isConnected));
            copy.style.opacity = strength;
            standIns.get(target)?.remove();
            standIns.set(target, copy);
            fadeGone(copy);
            for (const part of copy.querySelectorAll("*")) if (scrolls.get(part)) part.scrollTop = scrolls.get(part);
        }
    });
    let provider = null;
    const watch = () => {
        if (provider?.isConnected) return;
        provider = document.querySelector(".mud-popover-provider");
        if (!provider) return;
        observer.observe(provider, { subtree: true, childList: true, attributes: true, attributeFilter: ["class", "style"], attributeOldValue: true });
    };
    watch();
    new MutationObserver((records) => {
        watch();
        for (const { removedNodes } of records) {
            for (const node of removedNodes) {
                if (node instanceof HTMLElement && node.matches(":is(.mud-dialog-container, .mud-popover-open):not(.leaving)") && !node.isConnected) fadeGone(node);
            }
        }
    }).observe(document.body, { subtree: true, childList: true });
})();

if (navigator.standalone) {
    const farEnough = 130;
    let puller = null;
    let start = null;
    let pulled = 0;

    const show = (distance) => {
        pulled = Math.min(Math.max(distance / farEnough, 0), 1);
        puller.style.setProperty("--pulled", pulled);
        puller.classList.toggle("pulling", distance > 12);
    };
    const hide = () => puller?.classList.remove("pulling");

    const isAtTop = (target) => {
        const never = [".mud-dialog-container, .mud-popover, .mud-overlay, input, textarea, video", puller.dataset.never].filter(Boolean).join(", ");
        if (scrollY > 0 || target.closest(never)) return false;
        for (let element = target; element; element = element.parentElement) if (element.scrollTop > 0) return false;
        return true;
    };

    document.addEventListener("touchstart", (event) => {
        puller = document.getElementById("pull-reload");
        const isPull = puller !== null && event.touches.length === 1 && event.target instanceof Element && isAtTop(event.target);
        start = isPull ? event.touches[0] : null;
        pulled = 0;
        if (!isPull) hide();
    }, { passive: true });

    const pull = (event) => {
        if (!start) return;
        const down = event.touches[0].clientY - start.clientY;
        const across = Math.abs(event.touches[0].clientX - start.clientX);

        const isOut = puller.classList.contains("pulling");
        if (!isOut && (down < 0 || across > down)) {
            start = null;
            return;
        }

        if (event.cancelable) event.preventDefault();
        show(down);
    };

    const watchTop = () => {
        if (scrollY > 0) document.removeEventListener("touchmove", pull);
        else document.addEventListener("touchmove", pull, { passive: false });
    };
    addEventListener("scroll", watchTop, { passive: true });
    watchTop();

    const letGo = (event) => {
        if (!start) return;
        start = null;

        if (event.type !== "touchend" || pulled < 1 || !navigator.onLine) return hide();
        puller.classList.add("reloading");
        location.reload();
    };
    document.addEventListener("touchend", letGo);
    document.addEventListener("touchcancel", letGo);
}
