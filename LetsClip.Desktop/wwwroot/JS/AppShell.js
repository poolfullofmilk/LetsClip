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

    // Each Page Remembers Its Scroll, Its Header Shadowed Once Scrolled
    const scrolled = new Map();
    document.addEventListener(
        "scroll",
        (event) => {
            if (!(event.target instanceof Element) || !event.target.classList.contains("page-scroll")) return;
            scrolled.set(location.pathname, event.target.scrollTop);
            event.target.closest(".scroll-header")?.toggleAttribute("data-scrolled", event.target.scrollTop > 0);
            watchSections(event.target);
        },
        true
    );

    // A Passing Section Header Swaps In For The Title
    let sectionFrame = 0;
    const showSections = () =>
        (sectionFrame ||= requestAnimationFrame(() => {
            sectionFrame = 0;
            const scroller = document.querySelector(".page-scroll");
            const rail = scroller?.closest(".scroll-header")?.querySelector(".header-sections");
            if (!rail) return;
            const [title, labels] = rail.children;
            const edge = scroller.getBoundingClientRect().top;
            const sections = [...scroller.querySelectorAll("[data-section]")];
            const index = sections.findLastIndex((section) => {
                const box = section.getBoundingClientRect();
                return box.top + box.height / 2 <= edge;
            });
            const state = (rail.sectionState ??= { active: title, index: -1 });
            if (index !== state.index) {
                if (!labels.childElementCount) {
                    labels.append(title.cloneNode(true), title.cloneNode(true));
                    for (const label of labels.children) moveLabel(label, 1, true);
                }
                const [first, second] = labels.children;
                const entering = index < 0 ? title : state.active === first ? second : first;
                const down = index > state.index;
                if (entering !== title) nameLabel(entering, sections[index]);
                moveLabel(entering, down ? 1 : -1, true);
                moveLabel(entering, 0);
                if (state.active !== entering) moveLabel(state.active, down ? -1 : 1);
                state.active = entering;
                state.index = index;
            }
            // Counts Follow A Filter Without A Slide
            if (state.active !== title) nameLabel(state.active, sections[index]);
        }));
    const nameLabel = (label, section) => {
        if (!section) return;
        const [name, count] = label.children;
        if (name.textContent !== section.dataset.section) name.textContent = section.dataset.section;
        if (count && count.textContent !== section.dataset.count) count.textContent = section.dataset.count;
    };
    const moveLabel = (label, shift, instant = false) => {
        if (instant) label.style.transition = "none";
        label.style.translate = `0 ${shift * 100}%`;
        if (!instant) return;
        label.getBoundingClientRect();
        label.style.transition = "";
    };

    // Sections Changing Unscrolled Move The Title Too
    const watched = new WeakSet();
    const watchSections = (scroller) => {
        showSections();
        if (watched.has(scroller)) return;
        watched.add(scroller);
        new MutationObserver(showSections).observe(scroller, { childList: true, subtree: true, attributeFilter: ["data-section", "data-count"] });
    };
    window.addEventListener("resize", showSections);
    const restoreScroll = () => {
        const scroller = document.querySelector(".page-scroll");
        if (scroller) scroller.scrollTop = scrolled.get(location.pathname) ?? 0;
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
    const watchEnd = (dotnet, method) => {
        listEnd?.disconnect();
        const last = document.querySelector(".clip-grid > :last-child");
        if (!last) return;
        const near = (entries) => entries.some((entry) => entry.isIntersecting) && dotnet.invokeMethodAsync(method).catch(() => {});
        listEnd = new IntersectionObserver(near, { root: last.closest(".page-scroll"), rootMargin: "100% 0px" });
        listEnd.observe(last);
    };

    // While Picking A Hotkey Every Press Goes To The Page
    let stopKeys = () => {};
    const watchKeys = (dotnet) => {
        stopKeys();
        const done = (keep) => dotnet.invokeMethodAsync("OnKeysDone", keep).catch(() => {});
        const listener = (event) => {
            if (["Control", "Shift", "Alt", "Meta"].includes(event.key)) return;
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

    return { transition, dragClips, watchEnd, restoreScroll, watchKeys, stopKeys: () => stopKeys() };
})();
