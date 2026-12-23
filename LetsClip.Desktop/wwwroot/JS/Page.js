document.addEventListener("keydown", (event) => {
    if ((event.key === "Enter" || event.key === " ") && event.target instanceof HTMLElement && event.target.hasAttribute("data-keyclick")) {
        event.preventDefault();
        event.target.click();
    }
});

window.addEventListener(
    "contextmenu",
    (event) => {
        if (event.target instanceof Element && event.target.matches(":read-write")) event.stopPropagation();
        else event.preventDefault();
        document.querySelector(".mud-popover-provider .mud-overlay")?.click();
    },
    true
);

const crash = document.querySelector("#blazor-error-ui");
new MutationObserver(() => {
    if (performance.now() < 10_000) return;
    crash.remove();
    location.reload();
}).observe(crash, { attributes: true });

const putTimeBack = (input) => {
    input.value = input.closest("[data-seconds]").dataset.seconds;
    input.blur();
};

document.addEventListener("focusin", (event) => {
    const field = event.target instanceof HTMLInputElement ? event.target.closest("[data-seconds], .clip-name-field") : null;
    if (!field) return;
    if (field.dataset.seconds) {
        event.target.dataset.shown = event.target.value;
        event.target.value = field.dataset.seconds;
    }
    event.target.select();
});

document.addEventListener("focusout", (event) => {
    const field = event.target instanceof HTMLInputElement ? event.target.closest("[data-seconds]") : null;
    if (field && event.target.value === field.dataset.seconds) event.target.value = event.target.dataset.shown;
});

document.addEventListener(
    "mousedown",
    (event) => {
        const target = event.target instanceof Element ? event.target : null;
        const input = target?.closest(".trim-set") ? target.closest(".trim-field")?.querySelector("input") : null;
        if (!input || input !== document.activeElement) return;
        putTimeBack(input);
    },
    true
);

document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && event.target instanceof HTMLInputElement && event.target.closest("[data-seconds]")) putTimeBack(event.target);
});
