window.letsClip = (() => {
    // A Blending Page Takes No Press Itself
    let blending = null;
    const blend = (scope, change) => {
        const { ready, finished } = (blending = scope.startViewTransition(change));
        // A Newer Change Skips This One, Which Rejects Ready
        const own = blending;
        finished.catch(() => {}).then(() => blending === own && (blending = null));
        return ready.catch(() => {});
    };

    // A Press Or The Wheel Ends It, Then Passes On
    let pressed = null;
    document.addEventListener("wheel", () => blending?.skipTransition(), { capture: true, passive: true });
    document.addEventListener(
        "pointerdown",
        () => {
            pressed = blending?.finished;
            blending?.skipTransition();
        },
        true
    );
    document.addEventListener(
        "click",
        async (event) => {
            const ended = pressed;
            pressed = null;
            if (!ended) return;
            await ended.catch(() => {});
            const under = document.elementFromPoint(event.clientX, event.clientY);
            if (!under || event.target.matches(".page *")) return;
            under.closest("input")?.focus();
            under.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, clientX: event.clientX, clientY: event.clientY }));
        },
        true
    );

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
        blend(scope, change);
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

    // The Old Page Blends Into The Next, Ready Once Taken
    // The Whole Document Blends, Scoped To The Page It Flashed Stretched
    let turning = null;
    const turn = () =>
        new Promise((ready) => {
            const page = document.querySelector(".page");
            if (!page || !document.startViewTransition || document.hidden) return ready();
            const change = () =>
                new Promise((done) => {
                    const observer = new MutationObserver(() => {
                        observer.disconnect();
                        // Its First Scripts Run Before It Shows
                        setTimeout(done, 16);
                    });
                    observer.observe(page, { childList: true, subtree: true });
                    setTimeout(done, 250);
                    ready();
                });
            turning = blend(document, change).then(ready);
        });

    // The Picture On Its Way Between Two Pages
    let lifted = null;
    const thumbOf = (path) => [...document.querySelectorAll(".clip-card")].find((card) => card.dataset.file === path)?.querySelector(".clip-thumb");
    // A Card May Show Its Picture Whole, Between Bars
    const placeOf = (holder, width, height) => {
        const box = holder.getBoundingClientRect();
        if (holder.matches(".filled, canvas")) return box;
        const scale = Math.min(box.width / width, box.height / height);
        return new DOMRect(box.x + (box.width - width * scale) / 2, box.y + (box.height - height * scale) / 2, width * scale, height * scale);
    };
    const putAt = (picture, { x, y, width, height }) => Object.assign(picture.style, { inset: `${y}px auto auto ${x}px`, width: `${width}px`, height: `${height}px`, translate: "none" });

    // It Passes Under The App Bar And The Title
    const edgeOf = () => (document.querySelector(".clips-page > .header-row") ?? document.querySelector(".mud-appbar"))?.getBoundingClientRect().bottom ?? 0;

    // It Covers Its Own Place Until The Next Page Stands
    const lift = (path) => {
        lifted?.layer.remove();
        lifted = null;
        // Turned Round Mid Way, It Goes On From There
        const flying = document.querySelector(".flying-layer:not([data-landed]) > .flying-picture");
        path ??= flying?.dataset.path;
        const thumb = thumbOf(path);
        const source = flying ?? (thumb ? thumb.querySelector("img") : document.querySelector(".player video"));
        const width = source?.naturalWidth || source?.videoWidth || source?.width;
        if (!width || document.hidden || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
        const height = source.naturalHeight || source.videoHeight || source.height;
        const from = placeOf(flying ?? thumb ?? source, width, height);
        const picture = document.createElement("canvas");
        picture.className = "flying-picture";
        picture.dataset.path = path;
        picture.width = Math.min(width, Math.ceil(from.width * devicePixelRatio));
        picture.height = Math.round((picture.width * height) / width);
        const pen = picture.getContext("2d");
        pen.drawImage(source, 0, 0, picture.width, picture.height);
        // A Hover Preview Goes Along As Seen
        const preview = thumb?.querySelector(".clip-preview video");
        if (!flying && preview?.readyState > 1) {
            pen.globalAlpha = getComputedStyle(preview).opacity;
            pen.drawImage(preview, 0, 0, picture.width, picture.height);
        }
        // The Top Layer, No Panel Clips Or Fades It
        const layer = document.createElement("div");
        layer.className = "flying-layer";
        layer.popover = "manual";
        layer.style.maskPosition = flying ? getComputedStyle(flying.parentElement).maskPosition : `0 ${edgeOf()}px`;
        layer.append(picture);
        picture.style.boxShadow = thumb ? "none" : "var(--mud-elevation-4)";
        putAt(picture, from);
        document.body.append(layer);
        layer.showPopover();
        flying?.parentElement.remove();
        (thumb ?? document.querySelector(".player")).dataset.landing = "";
        const entry = { path, layer, picture, from };
        lifted = entry;
        // No Page Took It
        setTimeout(() => {
            if (lifted !== entry) return;
            lifted = null;
            letsFade(layer);
        }, 1000);
    };

    // Its Frame Fades Into What It Flies To
    const dissolve = (picture, next, ready, duration) => {
        const pen = picture.getContext("2d");
        let started = null;
        let shown = 0;
        const draw = (now) => {
            if (!picture.isConnected) return;
            requestAnimationFrame(draw);
            if (!ready()) return;
            started ??= now;
            const share = Math.min(1, (now - started) / duration);
            // Each Frame Adds Only Its Own Part
            pen.globalAlpha = shown < 1 ? (share - shown) / (1 - shown) : 1;
            pen.drawImage(next, 0, 0, picture.width, picture.height);
            shown = share;
        };
        requestAnimationFrame(draw);
    };

    // It Grows Into The Player Or Shrinks Into Its Card
    let anchored = null;
    const land = async () => {
        if (!lifted) return;
        const { path, layer, picture, from } = lifted;
        lifted = null;
        const video = document.querySelector(".player video");
        const holder = video ? video.parentElement : thumbOf(path);
        if (!holder) return void letsFade(layer);
        holder.dataset.landing = "";
        // Off Once The Page Is Drawn, Or Frames Drop
        await turning;
        await new Promise((drawn) => requestAnimationFrame(() => requestAnimationFrame(drawn)));
        if (!picture.isConnected) return;
        const to = placeOf(holder, picture.width, picture.height);
        const look = getComputedStyle(picture);
        const timing = { duration: parseFloat(look.getPropertyValue("--travel-time")), easing: look.getPropertyValue("--ease") };
        const radius = parseFloat(look.borderRadius);
        const shadow = [picture.style.boxShadow, video ? "var(--mud-elevation-4)" : "none"];
        // Anchored Where It Lands, So It Follows A Scroll
        const box = holder.getBoundingClientRect();
        anchored?.style.removeProperty("anchor-name");
        anchored = holder;
        holder.style.anchorName = picture.style.positionAnchor = "--landing";
        putAt(picture, to);
        picture.style.inset = `calc(anchor(top) + ${to.y - box.y}px) auto auto calc(anchor(left) + ${to.x - box.x}px)`;
        picture.style.boxShadow = shadow[1];
        const still = holder.querySelector("img");
        const ready = () => (video ? video.readyState > 1 && video.offsetWidth > 0 : still?.complete && still.naturalWidth > 0);
        dissolve(picture, video ?? still, ready, timing.duration);
        const edges = [layer.style.maskPosition, `0 ${edgeOf()}px`];
        layer.style.maskPosition = edges[1];
        layer.animate({ maskPosition: edges }, timing);
        // Apart, So The Way Itself Never Waits On The Page
        picture.animate({ borderRadius: [`${(radius * to.width) / from.width}px`, `${radius}px`], boxShadow: shadow }, timing);
        await picture.animate({ transform: [`translate(${from.x - to.x}px, ${from.y - to.y}px) scale(${from.width / to.width}, ${from.height / to.height})`, "none"] }, timing).finished;
        if (!picture.isConnected) return;
        // A Clip Still Loading Keeps Its Picture Under The Spinner
        if (video && !video.error && !ready()) {
            picture.style.inset = picture.style.translate = "";
            holder.prepend(picture);
            layer.remove();
            delete holder.dataset.landing;
            while (video.isConnected && !video.error && !ready()) await new Promise((next) => setTimeout(next, 50));
            return void setTimeout(() => picture.remove(), 500);
        }
        delete holder.dataset.landing;
        layer.dataset.landed = "";
        letsFade(layer);
    };

    // The Window Takes An Open Clip's Colours, Blurred Once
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
            // Half Grey, So It Never Glares Or Darkens The Page
            pen.fillStyle = getComputedStyle(document.body).getPropertyValue("--tint-grey");
            pen.filter = "none";
            pen.fillRect(0, 0, 160, 90);
            document.body.prepend(backdrop);
        }
        last.forEach(letsFade);
    };

    // A Dragged Card Hands Its File To Windows
    let dragger = null;
    const dragClips = (dotnet) => (dragger = dotnet);
    // A Stalled Preview Asks Clips For A Copy Fetched Side By Side
    const copyCloud = (link) => dragger?.invokeMethodAsync("CopyCloudClip", link).catch(() => null) ?? Promise.resolve(null);
    // A Card Rested On Has Its Editor Read Ahead
    const prepare = (file) => dragger?.invokeMethodAsync("PrepareClip", file).catch(() => {});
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
        // Another App In Front Gets The Hotkey Back
        window.addEventListener("blur", () => done(false), { signal });
        stopKeys = () => {
            listening.abort();
            stopKeys = () => {};
        };
    };

    return { transition, dragClips, copyCloud, prepare, watchEnd, stopEnd, restoreScroll, turn, lift, land, tint, watchKeys, stopKeys: () => stopKeys() };
})();
