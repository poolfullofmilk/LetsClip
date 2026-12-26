document.body.insertAdjacentHTML("beforeend", __MARKUP__);
document.querySelector("meta[name=theme-color]").content = "__BAR__";

const container = location.origin + location.pathname.slice(0, location.pathname.lastIndexOf("/"));
const gallery = `${container}/gallery`;
const here = () => location.origin + location.pathname;
const kept = "letsclip-gallery";
const keptView = "letsclip-view";
const keptCards = "letsclip-cards";
const lastingSignIn = 23.5 * 3600e3;
let returning = false;
const isOwner = () => returning || !!store?.getItem(kept);

const page = document.querySelector("#page");
const tip = document.querySelector("#tip");
const snackbars = document.querySelector("#mud-snackbar-container");
const touched = matchMedia("(hover: none)").matches;
const shares = touched && !!navigator.share;
const store = (() => {
    try {
        return localStorage;
    } catch {
        return null;
    }
})();

const made = (name, words = {}) => {
    const part = document.importNode(document.querySelector(`#${name}-template`).content.firstElementChild, true);
    for (const [place, text] of Object.entries(words)) part.querySelector(place).textContent = text;
    return part;
};
const draw = (part, icon) => part.querySelector("use").setAttribute("href", icon);
const drawTool = (tool, icon, text, active = false) => {
    draw(tool, icon);
    tool.ariaLabel = tool.dataset.tip = text;
    if (tool === tipped) tip.textContent = text;
    tool.classList.toggle("mud-info-text", active);
};

const stateElement = (icon, text, label, press) => {
    const state = made("state", { p: text, "button span": label ?? "" });
    draw(state, icon);
    const button = state.querySelector("button");
    button.hidden = !label;
    button.onclick = press;
    return state;
};

const tell = (text, worked, undo) => {
    const snackbar = made("snackbar", { ".mud-snackbar-content-message": text });
    const action = snackbar.querySelector(".mud-snackbar-content-action");
    action.hidden = !undo;
    action.firstElementChild.onclick = () => {
        letsFade(snackbar);
        undo().catch(() => tell("This could not be undone this time", false));
    };
    snackbar.classList.add(worked ? "mud-alert-filled-success" : "mud-alert-filled-warning");
    draw(snackbar, worked ? "#CheckCircle" : "#Warning");
    snackbars.replaceChildren(snackbar);
    setTimeout(() => snackbar.isConnected && letsFade(snackbar), undo ? 10000 : 5000);
};

let tipped = null;
const showTip = (host) => {
    if (host === tipped) return;
    tipped?.style.removeProperty("anchor-name");
    tipped = host;
    if (!host?.dataset.tip || host.disabled) return void tip.hidePopover();
    host.style.anchorName = "--tip";
    tip.textContent = host.dataset.tip;
    tip.dataset.side = host.dataset.side ?? "top";
    tip.showPopover();
};
document.addEventListener("pointerover", ({ target, pointerType }) => showTip(pointerType === "touch" ? null : target.closest?.("[data-tip]")));
document.documentElement.addEventListener("pointerleave", () => showTip(null));

let dismisses = false;
document.addEventListener(
    "pointerdown",
    ({ target }) => {
        const menu = document.querySelector(".mud-paper:popover-open");
        dismisses = !!menu && !menu.contains(target) && target.closest("[popovertarget]")?.popoverTargetElement !== menu;
    },
    true
);
document.addEventListener(
    "click",
    (event) => {
        showTip(null);
        if (dismisses) {
            dismisses = false;
            event.preventDefault();
            event.stopPropagation();
        } else event.target.closest("[popover] .mud-menu-item")?.closest("[popover]").hidePopover();
    },
    true
);

const base64Url = (bytes) => bytes.toBase64({ alphabet: "base64url", omitPadding: true });
const random = (count) => base64Url(crypto.getRandomValues(new Uint8Array(count)));

const signIn = async () => {
    const verifier = random(32);
    const state = random(16);
    const challenge = base64Url(new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier))));
    sessionStorage.setItem(kept, JSON.stringify({ verifier, state }));
    const query = new URLSearchParams({ client_id: "__CLIENT__", response_type: "code", redirect_uri: gallery, response_mode: "fragment", scope: "__SCOPE__", state, code_challenge: challenge, code_challenge_method: "S256" });
    location.assign(`__LOGIN__/authorize?${query}`);
};

const signInAgain = __SIGNEDOUT__;
const requestLoop = __LOOP__;

