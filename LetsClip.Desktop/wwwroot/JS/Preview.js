// Resting On A Card Plays Its Clip
(() => {
    let previewed = null;
    // Copies Of Cloud Clips, Played From The Next Hover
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
            // Played Once, The Picture Returns Until The Next Hover
            video.addEventListener("ended", () => {
                if (previewed !== entry) return;
                stopPreview();
                previewed = { holder };
            });
            // Waiting On Data Shows The Spinner, Delayed To Never Flash
            const wait = (on) => previewed === entry && holder.parentElement?.toggleAttribute("data-waiting", on);
            // Waiting A Second, A Cloud Clip Plays From A Copy
            const copy = async () => {
                const url = link && !copies.has(link) && (await window.letsClip?.copyCloud(link));
                if (!url) return;
                copies.set(link, url);
                if (previewed !== entry) return;
                // Goes On Where It Was, Never From The Start
                const { currentTime } = video;
                video.src = url;
                video.currentTime = currentTime;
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
        // A Tap Opens, It Never Hovers
        if (event.pointerType === "touch") return;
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
