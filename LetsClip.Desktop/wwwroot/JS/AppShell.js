Object.assign(
    window.letsClip,
    (() => {
        let blending = null;
        const blend = (scope, change) => {
            const { ready, finished } = (blending = scope.startViewTransition(change));
            const own = blending;
            finished.catch(() => {}).then(() => blending === own && (blending = null));
            return ready.catch(() => {});
        };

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
                if (!under || !event.target.matches("html, body, .page, .mud-main-content")) return;
                under.closest("input")?.focus();
                under.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, clientX: event.clientX, clientY: event.clientY }));
            },
            true
        );

        const transition = (dotnet, method, fromTop) => {
            const scroller = document.querySelector(".page-scroll");
            const change = async () => {
                await dotnet.invokeMethodAsync(method).catch(() => {});
                if (fromTop) scroller?.scrollTo(0, 0);
            };
            const scope = scroller ?? document;
            if (!scope.startViewTransition) return void change();
            blend(scope, change);
        };

        let scrolled = 0;
        document.addEventListener(
            "scroll",
            (event) => {
                if (event.target instanceof Element && event.target.matches(".clips-page > .page-scroll")) scrolled = event.target.scrollTop;
            },
            true
        );
        const restoreScroll = (fromTop) => {
            if (fromTop) scrolled = 0;
            const scroller = document.querySelector(".clips-page > .page-scroll");
            if (scroller) scroller.scrollTop = scrolled;
        };

        let turning = null;
        const turn = () =>
            new Promise((ready) => {
                const page = document.querySelector(".page");
                if (!page || !document.startViewTransition || document.hidden) return ready();
                const change = () =>
                    new Promise((done) => {
                        const observer = new MutationObserver(() => {
                            observer.disconnect();
                            setTimeout(done, 16);
                        });
                        observer.observe(page, { childList: true, subtree: true });
                        setTimeout(done, 250);
                        ready();
                    });
                turning = blend(document, change).then(ready);
            });

        let lifted = null;
        let keyed = null;
        const thumbOf = (path) => [...document.querySelectorAll(".clip-card")].find((card) => card.dataset.file === path)?.querySelector(".clip-thumb");
        const placeOf = (holder, width, height) => {
            const box = holder.getBoundingClientRect();
            if (holder.matches(".filled, canvas")) return box;
            const scale = Math.min(box.width / width, box.height / height);
            return new DOMRect(box.x + (box.width - width * scale) / 2, box.y + (box.height - height * scale) / 2, width * scale, height * scale);
        };
        const putAt = (picture, { x, y, width, height }) => Object.assign(picture.style, { inset: `${y}px auto auto ${x}px`, width: `${width}px`, height: `${height}px`, translate: "none" });

        const edgeOf = () => (document.querySelector(".clips-page > .header-row") ?? document.querySelector(".mud-appbar"))?.getBoundingClientRect().bottom ?? 0;

        const lift = (path) => {
            window.letsClip.leave();
            lifted?.layer.remove();
            lifted = null;
            const inFlight = document.querySelector(".flying-layer:not([data-landed]) > .flying-picture");
            path ??= inFlight?.dataset.path;
            keyed = document.activeElement?.matches(":focus-visible") ? path : null;
            const flying = inFlight?.dataset.path === path ? inFlight : null;
            const thumb = thumbOf(path);
            const source = flying ?? (thumb ? thumb.querySelector(":scope > img") : document.querySelector(".player video"));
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
            const preview = thumb?.querySelector(".clip-preview video");
            if (!flying && preview?.readyState > 1) {
                pen.globalAlpha = getComputedStyle(preview).opacity;
                pen.drawImage(preview, 0, 0, picture.width, picture.height);
            }
            const layer = document.createElement("div");
            layer.className = "flying-layer";
            layer.popover = "manual";
            layer.style.maskPosition = flying ? getComputedStyle(flying.parentElement).maskPosition : `0 ${edgeOf()}px`;
            layer.append(picture);
            picture.style.boxShadow = thumb ? "none" : "var(--mud-elevation-4)";
            putAt(picture, from);
            document.body.append(layer);
            layer.showPopover();
            inFlight?.parentElement.remove();
            (thumb ?? document.querySelector(".player")).dataset.landing = "";
            const entry = { path, layer, picture, from };
            lifted = entry;
            setTimeout(() => {
                if (lifted !== entry) return;
                lifted = null;
                letsFade(layer);
            }, 1000);
        };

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
                pen.globalAlpha = shown < 1 ? (share - shown) / (1 - shown) : 1;
                pen.drawImage(next, 0, 0, picture.width, picture.height);
                shown = share;
            };
            requestAnimationFrame(draw);
        };

        let anchored = null;
        const land = async () => {
            thumbOf(keyed)?.closest(".clip-card").focus({ preventScroll: true });
            keyed = null;
            if (!lifted) return;
            const { path, layer, picture, from } = lifted;
            lifted = null;
            const video = document.querySelector(".player video");
            const holder = video ? video.parentElement : thumbOf(path);
            if (!holder) return void letsFade(layer);
            holder.dataset.landing = "";
            await turning;
            await new Promise((drawn) => requestAnimationFrame(() => requestAnimationFrame(drawn)));
            if (!picture.isConnected) return;
            const to = placeOf(holder, picture.width, picture.height);
            const look = getComputedStyle(picture);
            const timing = { duration: parseFloat(look.getPropertyValue("--travel-time")), easing: look.getPropertyValue("--travel-ease") };
            const radius = parseFloat(look.borderRadius);
            const shadow = [picture.style.boxShadow, video ? "var(--mud-elevation-4)" : "none"];
            const box = holder.getBoundingClientRect();
            anchored?.style.removeProperty("anchor-name");
            anchored = holder;
            holder.style.anchorName = picture.style.positionAnchor = "--landing";
            putAt(picture, to);
            picture.style.inset = `calc(anchor(top) + ${to.y - box.y}px) auto auto calc(anchor(left) + ${to.x - box.x}px)`;
            picture.style.boxShadow = shadow[1];
            const still = holder.querySelector(":scope > img");
            const ready = () => (video ? video.readyState > 1 && video.offsetWidth > 0 : still?.complete && still.naturalWidth > 0);
            dissolve(picture, video ?? still, ready, timing.duration);
            const edges = [layer.style.maskPosition, `0 ${edgeOf()}px`];
            layer.style.maskPosition = edges[1];
            layer.animate({ maskPosition: edges }, timing);
            picture.animate({ borderRadius: [`${(radius * to.width) / from.width}px`, `${radius}px`], boxShadow: shadow }, timing);
            await picture.animate({ transform: [`translate(${from.x - to.x}px, ${from.y - to.y}px) scale(${from.width / to.width}, ${from.height / to.height})`, "none"] }, timing).finished;
            if (!picture.isConnected) return;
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

        let dragger = null;
        const dragClips = (dotnet) => (dragger = dotnet);
        const copyCloud = (link) => dragger?.invokeMethodAsync("CopyCloudClip", link).catch(() => null) ?? Promise.resolve(null);
        const prepare = (file) => dragger?.invokeMethodAsync("PrepareClip", file).catch(() => {});
        document.addEventListener("dragstart", (event) => {
            const card = event.target instanceof Element ? event.target.closest(".hover-card") : null;
            if (!card || !dragger) return;
            event.preventDefault();
            const watching = new AbortController();
            document.addEventListener(
                "pointermove",
                ({ clientX, clientY, buttons }) => {
                    if (buttons & 1 && Math.hypot(clientX - event.clientX, clientY - event.clientY) < 12) return;
                    watching.abort();
                    if (buttons & 1) dragger.invokeMethodAsync("DragClip", card.dataset.file).catch(() => {});
                },
                { signal: watching.signal }
            );
        });

        const scrollToRow = (selector) =>
            document.querySelector(selector)?.scrollIntoView({
                behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth",
                block: "center",
                container: "nearest",
            });

        let listEnd = null;
        const watchEnd = (dotnet) => {
            stopEnd();
            const last = [...document.querySelectorAll(".clip-grid > :last-child")].at(-1);
            if (!last) return;
            const near = (entries) => entries.some((entry) => entry.isIntersecting) && dotnet.invokeMethodAsync("ShowMoreCards").catch(() => {});
            listEnd = new IntersectionObserver(near, { root: last.closest(".page-scroll"), rootMargin: "100% 0px" });
            listEnd.observe(last);
        };

        const stopEnd = () => {
            listEnd?.disconnect();
            listEnd = null;
        };

        let stopKeys = () => {};
        const watchKeys = (dotnet) => {
            stopKeys();
            const done = (keep) => dotnet.invokeMethodAsync("OnKeysDone", keep).catch(() => {});
            const listener = (event) => {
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
            window.addEventListener("blur", () => done(false), { signal });
            stopKeys = () => {
                listening.abort();
                stopKeys = () => {};
            };
        };

        const released = () =>
            document.querySelector(":active") &&
            new Promise((done) => {
                for (const over of ["pointerup", "pointercancel"]) window.addEventListener(over, () => setTimeout(done, 100), { once: true, capture: true });
            });

        return { released, scrollToRow, transition, dragClips, copyCloud, prepare, watchEnd, stopEnd, restoreScroll, turn, lift, land, watchKeys, stopKeys: () => stopKeys() };
    })()
);