const tokens = async (form) => {
    const answer = await fetch("__LOGIN__/token", { method: "POST", body: new URLSearchParams({ client_id: "__CLIENT__", scope: "__SCOPE__", ...form }) });
    const read = await answer.json();
    if (!read.access_token) throw Object.assign(new Error("Refused"), { refused: true, signsOut: signInAgain.includes(read.error) && read.error_codes?.[0] !== requestLoop });
    const since = form.code ? Date.now() : JSON.parse(store?.getItem(kept) || "{}").since;
    const stored = { access: read.access_token, refresh: read.refresh_token, until: Date.now() + (read.expires_in - 300) * 1000, since };
    store?.setItem(kept, JSON.stringify(stored));
    return stored.access;
};

const returned = async (answer) => {
    const sent = JSON.parse(sessionStorage.getItem(kept) || "null");
    sessionStorage.removeItem(kept);
    if (!sent || answer.get("state") !== sent.state || !answer.get("code")) return false;
    try {
        await tokens({ grant_type: "authorization_code", code: answer.get("code"), redirect_uri: gallery, code_verifier: sent.verifier });
        return true;
    } catch (error) {
        if (error.refused) return false;
        throw error;
    }
};

const access = async () => {
    const stored = JSON.parse(store?.getItem(kept) || "null");
    if (!stored) return null;
    if (Date.now() < stored.until) return stored.access;
    try {
        return await tokens({ grant_type: "refresh_token", refresh_token: stored.refresh });
    } catch (error) {
        if (!error.signsOut) throw error;
        store.removeItem(kept);
        await signIn();
        return undefined;
    }
};

const expire = () => {
    const stored = JSON.parse(store.getItem(kept) || "null");
    if (stored) store.setItem(kept, JSON.stringify({ ...stored, until: 0 }));
};

let naming = Promise.resolve();
let listedAt = 0;
const list = async (key) => {
    await naming;
    const names = new Map();
    const clips = [];
    let marker = "";
    do {
        const answer = await fetch(`${container}?restype=container&comp=list&include=metadata&marker=${encodeURIComponent(marker)}`, { headers: { Authorization: `Bearer ${key}`, "x-ms-version": "__VERSION__" }, cache: "no-store" });
        if (!answer.ok) throw Object.assign(new Error("Unlisted"), { expired: answer.status === 401, barred: answer.status === 403 });
        const listing = new DOMParser().parseFromString(await answer.text(), "application/xml");
        for (const blob of listing.querySelectorAll("Blob")) {
            const name = blob.querySelector(":scope > Name").textContent;
            const details = [...(blob.querySelector(":scope > Metadata")?.children ?? [])].find((entry) => entry.localName.toLowerCase() === "details")?.textContent;
            names.set(name, Date.parse(blob.querySelector(":scope > Properties > Last-Modified").textContent));
            if (details) clips.push({ name, details });
        }
        marker = listing.querySelector("NextMarker")?.textContent ?? "";
    } while (marker);
    listedAt = Date.now();
    const cards = clips
        .filter(({ name }) => names.has(`${name}.mp4`))
        .map(({ name, details }) => cardOf(name, details))
        .filter(Boolean);
    const sent = (card) => names.get(`${card.name}.icon.png`);
    const icons = new Map(cards.filter(sent).sort((one, other) => sent(one) - sent(other)).map((card) => [card.source, `${card.icon}?${sent(card)}`]));
    return cards.map((card) => ({ ...card, icon: icons.get(card.source) ?? null, preview: names.has(`${card.name}.small.mp4`) ? `${card.link}.small.mp4` : card.video }));
};

const generated = /^\S.* \d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2}( \(\d+\))?$/;

const ordinal = (day) => (day % 100 >= 11 && day % 100 <= 13 ? "th" : ({ 1: "st", 2: "nd", 3: "rd" })[day % 10] ?? "th");

const when = (time) => {
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    const day = new Date(time);
    day.setHours(0, 0, 0, 0);
    const days = Math.round((today - day) / 86400000);
    const year = day.getFullYear() === today.getFullYear() ? "" : ` ${day.getFullYear()}`;
    const month = (length) => day.toLocaleString("en", { month: length }) + year;
    const monday = new Date(today);
    monday.setDate(today.getDate() - ((today.getDay() + 6) % 7));
    const lastMonday = new Date(monday);
    lastMonday.setDate(monday.getDate() - 7);
    const group = days <= 0 ? "Today" : days === 1 ? "Yesterday" : day >= monday ? "This Week" : day >= lastMonday ? "Last Week" : month(year && matchMedia("(max-width: 599.98px)").matches ? "short" : "long");
    const at = `at ${time.getHours()}h${String(time.getMinutes()).padStart(2, "0")}`;
    return { group, at, date: `${day.getDate()}${ordinal(day.getDate())} of ${month("long")} ${at}` };
};

