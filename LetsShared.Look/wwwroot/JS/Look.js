for (const [type, input] of [["pointerdown", "pointer"], ["keydown", "keys"]]) {
    document.addEventListener(type, () => (document.documentElement.dataset.input = input), true);
}

window.addEventListener(
    "keydown",
    (event) => {
        if (event.key !== "Escape") return;
        const activator = document.querySelector('.mud-menu button[aria-expanded="true"]');
        const overlay = document.querySelector(".mud-popover-open:not(.form-popover, .mud-tooltip)") ? null : document.querySelector(".form-popover-overlay");
        if (!activator && !overlay) {
            const content = document.querySelector('.mud-menu div[role="button"][aria-expanded="true"]');
            if (content && document.querySelectorAll(".mud-popover-open .mud-menu-list").length === 1) setTimeout(() => (content.querySelector("button") ?? content).focus());
            return;
        }
        event.preventDefault();
        event.stopImmediatePropagation();
        (activator ?? overlay).click();
        (activator ?? overlay.parentElement.querySelector("button"))?.focus();
    },
    true
);

document.addEventListener("click", (event) => {
    if (event.target instanceof Element && !event.target.closest("button")) event.target.closest(".mud-input-adorned-start")?.querySelector("input")?.focus();
});

document.addEventListener(
    "scroll",
    (event) => {
        if (event.target instanceof Element && event.target.classList.contains("page-scroll")) event.target.closest(".scroll-header")?.toggleAttribute("data-scrolled", event.target.scrollTop > 0);
    },
    true
);

const trackDevicePixel = () => {
    const ratio = devicePixelRatio;
    document.documentElement.style.setProperty("--device-pixel", `${1 / ratio}px`);
    matchMedia(`(min-resolution: ${ratio - 0.001}dppx) and (max-resolution: ${ratio + 0.001}dppx)`).addEventListener("change", trackDevicePixel, { once: true });
};
trackDevicePixel();

window.letsFade = (element) => {
    const look = getComputedStyle(document.documentElement);
    const duration = matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : parseFloat(look.getPropertyValue("--fade-time"));
    return element.animate({ opacity: 0 }, { duration, easing: look.getPropertyValue("--ease"), fill: "forwards" }).finished.then(() => element.remove());
};

const fadeGone = (element) => {
    element.classList.add("leaving");
    element.inert = true;
    document.body.append(element);
    letsFade(element);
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
    const observer = new MutationObserver((records) => {
        const left = new Set(records.filter(({ attributeName, oldValue }) => attributeName === "class" && /\bmud-popover-open\b/.test(oldValue)).map((record) => record.target));
        for (const target of new Set(records.map((record) => record.target))) {
            const own = records.filter((record) => record.target === target);
            if (target.matches(".mud-popover-open")) {
                standIns.get(target)?.remove();
                if (target.matches(".mud-tooltip")) keepInside(target);
                const hasOpened = own.some(({ attributeName, oldValue }) => attributeName === "class" && !/\bmud-popover-open\b/.test(oldValue));
                if (hasOpened && target.matches(".form-popover") && document.documentElement.dataset.input === "keys") target.querySelector("input, button, a[href]")?.focus({ preventScroll: true });
                continue;
            }
            if (!left.has(target) || !target.isConnected || getComputedStyle(target).visibility === "hidden") continue;
            const copy = target.cloneNode(true);
            copy.removeAttribute("id");
            copy.style.cssText = own.find((record) => record.attributeName === "style")?.oldValue ?? copy.style.cssText;
            copy.append(...own.flatMap((record) => [...record.removedNodes]).filter((node) => !node.isConnected));
            copy.style.opacity = 1;
            standIns.get(target)?.remove();
            standIns.set(target, copy);
            fadeGone(copy);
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
