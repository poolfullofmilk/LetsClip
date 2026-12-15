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

// Resting On A Card Plays Its Clip
(() => {
    let previewed = null;
    // Copies Fetched For Cloud Cards, Played From The Next Hover On
    const copies = new Map();

    const stopPreview = () => {
        if (!previewed) return;
        const { holder, timer, frame, video, bar, slow } = previewed;
        previewed = null;
        clearTimeout(timer);
        clearTimeout(slow);
        cancelAnimationFrame(frame);
        delete holder.dataset.playing;
        holder.parentElement?.removeAttribute("data-waiting");
        if (!video) return;
        // After Its Fade, Then The File Is Let Go
        setTimeout(() => {
            video.removeAttribute("src");
            video.load();
            video.remove();
            bar.remove();
        }, 300);
    };

    const startPreview = (holder) => {
        const entry = { holder, frame: 0 };
        previewed = entry;
        // A Pointer Only Passing Over Loads Nothing
        entry.timer = setTimeout(() => {
            const video = document.createElement("video");
            video.muted = true;
            video.loop = true;
            const { link, file } = holder.closest(".hover-card")?.dataset ?? {};
            window.letsClip?.prepare(file);
            video.src = copies.get(link) ?? holder.dataset.clip;
            const bar = document.createElement("div");
            bar.className = "clip-preview-bar";
            const fill = bar.appendChild(document.createElement("div"));
            holder.append(video, bar);
            Object.assign(entry, { video, bar });
            // Left Before It Played, The Picture Stays
            video.addEventListener("playing", () => previewed === entry && (holder.dataset.playing = ""), { once: true });
            // Waiting On Data Shows The Spinner, Delayed To Never Flash
            const wait = (on) => previewed === entry && holder.parentElement?.toggleAttribute("data-waiting", on);
            // A Cloud Clip Waiting A Second Plays From A Copy Once Fetched
            const copy = async () => {
                const url = link && !copies.has(link) && (await window.letsClip?.copyCloud(link));
                if (!url) return;
                copies.set(link, url);
                if (previewed !== entry) return;
                video.src = url;
                video.play().catch(() => {});
            };
            video.addEventListener("waiting", () => {
                wait(true);
                clearTimeout(entry.slow);
                entry.slow = setTimeout(copy, 1000);
            });
            for (const name of ["playing", "canplay", "seeked", "error"])
                video.addEventListener(name, () => {
                    wait(false);
                    clearTimeout(entry.slow);
                });
            video.play().catch(() => {});
            const follow = () => {
                if (previewed !== entry) return;
                if (!holder.isConnected) return stopPreview();
                if (video.duration) fill.style.translate = `${(video.currentTime / video.duration - 1) * 100}%`;
                entry.frame = requestAnimationFrame(follow);
            };
            entry.frame = requestAnimationFrame(follow);
        }, 250);
    };

    // Anywhere On The Card, Never On Its Buttons
    let pointer = null;
    const hover = (event) => {
        // Cards Scrolling Under A Still Pointer Start Nothing, Saving Frames
        const moved = pointer?.x !== event.clientX || pointer?.y !== event.clientY;
        pointer = { x: event.clientX, y: event.clientY };
        const target = event.target instanceof Element ? event.target : null;
        const card = target && !target.closest("button") ? target.closest(".hover-card") : null;
        const holder = card?.querySelector(".clip-preview") ?? null;
        if (holder === (previewed?.holder ?? null)) return;
        stopPreview();
        if (holder && moved && !matchMedia("(prefers-reduced-motion: reduce)").matches) startPreview(holder);
    };
    document.addEventListener("pointerover", hover);
    document.addEventListener("pointermove", hover);

    // A Menu, A Drag, Leaving Or Hiding Ends One
    document.addEventListener("contextmenu", stopPreview);
    document.addEventListener("dragstart", stopPreview);
    document.addEventListener("visibilitychange", stopPreview);
    document.documentElement.addEventListener("pointerleave", stopPreview);
})();