const shown = (number, digits) => number.toLocaleString(undefined, { maximumFractionDigits: digits, useGrouping: false });

const lengthText = (seconds) => letsClip.lengthText(seconds, shown(0.5, 1)[1]);

const sizeText = (bytes) => (bytes >= 999_950_000 ? `${shown(bytes / 1e9, 2)} GB` : bytes >= 999_500 ? `${shown(bytes / 1e6, 1)} MB` : `${Math.max(1, Math.round(bytes / 1e3))} KB`);

const decoded = (details) => JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(details), (letter) => letter.charCodeAt(0))));

const cardOf = (name, details) => {
    try {
        const { Name: file, Details: facts } = decoded(details);
        const recorded = new Date(facts.RecordedAt);
        if (typeof file !== "string" || Number.isNaN(recorded.getTime()) || typeof facts.Duration !== "number") return null;
        const stem = file.replace(/\.mp4$/i, "");
        const game = facts.Game;
        const source = String(game ?? (facts.Monitor == null ? "Monitor" : `Monitor ${facts.Monitor}`));
        const given = typeof facts.Title === "string" ? facts.Title : null;
        const usual = game || generated.test(stem) ? source : stem;
        const link = `${container}/${encodeURIComponent(name)}`;
        return {
            name,
            details,
            link,
            recorded,
            source,
            stem,
            given,
            usual,
            title: given ?? usual,
            file: given ? `${given}.mp4` : file,
            length: facts.Duration,
            start: facts.Cut ? 0 : Math.max(0, facts.Duration - 10),
            unedited: !facts.Cut && given === null,
            byVoice: facts.SavedByVoice === true,
            bytes: Number(facts.FileSize) || 0,
            width: Number(facts.Width) || 16,
            height: Number(facts.Height) || 9,
            facts: [
                ["Size", facts.FileSize > 0 && sizeText(facts.FileSize)],
                ["Resolution", facts.Width > 0 && `${facts.Width} × ${facts.Height}`],
                ["Frame Rate", facts.FrameRate > 0 && `${facts.FrameRate} FPS`],
            ].filter(([, value]) => value),
            glyph: game ? "#SportsEsports" : "#Monitor",
            icon: game ? `${link}.icon.png` : null,
            picture: `${link}.jpg`,
            video: `${link}.mp4`,
            ...when(recorded),
        };
    } catch {
        return null;
    }
};

const shareCard = async ({ title, link }) => {
    if (shares) return navigator.share({ title, url: link }).catch(() => {});
    try {
        await navigator.clipboard.writeText(link);
        tell("__COPIED__", true);
    } catch {
        tell("The link could not be copied this time", false);
    }
};

const prepareSteps = (part, card) => {
    const button = part.querySelector(".share");
    button.onclick = () => shareCard(card);
    if (shares) {
        draw(button, "#Share");
        button.querySelector(".label, p").textContent = "Share";
    }
    Object.assign(part.querySelector(".download"), { href: card.video, download: card.file });
};

const iconElement = ({ icon, glyph }, size, more = "") => {
    const drawn = () => {
        const shape = document.createElementNS("http://www.w3.org/2000/svg", "svg");
        shape.setAttribute("class", `mud-icon-root mud-svg-icon ${more}`);
        shape.style.fontSize = `${size}px`;
        shape.append(document.createElementNS("http://www.w3.org/2000/svg", "use"));
        shape.firstChild.setAttribute("href", glyph);
        return shape;
    };
    if (!icon) return drawn();
    const image = new Image(size, size);
    image.className = `game-picture ${more}`;
    image.alt = "";
    image.draggable = false;
    image.onerror = () => image.replaceWith(drawn());
    image.src = icon;
    return image;
};

const chipElement = (card) => {
    const chip = made("chip", { ".mud-typography-nowrap": card.source });
    chip.querySelector(".place").replaceWith(iconElement(card, 18, "mud-chip-icon"));
    return chip;
};

