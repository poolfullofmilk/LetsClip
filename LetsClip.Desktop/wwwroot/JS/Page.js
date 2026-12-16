// Rows And Cards Marked For It Answer Enter And Space
document.addEventListener("keydown", (event) => {
    if ((event.key === "Enter" || event.key === " ") && event.target instanceof HTMLElement && event.target.hasAttribute("data-keyclick")) {
        event.preventDefault();
        event.target.click();
    }
});

// Only Typing Fields Keep The Browser's Menu, A Card's Name Field Too
window.addEventListener(
    "contextmenu",
    (event) => {
        if (event.target instanceof Element && event.target.matches(":read-write")) event.stopPropagation();
        else event.preventDefault();
    },
    true
);

// A Focused Trim Field Holds Plain Seconds, Selected
document.addEventListener("focusin", (event) => {
    const field = event.target instanceof HTMLInputElement ? event.target.closest("[data-seconds]") : null;
    if (!field) return;
    event.target.dataset.shown = event.target.value;
    event.target.value = field.dataset.seconds;
    event.target.select();
});

// Left Untouched It Shows Its Time Again
document.addEventListener("focusout", (event) => {
    const field = event.target instanceof HTMLInputElement ? event.target.closest("[data-seconds]") : null;
    if (field && event.target.value === field.dataset.seconds) event.target.value = event.target.dataset.shown;
});

// Its Set Here Icon Wins Over A Half Typed Time
document.addEventListener(
    "mousedown",
    (event) => {
        const target = event.target instanceof Element ? event.target : null;
        const input = target?.closest(".trim-set") ? target.closest(".trim-field")?.querySelector("input") : null;
        if (!input || input !== document.activeElement) return;
        input.value = input.dataset.shown;
        input.blur();
    },
    true
);
