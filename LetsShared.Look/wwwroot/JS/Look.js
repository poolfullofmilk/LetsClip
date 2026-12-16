// Pointer Or Keys, So A Picked Select Keeps No Ring
for (const [type, input] of [["pointerdown", "pointer"], ["keydown", "keys"]]) {
    document.addEventListener(type, () => (document.documentElement.dataset.input = input), true);
}

// Escape Closes An Open Menu Or Form Popover
window.addEventListener(
    "keydown",
    (event) => {
        if (event.key !== "Escape") return;
        // Button Activators Only, Content Activators Close Through MudBlazor
        const activator = document.querySelector('.mud-menu button[aria-expanded="true"]');
        // An Open Select Inside A Form Popover Closes First
        const overlay = document.querySelector(".mud-popover-open:not(.form-popover)") ? null : document.querySelector(".form-popover-overlay");
        if (!activator && !overlay) {
            // MudBlazor Closes It, Its Button Takes Focus Back
            // A Closed Submenu Hands Focus To Its Parent Itself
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

// A Header Shadows Once Its Page Scrolls Under It
document.addEventListener(
    "scroll",
    (event) => {
        if (event.target instanceof Element && event.target.classList.contains("page-scroll")) event.target.closest(".scroll-header")?.toggleAttribute("data-scrolled", event.target.scrollTop > 0);
    },
    true
);

// Fine Lines Snap To Screen Pixels, Following Scale Changes
const trackDevicePixel = () => {
    const ratio = devicePixelRatio;
    document.documentElement.style.setProperty("--device-pixel", `${1 / ratio}px`);
    // A Narrow Range, The Ratio Is Rarely An Exact Decimal
    matchMedia(`(min-resolution: ${ratio - 0.001}dppx) and (max-resolution: ${ratio + 0.001}dppx)`).addEventListener("change", trackDevicePixel, { once: true });
};
trackDevicePixel();

// Fades An Element Out, Then Removes It
window.letsFade = (element) => {
    const look = getComputedStyle(document.documentElement);
    const duration = matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : parseFloat(look.getPropertyValue("--fade-time"));
    return element.animate({ opacity: 0 }, { duration, easing: look.getPropertyValue("--ease"), fill: "forwards" }).finished.then(() => element.remove());
};

// What MudBlazor Takes Away At Once Fades From A Stand-In
const fadeGone = (element) => {
    element.classList.add("leaving");
    element.inert = true;
    document.body.append(element);
    letsFade(element);
};

// A Closed Dialog, Or A Popover Whose Owner Left
new MutationObserver((records) => {
    for (const { removedNodes } of records) {
        for (const node of removedNodes) {
            if (node instanceof HTMLElement && node.matches(":is(.mud-dialog-container, .mud-popover-open):not(.leaving)") && !node.isConnected) fadeGone(node);
        }
    }
}).observe(document.body, { subtree: true, childList: true });

// Tooltips Stay Inside The Window, Their Arrow On The Button
(() => {
    const margin = 8;
    const keepInside = (tip) => {
        // Layout Sizes, So The Opening Scale Never Misleads
        const left = parseFloat(tip.style.left);
        if (Number.isNaN(left)) return;
        const right = left + tip.offsetWidth;
        const shift = right > innerWidth - margin ? innerWidth - margin - right : left < margin ? margin - left : 0;
        if (tip.style.getPropertyValue("--tip-shift") !== `${shift}px`) tip.style.setProperty("--tip-shift", `${shift}px`);
    };
    const observer = new MutationObserver((records) => {
        for (const { target } of records) {
            if (target instanceof HTMLElement && target.classList.contains("mud-tooltip") && target.classList.contains("mud-popover-open")) keepInside(target);
        }
    });
    // A Closed One Is Emptied At Once, A Copy Fades
    const closing = new MutationObserver((records) => {
        for (const { target, attributeName, oldValue } of records) {
            if (attributeName !== "class" || !/\bmud-popover-open\b/.test(oldValue) || target.matches(".mud-popover-open") || !target.isConnected) continue;
            // One Nobody Saw Leaves Unseen Too
            if (getComputedStyle(target).visibility === "hidden") continue;
            const own = records.filter((record) => record.target === target);
            const copy = target.cloneNode(true);
            copy.removeAttribute("id");
            copy.style.cssText = own.find((record) => record.attributeName === "style")?.oldValue ?? copy.style.cssText;
            copy.append(...own.flatMap((record) => [...record.removedNodes]).filter((node) => !node.isConnected));
            copy.style.opacity = 1;
            fadeGone(copy);
        }
    });
    // Only The Popovers Are Watched, Never The Busy Player
    let provider = null;
    const watch = () => {
        // A Prerendered Page Is Drawn Again By Its Circuit
        if (provider?.isConnected) return;
        provider = document.querySelector(".mud-popover-provider");
        if (!provider) return;
        observer.observe(provider, { subtree: true, attributes: true, attributeFilter: ["class", "style"] });
        closing.observe(provider, { subtree: true, childList: true, attributes: true, attributeFilter: ["class", "style"], attributeOldValue: true });
    };
    watch();
    new MutationObserver(watch).observe(document.body, { subtree: true, childList: true });
})();