const { sound } = letsClip;
const isSilent = (part) => sound.muted || !!part.closest(".clip-thumb, .theatre, .editor")?.querySelector('video:not([data-hushed], [data-level="0"])')?.muted;
const drawVolume = (part, level, [on, off], name = "") => {
    const button = part.querySelector("button");
    drawTool(button, !level ? off : on === "#VolumeUp" && level < 0.5 ? "#VolumeDown" : on, `${level ? "Mute" : "Unmute"}${name}`);
    button.classList.toggle("mud-error-text", !level);
    part.querySelector(".volume-level").textContent = level ? `${Math.round(level * 100)}%` : "Muted";
    part.querySelector(".mud-slider-filled").style.width = `${level * 100}%`;
    part.querySelector("input").value = level;
};
const showSound = () => {
    for (const part of document.querySelectorAll(".volume:not([data-part])")) drawVolume(part, isSilent(part) ? 0 : sound.volume, ["#VolumeUp", "#VolumeOff"]);
};
const setSound = (volume, muted) => {
    letsClip.setVolume(volume, muted);
    keepView();
    showSound();
};
const volumeElement = ({ silent = isSilent, level = () => sound.volume, set = setSound } = {}) => {
    const part = made("volume");
    const slider = part.querySelector("input");
    let from = 0;
    part.querySelector("button").onclick = () => set(level(), !silent(part));
    slider.onpointerdown = () => (from = level());
    slider.onchange = () => (from = 0);
    slider.oninput = ({ target }) => set(Number(target.value) || from || level(), !Number(target.value));
    return part;
};
document.addEventListener(
    "volumechange",
    ({ target }) => {
        if ("hushed" in target.dataset) return;
        if (target.controls) setSound(target.volume || sound.volume, target.muted || !target.volume);
        else showSound();
    },
    true
);

const orders = {
    Newest: (first, second) => second.recorded - first.recorded,
    Oldest: (first, second) => first.recorded - second.recorded,
    Largest: (first, second) => second.bytes - first.bytes,
    Longest: (first, second) => second.length - first.length,
};
const view = { sort: "Newest", query: "", left: new Set(), unedited: false, only: null, scrolled: 0 };
const keepView = () => store?.setItem(keptView, JSON.stringify({ sort: view.sort, ...sound }));

let cards = null;
let listed = null;
let opened = null;

const plain = (text) => text.normalize("NFD").replace(/\p{Mn}/gu, "").toLowerCase();
const marked = (text, query) =>
    (query ? text.split(new RegExp(`(${RegExp.escape(query)})`, "i")) : [text]).map((part, index) => {
        if (index % 2 === 0) return part;
        const mark = document.createElement("mark");
        mark.textContent = part;
        return mark;
    });

const openMenu = (card, place) => {
    const menu = document.querySelector("#clip-menu");
    if (menu.matches(":popover-open")) return;
    document.querySelector(".menu-place.open")?.classList.remove("open");
    place.classList.add("open");
    prepareSteps(menu, card);
    const remove = menu.querySelector(".remove");
    remove.disabled = !!card.saving;
    remove.classList.toggle("mud-disabled", remove.disabled);
    remove.onclick = () => removeCard(card);
    menu.querySelector(".info-facts").replaceChildren(
        ...card.facts.flat().map((text, index) => {
            const fact = document.createElement("span");
            fact.textContent = text;
            fact.classList.toggle("mud-text-secondary", index % 2 === 0);
            return fact;
        })
    );
};

const dressCard = (part, card) => {
    const marks = [card.unedited && ["#EditOff", "Unedited"], card.byVoice && ["#Mic", "Saved by Voice"]].filter(Boolean).map(([icon, text]) => {
        const mark = made("mark");
        mark.ariaLabel = mark.dataset.tip = text;
        draw(mark, icon);
        return mark;
    });
    const chips = [chipElement(card)];
    if (marks.length) {
        const chip = made("marks");
        chip.firstElementChild.append(...marks);
        chips.unshift(chip);
    }
    part.querySelector(".clip-top-chips").replaceChildren(...chips);
    part.querySelector(".clip-preview").dataset.clip = card.preview;
    part.querySelector(".clip-link").ariaLabel = `Open ${card.title}`;
};
const updateCard = (card, facts) => {
    Object.assign(card, facts);
    if (card.element) dressCard(card.element, card);
    return card;
};

