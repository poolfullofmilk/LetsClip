window.letsClip = (() => {
    // Changes Run Through Here Animate, Named Cards Slide
    const transition = (dotnet, method, fromTop) => {
        const scroller = document.querySelector(".page-scroll");
        const change = async () => {
            await dotnet.invokeMethodAsync(method).catch(() => {});
            // A New Order Or Filter Reads From Its Start
            if (fromTop) scroller?.scrollTo(0, 0);
        };
        // Only The Page Animates, A Whole Document Swallowed Every Click
        const scope = scroller ?? document.querySelector(".page");
        // No Transition Support Still Makes The Change
        if (!scope?.startViewTransition) return void change();
        // A Newer Change Skips This One, Which Rejects Ready
        scope.startViewTransition(change).ready.catch(() => {});
    };

    // The Clips Page Remembers Its Scroll, Only It Restores One
    let scrolled = 0;
    document.addEventListener(
        "scroll",
        (event) => {
            if (event.target instanceof Element && event.target.matches(".clips-page > .page-scroll")) scrolled = event.target.scrollTop;
        },
        true
    );
    const restoreScroll = () => {
        const scroller = document.querySelector(".clips-page > .page-scroll");
        if (scroller) scroller.scrollTop = scrolled;
    };

    // The Picture Leaving With Its Page
    let lifted = null;
    const thumbOf = (path) => [...document.querySelectorAll(".clip-card")].find((card) => card.dataset.file === path)?.querySelector(".clip-thumb");
    const lift = (path) => {
        lifted = null;
        const thumb = thumbOf(path);
        const source = thumb ? thumb.querySelector("img") : document.querySelector(".player video");
        const width = source?.naturalWidth || source?.videoWidth;
        if (!width || document.hidden || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
        const height = source.naturalHeight || source.videoHeight;
        const box = source.getBoundingClientRect();
        // A Card May Show Its Picture Whole, Between Bars
        const scale = thumb?.matches(".filled") ? 0 : Math.min(box.width / width, box.height / height);
        const from = scale ? new DOMRect(box.x + (box.width - width * scale) / 2, box.y + (box.height - height * scale) / 2, width * scale, height * scale) : box;
        const picture = document.createElement("canvas");
        picture.className = "flying-picture";
        picture.width = Math.min(width, Math.ceil(from.width * devicePixelRatio));
        picture.height = Math.round((picture.width * height) / width);
        picture.style.aspectRatio = `${width} / ${height}`;
        picture.getContext("2d").drawImage(source, 0, 0, picture.width, picture.height);
        lifted = { path, picture, from, at: performance.now() };
    };

    // It Grows Into The Player Or Shrinks Into Its Card
    const land = async () => {
        const { path, picture, from, at } = lifted ?? {};
        lifted = null;
        if (!picture || performance.now() - at > 1000) return;
        const video = document.querySelector(".player video");
        const place = video ? video.parentElement : thumbOf(path)?.querySelector(".clip-preview");
        if (!place) return;
        // First, So The Spinner And The Video Lie Over It
        place.prepend(picture);
        const to = picture.getBoundingClientRect();
        if (to.bottom < 0 || to.top > innerHeight) return picture.remove();
        // The Top Layer, No Panel Clips Or Fades It
        picture.popover = "manual";
        picture.showPopover();
        Object.assign(picture.style, { inset: `${to.y}px auto auto ${to.x}px`, width: `${to.width}px`, height: `${to.height}px`, translate: "none" });
        const duration = parseFloat(getComputedStyle(picture).getPropertyValue("--travel-time"));
        const start = `translate(${from.x - to.x}px, ${from.y - to.y}px) scale(${from.width / to.width}, ${from.height / to.height})`;
        await picture.animate({ transform: [start, "none"] }, { duration, easing: "cubic-bezier(0.2, 0, 0, 1)" }).finished;
        // A Clip Still Loading Keeps Its Picture Underneath
        if (video && video.readyState < 2 && !video.error) {
            picture.popover = null;
            picture.removeAttribute("style");
            for (const name of ["loadeddata", "error"]) video.addEventListener(name, () => setTimeout(() => picture.remove(), 500), { once: true });
            return;
        }
        picture.classList.add("landed");
        setTimeout(() => picture.remove(), 200);
    };

    // A Dragged Card Hands Its File To Windows
    let dragger = null;
    const dragClips = (dotnet) => (dragger = dotnet);
    document.addEventListener("dragstart", (event) => {
        const card = event.target instanceof Element ? event.target.closest(".hover-card") : null;
        if (card?.dataset.link) {
            // A Cloud Card Drags As Its Link
            event.dataTransfer.setData("text/plain", card.dataset.link);
            return;
        }
        if (!card?.dataset.file || !dragger) return;
        event.preventDefault();
        dragger.invokeMethodAsync("DragFile", card.dataset.file).catch(() => {});
    });

    // The Last Card Nearing The View Asks For More Cards
    let listEnd = null;
    const watchEnd = (dotnet) => {
        stopEnd();
        const last = [...document.querySelectorAll(".clip-grid > :last-child")].at(-1);
        if (!last) return;
        const near = (entries) => entries.some((entry) => entry.isIntersecting) && dotnet.invokeMethodAsync("ShowMoreCards").catch(() => {});
        listEnd = new IntersectionObserver(near, { root: last.closest(".page-scroll"), rootMargin: "100% 0px" });
        listEnd.observe(last);
    };

    // Clips Closed, Its Cards Are Let Go
    const stopEnd = () => {
        listEnd?.disconnect();
        listEnd = null;
    };

    // While Picking A Hotkey Every Press Goes To The Page
    let stopKeys = () => {};
    const watchKeys = (dotnet) => {
        stopKeys();
        const done = (keep) => dotnet.invokeMethodAsync("OnKeysDone", keep).catch(() => {});
        const listener = (event) => {
            // Modifiers And Locks Alone Wait For The Key They Join
            if (["Control", "Shift", "Alt", "AltGraph", "Meta", "CapsLock", "NumLock"].includes(event.key)) return;
            event.preventDefault();
            event.stopPropagation();
            const plain = !event.ctrlKey && !event.altKey && !event.shiftKey && !event.metaKey;
            if (plain && event.key === "Escape") done(false);
            else if (plain && event.key === "Enter") done(true);
            else dotnet.invokeMethodAsync("OnKeys", event.code, event.key, event.ctrlKey, event.altKey, event.shiftKey, event.metaKey).catch(() => {});
        };
        const listening = new AbortController();
        const { signal } = listening;
        window.addEventListener("keydown", listener, { signal, capture: true });
        document.addEventListener("visibilitychange", () => document.hidden && done(false), { signal });
        stopKeys = () => {
            listening.abort();
            stopKeys = () => {};
        };
    };

    return { transition, dragClips, watchEnd, stopEnd, restoreScroll, lift, land, watchKeys, stopKeys: () => stopKeys() };
})();
