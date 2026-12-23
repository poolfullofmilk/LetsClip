window.letsClip = (() => {
    let control = null;
    let strays = false;
    document.addEventListener(
        "mousedown",
        ({ target, detail }) => {
            const last = control;
            control = target.closest("button, a, label, .mud-input-control, .hover-card, .player") ?? target;
            strays = detail > 1 && control !== last;
        },
        true
    );
    for (const name of ["mousedown", "click", "dblclick"])
        document.addEventListener(
            name,
            (event) => {
                if (!strays || !event.detail) return;
                event.preventDefault();
                event.stopImmediatePropagation();
            },
            true
        );

    const sound = { volume: 0.5, muted: true };
    const applySound = (media) => Object.assign(media, { volume: sound.volume * (media.dataset.level ?? 1), muted: sound.muted });
    const setVolume = (volume, muted) => {
        Object.assign(sound, { volume, muted });
        document.querySelectorAll(".player :is(video, audio), .clip-preview video:not([data-hushed])").forEach(applySound);
    };
    const hush = (video) => {
        if ("hushed" in video.dataset) return;
        video.dataset.hushed = "";
        let level = video.volume;
        const timer = setInterval(() => {
            video.volume = level *= 0.7;
            if (level > 0.01) return;
            clearInterval(timer);
            video.muted = true;
        }, 20);
    };
    const play = (video) =>
        video
            .play()
            .catch((error) => error.name === "NotAllowedError" && Object.assign(video, { muted: true }).play())
            .catch(() => {});

    const nextFrame = (video, act, wait = 100) => {
        const run = () => {
            stop();
            act();
        };
        const frame = video.requestVideoFrameCallback?.(run);
        const timer = setTimeout(run, frame === undefined ? 16 : wait);
        const stop = () => {
            clearTimeout(timer);
            video.cancelVideoFrameCallback?.(frame);
        };
        return stop;
    };

    const tenthsOf = (seconds) => Math.round(Number((Math.max(0, seconds) * 10).toFixed(6)));

    const lengthText = (seconds, separator) => {
        const tenths = tenthsOf(seconds);
        const hours = Math.floor(tenths / 36000);
        const minutes = Math.floor(tenths / 600) % 60;
        const rest = (tenths % 600) / 10;
        const text = (hours ? `${hours}h` : "") + (minutes ? `${minutes}m` : "");
        return rest > 0 || !text ? `${text}${String(rest).replace(".", separator)}s` : text;
    };

    let tinted = null;
    const tint = async (url) => {
        tinted = url;
        const last = document.querySelectorAll(".backdrop");
        if (url) {
            const still = new Image();
            still.src = url;
            await still.decode().catch(() => {});
            if (tinted !== url || !still.naturalWidth) return;
            const backdrop = document.createElement("canvas");
            backdrop.className = "backdrop";
            [backdrop.width, backdrop.height] = [160, 90];
            const pen = backdrop.getContext("2d");
            pen.filter = "blur(12px)";
            pen.drawImage(still, -24, -14, 208, 118);
            pen.fillStyle = getComputedStyle(document.body).getPropertyValue("--tint-grey");
            pen.filter = "none";
            pen.fillRect(0, 0, 160, 90);
            document.body.prepend(backdrop);
        }
        last.forEach(letsFade);
    };

    let previewed = null;
    const copies = new Map();

    const stopPreview = () => {
        if (!previewed) return;
        const { holder, timer, video, bar, slow } = previewed;
        previewed = null;
        clearTimeout(timer);
        clearTimeout(slow);
        delete holder.dataset.playing;
        holder.parentElement?.removeAttribute("data-waiting");
        if (!video) return;
        hush(video);
        setTimeout(() => {
            video.removeAttribute("src");
            video.load();
            video.remove();
            bar.remove();
        }, 300);
    };

    const leave = () => (previewed?.video ? hush(previewed.video) : stopPreview());

    const startPreview = (holder) => {
        const entry = { holder };
        previewed = entry;
        entry.timer = setTimeout(() => {
            if (!holder.isConnected) return;
            const video = document.createElement("video");
            applySound(video);
            const { link, file } = holder.closest(".hover-card")?.dataset ?? {};
            window.letsClip.prepare?.(file);
            video.src = copies.get(link) ?? holder.dataset.clip;
            video.currentTime = holder.dataset.start ?? 0;
            const bar = document.createElement("div");
            bar.className = "clip-preview-bar";
            const time = document.createElement("span");
            bar.append(document.createElement("div"), time);
            holder.append(video, bar);
            Object.assign(entry, { video, bar });
            let wanted = null;
            const show = () => {
                const at = wanted ?? video.currentTime;
                bar.style.setProperty("--played", at / video.duration);
                time.textContent = lengthText(Math.round(at));
            };
            const jump = () => {
                if (wanted === null || video.seeking) return;
                video.currentTime = wanted;
                wanted = null;
            };
            const seek = (event) => {
                if (!video.duration || !bar.hasPointerCapture(event.pointerId)) return;
                const { left, width } = bar.getBoundingClientRect();
                wanted = Math.min(Math.max((event.clientX - left) / width, 0), 1) * (video.duration - 0.1);
                show();
                jump();
            };
            const release = (event) => {
                if (previewed !== entry) return;
                const under = document.elementFromPoint(event.clientX, event.clientY);
                if (holder.closest(".hover-card").contains(under)) play(video);
                else stopPreview();
            };
            bar.addEventListener("pointerdown", (event) => {
                if (event.button) return;
                bar.setPointerCapture(event.pointerId);
                video.pause();
                seek(event);
            });
            bar.addEventListener("pointermove", seek);
            for (const name of ["pointerup", "pointercancel"]) bar.addEventListener(name, release);
            bar.addEventListener("click", (event) => event.stopPropagation());
            video.addEventListener("seeked", jump);
            video.addEventListener("playing", () => previewed === entry && (holder.dataset.playing = ""), { once: true });
            video.addEventListener("ended", () => {
                if (previewed !== entry) return;
                stopPreview();
                previewed = { holder };
            });
            const wait = (on) => previewed === entry && holder.parentElement?.toggleAttribute("data-waiting", on);
            const copy = async () => {
                const url = link && !copies.has(link) && (await window.letsClip.copyCloud?.(link));
                if (!url) return;
                copies.set(link, url);
                if (previewed !== entry) return;
                const { currentTime } = video;
                video.src = url;
                video.currentTime = currentTime;
                play(video);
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
            video.addEventListener("error", () => copies.delete(link));
            play(video);
            const follow = () => {
                if (previewed !== entry) return;
                if (!holder.isConnected) return stopPreview();
                if (video.duration && !video.paused) show();
                entry.timer = setTimeout(follow, Math.min(250, Math.max(40, (video.duration * 1000) / bar.clientWidth)) || 100);
            };
            follow();
        }, 250);
    };

    let pointer = null;
    const hover = (event) => {
        if (event.pointerType === "touch" || event.buttons) return;
        const moved = pointer?.x !== event.clientX || pointer?.y !== event.clientY;
        pointer = { x: event.clientX, y: event.clientY };
        const target = event.target instanceof Element ? event.target : null;
        const card = target && (target.closest(".clip-volume") || !target.closest("button")) ? target.closest(".hover-card") : null;
        const holder = card?.querySelector(".clip-preview") ?? null;
        if (holder === (previewed?.holder ?? null)) return;
        stopPreview();
        if (holder && moved && !matchMedia("(prefers-reduced-motion: reduce)").matches) startPreview(holder);
    };
    document.addEventListener("pointerover", hover);
    document.addEventListener("pointermove", hover);

    let pressed = null;
    document.addEventListener("pointerdown", (event) => (pressed = event.target), true);
    document.addEventListener(
        "dragstart",
        (event) => {
            if (!(pressed instanceof Element) || !pressed.closest("a, button, input, .clip-volume, .clip-preview-bar")) return;
            event.preventDefault();
            event.stopImmediatePropagation();
        },
        true
    );

    document.addEventListener("contextmenu", stopPreview);
    document.addEventListener("dragstart", stopPreview);
    document.addEventListener("visibilitychange", stopPreview);
    document.documentElement.addEventListener("pointerleave", stopPreview);

    return { applySound, setVolume, leave, tint, nextFrame, tenthsOf, lengthText };
})();