const cardElement = (card) => {
    const fills = Math.abs((card.width * 9) / (card.height * 16) - 1) < 0.12;
    const part = made("card", { ".length": lengthText(card.length) });
    part.style.setProperty("--picture", `url("${card.picture}")`);
    part.querySelector(".clip-thumb").classList.toggle("filled", fills);
    const image = part.querySelector("img");
    if (fills) image.classList.add("object-cover");
    else image.style[card.width * 9 < card.height * 16 ? "width" : "height"] = "auto";
    image.onanimationend = () => image.classList.remove("fade-in");
    image.onerror = () => image.remove();
    image.src = card.picture;
    part.querySelector(".clip-preview").dataset.start = card.start;
    dressCard(part, card);
    part.addEventListener(
        "pointerenter",
        () => {
            part.querySelector(".clip-volume").append(volumeElement());
            showSound();
        },
        { once: true }
    );
    const place = part.querySelector(".menu-place");
    place.querySelector("button").onclick = () => openMenu(card, place);
    place.toggleAttribute("data-waiting", !!card.saving);
    const open = part.querySelector(".clip-link");
    open.href = `${card.link}#edit`;
    open.ariaDescription = `${card.date}, ${lengthText(card.length)}`;
    open.onclick = (event) => {
        if (event.ctrlKey || event.shiftKey || event.metaKey) return;
        event.preventDefault();
        letsClip.leave();
        history.pushState({ fromList: true }, "", open.href);
        const video = playerOf(card, { source: touched ? card.preview : card.video });
        travel(() => editor.open(card, { video }), card);
    };
    return part;
};

const isFiltered = () => view.unedited || view.left.size > 0;
const splitsUnedited = () => cards.some((card) => card.unedited) && cards.some((card) => !card.unedited);

const drawList = (fromTop) => {
    const query = view.query.trim();
    const wanted = plain(query);
    const sources = new Set(cards.map((card) => card.source));
    view.left = view.only ? sources.difference(new Set([view.only])) : view.left.intersection(sources);
    view.unedited &&= !view.only;
    view.only = null;
    const found = cards
        .filter((card) => !view.left.has(card.source) && (card.unedited || !view.unedited) && [card.title, card.stem, card.source, card.group, card.date].some((text) => plain(text).includes(wanted)))
        .sort(orders[view.sort]);
    const grouped = view.sort === "Newest" || view.sort === "Oldest";
    listed.querySelector(".sort").disabled = found.length < 2 && view.sort === "Newest";
    listed.querySelector(".sort-badge").hidden = view.sort === "Newest";
    listed.querySelector(".filter").disabled = !isFiltered() && sources.size < 2 && !splitsUnedited();
    listed.querySelector(".filter-badge").hidden = !isFiltered();
    listed.querySelector(".filter-badge").textContent = (view.left.size && Math.max(1, sources.size - view.left.size)) + view.unedited;
    listed.querySelector(".clear").hidden = !view.query;

    const scroller = listed.querySelector(".page-scroll");
    const change = () => {
        const focused = document.activeElement;
        const top = made("title", { h5: "Clips", p: query || isFiltered() ? `${found.length} of ${cards.length}` : String(cards.length) });
        top.classList.toggle("sticky", !grouped);
        const groups = [...Map.groupBy(found, (card) => (grouped ? card.group : ""))].map(([group, members]) => {
            const section = made("group");
            if (group) {
                const title = made("title", { h5: group, p: String(members.length) });
                title.classList.add("sticky");
                section.prepend(made("cover"), title);
            }
            for (const card of members) {
                card.element ??= cardElement(card);
                card.element.querySelector(".name").replaceChildren(...marked(card.title, query));
                card.element.querySelector(".clip-time").textContent = group === "Today" || group === "Yesterday" ? card.at : card.date;
            }
            section.querySelector(".clip-grid").append(...members.map((card) => card.element));
            return section;
        });
        if (!found.length) groups.push(stateElement("#FilterList", isFiltered() ? "No Clips Match This Filter" : "No Clips Found", "Show All Clips", showAll));
        scroller.replaceChildren(top, ...groups);
        focused.focus({ preventScroll: true });
        if (fromTop) scroller.scrollTop = 0;
        showSound();
    };
    if (scroller.isConnected && scroller.startViewTransition) scroller.startViewTransition(change);
    else change();
};

const showAll = () => {
    view.left.clear();
    view.unedited = false;
    view.query = listed.querySelector(".clip-search input").value = "";
    drawList(true);
};

const sortMenu = document.querySelector("#sort-menu");
for (const sort of Object.keys(orders)) {
    const item = made("sort", { span: `${sort} First` });
    item.value = sort;
    item.onclick = () => {
        view.sort = sort;
        keepView();
        drawList(true);
    };
    sortMenu.firstElementChild.append(item);
}
sortMenu.addEventListener("beforetoggle", () => {
    for (const item of sortMenu.querySelectorAll("button")) item.ariaChecked = item.value === view.sort;
});

