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

// Resting On A Card Plays Its Clip, Moving Skims
(() => {
    let previewed = null;

    const stopPreview = () => {
        if (!previewed) return;
        const { holder, timer, resting, frame, video, bar } = previewed;
        previewed = null;
        clearTimeout(timer);
        clearTimeout(resting);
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
        }, 200);
    };

    const startPreview = (holder) => {
        const entry = { holder, frame: 0 };
        previewed = entry;
        // A Pointer Only Passing Over Loads Nothing
        entry.timer = setTimeout(() => {
            const video = document.createElement("video");
            video.muted = true;
            video.loop = true;
            video.src = holder.dataset.clip;
            const bar = document.createElement("div");
            bar.className = "clip-preview-bar";
            const fill = bar.appendChild(document.createElement("div"));
            holder.append(video, bar);
            Object.assign(entry, { video, bar, from: pointer.x });
            // Left Before It Played, The Picture Stays
            const show = () => previewed === entry && (holder.dataset.playing = "");
            video.addEventListener("playing", show, { once: true });
            // One Seek At A Time, The Newest Place Waits
            video.addEventListener("seeked", () => {
                show();
                if (entry.reached === entry.wanted) entry.wanted = undefined;
                else seek(entry);
            });
            // Waiting On Data Shows The Spinner, Delayed To Never Flash
            const wait = (on) => previewed === entry && holder.parentElement?.toggleAttribute("data-waiting", on);
            video.addEventListener("waiting", () => wait(true));
            for (const name of ["playing", "canplay", "seeked", "error"]) video.addEventListener(name, () => wait(false));
            video.play().catch(() => {});
            const follow = () => {
                if (previewed !== entry) return;
                if (!holder.isConnected) return stopPreview();
                if (video.duration) fill.style.transform = `scaleX(${(entry.wanted ?? video.currentTime) / video.duration})`;
                entry.frame = requestAnimationFrame(follow);
            };
            entry.frame = requestAnimationFrame(follow);
        }, 250);
    };

    const seek = (entry) => {
        entry.reached = entry.wanted;
        entry.video.currentTime = entry.wanted;
    };

    const skim = (event) => {
        // A Hand's Small Shake Never Takes A Playing Preview Away
        const entry = previewed;
        const { video, holder } = entry;
        const box = holder.getBoundingClientRect();
        const isOver = event.clientY >= box.top && event.clientY <= box.bottom;
        if (!video?.duration || !isOver || (video.paused ? event.clientX === entry.from : Math.abs(event.clientX - entry.from) < 8)) return;
        entry.from = event.clientX;
        const part = Math.min(Math.max((event.clientX - box.left) / box.width, 0), 1);
        entry.wanted = part * Math.max(video.duration - 0.1, 0);
        video.pause();
        if (!video.seeking) seek(entry);
        // Resting Again It Plays On From There
        clearTimeout(entry.resting);
        entry.resting = setTimeout(() => {
            entry.from = event.clientX;
            video.play().catch(() => {});
        }, 400);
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
        if (holder === (previewed?.holder ?? null)) return void (holder && moved && skim(event));
        stopPreview();
        if (holder && moved && !matchMedia("(prefers-reduced-motion: reduce)").matches) startPreview(holder);
    };
    document.addEventListener("pointerover", hover);
    document.addEventListener("pointermove", hover);

    // Opening It, Leaving Or Hiding The Window Ends One
    document.addEventListener("pointerdown", stopPreview);
    document.addEventListener("visibilitychange", stopPreview);
    document.documentElement.addEventListener("pointerleave", stopPreview);
})();
