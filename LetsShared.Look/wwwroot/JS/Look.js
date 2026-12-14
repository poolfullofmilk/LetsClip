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
    // Only The Popovers Are Watched, Never The Busy Player
    const watch = () => {
        const provider = document.querySelector(".mud-popover-provider");
        if (!provider) return void setTimeout(watch, 500);
        observer.observe(provider, { subtree: true, attributes: true, attributeFilter: ["class", "style"] });
    };
    watch();
})();