const filterMenu = document.querySelector("#filter-menu");
const filterRow = (text, count, icon, isOn, disabled, set) => {
    const row = made("source", { ".name": text, ".count": String(count) });
    row.querySelector(".place").replaceWith(...icon);
    row.classList.toggle("mud-disabled", disabled);
    const box = row.querySelector("input");
    box.checked = isOn;
    box.disabled = disabled;
    const show = () => {
        draw(row, box.checked ? "#CheckBox" : "#CheckBoxOutlineBlank");
        document.querySelector("#filter-reset").disabled = !isFiltered();
    };
    box.onchange = () => {
        set(box.checked);
        show();
        drawList(true);
    };
    show();
    return row;
};
const drawFilter = () => {
    const sources = [...Map.groupBy(cards, (card) => card.source)].sort(([first], [second]) => first.localeCompare(second, undefined, { sensitivity: "base" }));
    filterMenu.querySelector(".filter-option").replaceChildren(
        filterRow("Only Unedited Clips", cards.filter((card) => card.unedited).length, [], view.unedited, !view.unedited && !splitsUnedited(), (isOn) => (view.unedited = isOn))
    );
    filterMenu.querySelector(".filter-list").replaceChildren(
        ...sources.map(([source, members]) =>
            filterRow(source, members.length, [iconElement(members[0], 20)], !view.left.has(source), sources.length < 2, (isOn) => (isOn ? view.left.delete(source) : view.left.add(source)))
        )
    );
};
filterMenu.addEventListener("beforetoggle", ({ newState }) => newState === "open" && drawFilter());
document.querySelector("#filter-reset").onclick = () => {
    view.left.clear();
    view.unedited = false;
    drawFilter();
    drawList(true);
};

const listElement = () => {
    const part = made("list");
    const field = part.querySelector(".clip-search input");
    let typing = 0;
    field.oninput = () => {
        clearTimeout(typing);
        typing = setTimeout(() => {
            view.query = field.value;
            drawList(true);
        }, 250);
    };
    field.onkeydown = ({ key }) => {
        if (key === "Enter" && touched) field.blur();
    };
    part.querySelector(".clear").onclick = () => {
        view.query = field.value = "";
        field.focus();
        drawList(true);
    };
    part.querySelector(".page-scroll").addEventListener("scroll", ({ target }) => (view.scrolled = target.scrollTop), { passive: true });
    return part;
};

const travel = async (change, card) => {
    const image = card?.element?.querySelector(".clip-thumb > img");
    if (!image || !document.startViewTransition) return change();
    image.style.viewTransitionName = "clip";
    await document
        .startViewTransition(change)
        .finished.catch(() => {});
    image.style.viewTransitionName = "";
};

const showPage = (part, card) => {
    opened = card;
    letsClip.detach();
    const left = page.querySelector(".player video");
    page.replaceChildren(part);
    left?.removeAttribute("src");
    left?.load();
    document.title = card?.title ?? "LetsClip";
    document.body.classList.toggle("owner", isOwner());
    letsClip.tint(card?.picture);
    showSound();
};

const say = (...words) => showPage(stateElement(...words));

const playerOf = (card, { source = card.video, plays = true } = {}) => {
    const video = Object.assign(document.createElement("video"), { poster: card.picture, src: source, playsInline: true });
    letsClip.applySound(video);
    if (plays) video.play().catch(() => {});
    return video;
};

const showClip = (card, video = playerOf(card)) => {
    const { Size: weight = "", ...format } = Object.fromEntries(card.facts);
    const part = made("clip", {
        ".name": card.title,
        ".game": card.source === card.title ? "" : card.source,
        ".when": card.date,
        ".format": Object.values(format).join(" · "),
        ".weight": weight,
        ".length": lengthText(card.length),
    });
    part.querySelector(".player-time").dataset.widest = `${lengthText(card.length - 0.1)} / ${lengthText(card.length)}`;
    const player = part.querySelector(".player");
    player.prepend(video);

    let quiet = 0;
    const stir = () => {
        delete part.dataset.quiet;
        clearTimeout(quiet);
        quiet = setTimeout(() => part.toggleAttribute("data-quiet", !video.paused && (touched || !part.querySelector(".under:hover"))), 2500);
    };
    part.onpointermove = stir;

    const toggle = part.querySelector(".toggle");
    const seek = part.querySelector(".seek input");
    const filled = part.querySelector(".seek .mud-slider-filled");
    const now = part.querySelector(".now");
    const play = () => (video.paused ? video.play().catch(() => {}) : video.pause());
    let rest = 0;
    const follow = () => {
        const time = video.currentTime;
        const length = video.duration || card.length;
        const [pixel, tenth] = [(1000 * length) / seek.offsetWidth, 100 - ((time * 1000 + 50) % 100)];
        const text = lengthText(time);
        seek.value = time / length;
        filled.style.width = `${(time / length) * 100}%`;
        if (seek.ariaValueText !== text) letsClip.write(now, (seek.ariaValueText = text));
        clearTimeout(rest);
        if (!video.paused && video.isConnected) rest = setTimeout(follow, Math.max(16, Math.min(pixel, tenth)));
    };
    const turned = () => {
        drawTool(toggle, video.paused ? "#PlayArrow" : "#Pause", video.paused ? "Play" : "Pause");
        player.toggleAttribute("data-idle", video.paused && !video.currentTime);
        follow();
        stir();
    };
    let stalled = 0;
    const lighten = () => {
        if (!video.isConnected || !card.preview || video.src === card.preview) return;
        const { currentTime, videoWidth: width, videoHeight: height } = video;
        if (video.readyState > 1) {
            const frame = Object.assign(document.createElement("canvas"), { width, height });
            frame.getContext("2d").drawImage(video, 0, 0);
            video.poster = frame.toDataURL("image/jpeg");
        }
        video.src = card.preview;
        video.currentTime = currentTime;
        video.play().catch(() => {});
    };
    const wait = (waits) => {
        player.toggleAttribute("data-waiting", waits);
        clearTimeout(stalled);
        if (waits) stalled = setTimeout(lighten, 2000);
    };
    for (const name of ["play", "pause", "seeking", "loadedmetadata"]) video.addEventListener(name, turned);
    video.addEventListener("waiting", () => wait(true));
    for (const name of ["playing", "canplay", "pause", "error"]) video.addEventListener(name, () => wait(false));
    video.addEventListener("error", () => {
        player.replaceWith(stateElement("#VideocamOff", "This clip could not play this time", "Try Again", () => showClip(card)));
        part.querySelector(".control-line")?.remove();
    });
    seek.oninput = () => (video.currentTime = seek.value * (video.duration || card.length));
    toggle.onclick = play;
    player.onclick = () => document.fullscreenElement || play();
    player.ondblclick = part.querySelector(".full").onclick = () => {
        document.activeElement.blur();
        letsClip.fullScreen();
    };
    toggle.after(volumeElement());
    part.querySelector(".clip-icon").append(iconElement(card, 44));
    part.querySelector(".back").onclick = () => (history.state?.fromList ? history.back() : goHome());
    part.querySelector(".edit").onclick = () => {
        history.pushState(null, "", "#edit");
        editor.open(card);
    };
    prepareSteps(part, card);

    showPage(part, card);
    turned();
    wait(!video.paused && video.readyState < 3);
    if (video.error) video.dispatchEvent(new Event("error"));
};

document.addEventListener("keydown", (event) => {
    const toggle = document.querySelector(".toggle");
    if (event.key !== " " || !toggle || event.target.closest("a, button")) return;
    event.preventDefault();
    toggle.click();
});

const showList = () => {
    const { scrolled } = view;
    const left = document.documentElement.dataset.input === "keys" ? opened?.element : null;
    showPage(listed);
    listed.querySelector(".page-scroll").scrollTop = scrolled;
    left?.querySelector(".clip-link").focus({ preventScroll: true });
};

const latest = async (renewed) => {
    const key = await access();
    if (!key) return key;
    try {
        return await list(key);
    } catch (error) {
        if (!error.expired || renewed) throw error;
        expire();
        return latest(true);
    }
};

const showCards = (found) => {
    cards = found;
    if (!cards.length) return false;
    listed = listElement();
    drawList();
    showList();
    return true;
};
const keepCards = () => cards && store?.getItem(kept) && store.setItem(keptCards, JSON.stringify(cards.map(({ name, details, icon, preview }) => [name, details, { icon, preview }])));
const recall = () => {
    const last = JSON.parse((!cards && store?.getItem(keptCards)) || "[]");
    if (!last.length || !showCards(last.map(([name, details, more]) => Object.assign(cardOf(name, details) ?? {}, more)).filter(({ link }) => link))) return false;
    listedAt = 1;
    return true;
};

const load = async () => {
    const answer = new URLSearchParams(location.hash.slice(1));
    if (location.hash) history.replaceState(null, "", gallery);
    const { since = 0 } = JSON.parse(store?.getItem(kept) || "{}");
    returning = answer.has("code");
    const recalled = (returning || Date.now() - since < lastingSignIn) && recall();
    if (!recalled) showPage(made("wait"));
    try {
        if ((returning || answer.has("error")) && !(await returned(answer).finally(() => (returning = false)))) return say("#Cloud", "Signing in did not finish this time", "Sign In", signIn);
        if (recalled) return await refresh();
        const found = await latest();
        if (found === undefined) return;
        if (found === null) return say("#Cloud", "Sign in to see the clips in your cloud", "Sign In", signIn);
        if (here() === gallery && !showCards(found)) say("#VideoLibrary", "No Clips in the Cloud Yet");
    } catch {
        if (here() === gallery) say("#CloudOff", "The clips could not be listed this time", "Try Again", load);
    }
};

const refresh = async () => {
    if (document.hidden || here() !== gallery || !listedAt || Date.now() - listedAt < 60000) return;
    if (!cards?.length) return load();
    listedAt = Date.now();
    try {
        const named = naming;
        const found = await latest();
        if (!found || named !== naming) return;
        if (!found.length) return load();
        const known = new Map(cards.map((card) => [card.name, card]));
        let changed = found.length !== cards.length;
        cards = found.map((card) => {
            const old = known.get(card.name);
            if (old && ["details", "icon", "preview", "group"].every((part) => old[part] === card[part])) return old;
            changed = true;
            return old ? updateCard(old, card) : card;
        });
        if (changed) drawList();
    } catch (error) {
        listedAt = 1;
        if (!error.barred) return;
        store?.removeItem(keptCards);
        cards = null;
        load();
    }
};
document.addEventListener("visibilitychange", () => (document.hidden ? keepCards() : refresh()));
window.addEventListener("online", refresh);

const goHome = () => {
    if (here() === gallery) return;
    history.pushState(null, "", gallery);
    route();
};

const markSaving = (card) => card.element?.querySelector(".menu-place").toggleAttribute("data-waiting", !!card.saving);
const setCards = (changed) => {
    if (!cards) return;
    cards = changed;
    if (here() === gallery && !(cards.length && listed?.isConnected)) load();
    else if (cards.length) drawList();
};
const swapCard = (old, next) => {
    old.next = next;
    delete next.next;
    setCards(cards?.map((card) => (card === old ? next : card)));
    if (opened !== old) return;
    history.replaceState(history.state, "", next.link + location.hash);
    showCard(next, { plays: false });
};
const removeCard = async (card) => {
    try {
        await naming;
        const undo = await saver.remove(card);
        if (!cards) store?.removeItem(keptCards);
        setCards(cards?.filter((each) => each !== card));
        if (opened === card) goHome();
        tell("Removed from the cloud", true, async () => {
            await undo();
            setCards([...(cards ?? []), card]);
        });
    } catch {
        tell("The clip could not be removed this time", false);
    }
};
const showCard = (card, { plays = true, video = null } = {}) => {
    if (location.hash === "#edit" && isOwner()) editor.open(card, { plays, video });
    else showClip(card, video ?? playerOf(card, { plays }));
};

document.querySelector("#sign-out").onclick = () => {
    for (const name of [kept, keptCards]) store?.removeItem(name);
    location.assign(gallery);
};

const own = document.querySelector("meta[name=clip]");
const ownCard = own && cardOf(decodeURIComponent(location.pathname.slice(location.pathname.lastIndexOf("/") + 1)), own.content);
const cardAt = (link) => {
    let card = [...(cards ?? []), ownCard].find((each) => each?.link === link);
    while (card?.next) card = card.next;
    return card;
};

const route = (event) => {
    document.activeElement?.blur();
    const card = cardAt(here());
    const flies = !event?.hasUAVisualTransition;
    if (card) travel(() => showCard(card), flies && card);
    else if (here() !== gallery) location.reload();
    else if (cards?.length) travel(showList, flies && cardAt(opened?.link)).then(refresh);
    else load();
};
window.addEventListener("popstate", route);

const stored = JSON.parse(store?.getItem(keptView) || "{}");
if (stored.sort in orders) view.sort = stored.sort;
letsClip.setVolume(stored.volume || sound.volume, !!stored.muted);

const moved = document.querySelector("meta[property='og:url']")?.content;
if (moved?.startsWith(`${container}/`) && moved !== here()) location.replace(moved + location.hash);
else if (ownCard) {
    ownCard.preview = document.querySelector("meta[property='og:video']")?.content;
    const video = document.querySelector("body > video");
    video.controls = false;
    letsClip.applySound(video);
    video.play().catch(() => {});
    showCard(ownCard, { video });
} else if (here() === gallery) load();
