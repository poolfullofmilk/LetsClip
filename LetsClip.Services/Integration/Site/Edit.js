const editor = (() => {
    const step = 0.1;
    const tolerance = 0.005;
    const partIcons = { Game: ["#VolumeUp", "#VolumeOff"], "Voice Chat": ["#Headset", "#HeadsetOff"], Microphone: ["#Mic", "#MicOff"] };
    const typed = /^(?:(?:(?<hours>\d+):)?(?<minutes>\d+):|(?:(?<longHours>\d+)h)?(?:(?<longMinutes>\d+)m)?)(?:(?<seconds>\d+(?:[.,]\d*)?)s?)?$/;
    let drawn = null;
    let running = 0;

    const secondsIn = (text) => {
        const tidy = text.replace(/\s/g, "").toLowerCase();
        const { groups } = (tidy && typed.exec(tidy)) || {};
        if (!groups) return null;
        const { hours, minutes, longHours, longMinutes, seconds } = groups;
        return Math.round((Number(hours ?? longHours ?? 0) * 3600 + Number(minutes ?? longMinutes ?? 0) * 60 + Number((seconds ?? "0").replace(",", "."))) * 10) / 10;
    };

    const hasGap = ({ gapStart, gapEnd }) => gapEnd > gapStart;
    const partsOf = (change) => (hasGap(change) ? [[change.start, change.gapStart], [change.gapEnd, change.end]] : [[change.start, change.end]]);
    const changeOf = (card) => (card.change ??= { start: 0, end: card.length, gapStart: 0, gapEnd: 0, crop: null, cropping: false, sound: new Map() });
    const soundOf = ({ sound }) => {
        const levels = [...sound].map(([name, { volume, muted }]) => [name, muted ? 0 : volume]);
        return levels.every(([, level]) => level === 1) ? null : levels.filter(([, level]) => level);
    };
    const editOf = (change) => ({ parts: partsOf(change), crop: change.crop, sound: soundOf(change) });
    const kindOf = (card, change) => {
        const isCut = change.start > tolerance || change.end < card.length - tolerance || hasGap(change);
        const kinds = [isCut && "Cut", change.crop && "Crop", soundOf(change) && "Audio"].filter(Boolean);
        return kinds.length > 1 ? "Changes" : kinds[0];
    };

    const redraw = (card) => {
        if (drawn?.card === card && drawn.part.isConnected) drawn.show();
        markSaving(card);
    };

    const save = async (card, kind) => {
        snackbars.replaceChildren();
        const stop = new AbortController();
        card.saving = { share: 0, started: performance.now(), cancel: () => stop.abort() };
        running++;
        redraw(card);
        const awake = touched ? await navigator.wakeLock?.request("screen").catch(() => null) : null;
        const told = (share) => {
            card.saving.share = share;
            redraw(card);
        };
        try {
            await naming;
            const { card: next, undo } = await saver.save(card, editOf(changeOf(card)), told, stop.signal);
            swapCard(card, next);
            tell(`Saved the ${kind.toLowerCase()}`, true, async () => {
                await naming;
                await undo();
                swapCard(next, card);
            });
        } catch {
            if (!stop.signal.aborted) tell("The changes could not be saved this time", false);
        } finally {
            card.saving = null;
            running--;
            awake?.release();
            redraw(card);
        }
    };
    window.addEventListener("beforeunload", (event) => running && event.preventDefault());

    const rename = (card, title) => {
        const { given } = card;
        const next = saver.titled(card, title);
        const show = (facts) => {
            updateCard(card, facts);
            if (opened === card) document.title = card.title;
            if (cards) drawList();
        };
        show(next);
        naming = naming
            .then(() => saver.rename(next))
            .then(
                () => tell("Updated the name", true),
                () => {
                    tell("The name could not be saved this time", false);
                    if (card.given !== title) return;
                    show(saver.titled(card, given));
                    if (drawn.card === card) drawn.part.querySelector(".clip-name-field input").value = given ?? "";
                }
            );
    };

    const buffered = async (video) => {
        const from = video.currentTime;
        for (let tries = 0; tries < 40 && !video.error; tries++) {
            const { buffered: spans, currentTime, duration } = video;
            if (currentTime > from + 1 || (spans.length && spans.end(spans.length - 1) >= Math.min(currentTime + 2, duration - 0.1))) return;
            await new Promise((done) => setTimeout(done, 100));
        }
    };

    const open = (card, { video = null, plays = true } = {}) => {
        const change = changeOf(card);
        const isGame = card.glyph === "#SportsEsports";
        const part = made("edit", { ".origin": isGame ? "Game" : "Monitor", ".recorded": card.date, ".whole": lengthText(card.length) });
        const find = (place) => part.querySelector(place);
        const [player, timeline, track, frame] = [".player", ".timeline", ".timeline-track", ".crop-frame"].map(find);
        let source = touched ? card.preview : card.video;
        let sources = [];
        video ??= playerOf(card, { source, plays });
        player.prepend(video);
        part.style.setProperty("--clip-aspect", card.width / card.height);

        const tool = (name, icon, text, press) => {
            const button = made("tool");
            button.classList.add(name);
            button.onclick = press;
            drawTool(button, icon, text);
            return button;
        };
        const gapTool = tool("gap-tool", "#ContentCut", "Cut Out a Part", () => {
            if (!hasGap(change)) return letsClip.cutOut();
            Object.assign(change, { gapStart: 0, gapEnd: 0 });
            show();
        });
        const cropTool = tool("crop-tool", "#Crop", "Crop", () => {
            change.cropping = !change.cropping;
            if (change.cropping) letsClip.showCrop(frame, change.crop ?? saver.everything);
            else change.crop = null;
            show();
        });
        const play = tool("play", "#PlayArrow", "Play", () => (video.paused ? letsClip.play() : letsClip.pause()));
        find(".tools").prepend(gapTool, cropTool);
        find(".watch").append(play, volumeElement(), tool("full", "#Fullscreen", "Full Screen", () => letsClip.fullScreen()));

        const [start, end] = ["Start", "End"].map((edge) => {
            const name = edge.toLowerCase();
            const field = made("trim", { label: `Cut ${edge}`, legend: `Cut ${edge}` });
            const input = field.querySelector("input");
            const later = tool("later", "#KeyboardArrowUp", `Cut ${edge} Later`, () => letsClip.stepEdge(name, 1));
            const earlier = tool("earlier", "#KeyboardArrowDown", `Cut ${edge} Earlier`, () => letsClip.stepEdge(name, -1));
            field.dataset.edge = edge;
            input.ariaLabel = `Cut ${edge}`;
            input.onkeydown = ({ key }) => {
                if (key === "Escape") input.value = "";
                if (key === "Enter" || key === "Escape") input.blur();
            };
            input.onchange = () => {
                const time = secondsIn(input.value);
                if (time !== null) letsClip.place(name, time);
            };
            input.onblur = () => (input.value = lengthText(change[name]));
            for (const button of [later, earlier]) button.tabIndex = -1;
            field.querySelector(".trim-spin").append(later, earlier);
            field.querySelector(".trim-set").append(tool("mark", edge === "Start" ? "#FirstPage" : "#LastPage", `Set Cut ${edge} Here`, () => letsClip.mark(name)));
            find(".trim-fields").append(field);
            return { later, earlier };
        });

        const audio = find(".audio");
        const heardParts = () => {
            audio.hidden = !change.sound.size;
            const levels = [...change.sound.keys()].sort((first, second) => Object.keys(partIcons).indexOf(first) - Object.keys(partIcons).indexOf(second));
            const hasVoice = change.sound.has("Voice Chat");
            const labels = { Game: hasVoice && isGame ? card.source : "System Audio", "Voice Chat": "Discord and Other Voice Chat", Microphone: "Microphone", "": "Audio" };
            audio.querySelector(".levels").replaceChildren(
                ...levels.map((name) => {
                    const level = change.sound.get(name);
                    const set = (volume, muted) => {
                        Object.assign(level, { volume, muted });
                        balance();
                        show();
                    };
                    const element = volumeElement({ silent: () => level.muted, level: () => level.volume, set });
                    element.dataset.part = name;
                    element.redraw = () => drawVolume(element, level.muted ? 0 : level.volume, partIcons[name] ?? partIcons.Game, ` ${labels[name]}`);
                    return element;
                })
            );
        };
        const balance = async () => {
            const sound = soundOf(change);
            const index = await card.sounds;
            const levels = Object.fromEntries(sound ?? []);
            letsClip.balance([sound ? (levels[""] ?? 0) : 1, ...(sound && index ? index.sounds.map(({ name }) => levels[name] ?? 0) : [])], sound?.length ? sources : []);
        };

        const compare = (name, was, now) => {
            const value = find(`.${name}`);
            value.toggleAttribute("data-changed", was !== now);
            value.firstElementChild.textContent = was;
            value.lastElementChild.textContent = now;
        };
        const [save, cancel, progress] = [".save", ".cancel", ".saving"].map(find);
        const show = (live = change) => {
            const { saving, index } = card;
            const gapped = hasGap(live);
            const kind = kindOf(card, live);
            const { width, height } = saver.boxOf(card, live.crop);
            const canRecode = !index || (!!window.VideoEncoder && !!index.video && !!mp4.setupOf(index.video));
            const resolution = `${card.width} × ${card.height}`;
            compare("length-value", lengthText(card.length), lengthText(saver.secondsOf(partsOf(live))));
            compare("size-value", sizeText(card.bytes), kind && index ? sizeText(saver.weigh(index, editOf(live))) : sizeText(card.bytes));
            compare("resolution-value", resolution, live.crop ? `${width} × ${height}` : resolution);
            for (const element of audio.querySelectorAll(".volume")) element.redraw();
            if (live !== change) return;

            letsClip.paint(change);
            for (const place of [".timeline-gap", "[data-handle=gapStart]", "[data-handle=gapEnd]"]) find(place).toggleAttribute("data-hidden", !gapped);
            find(".crop-box").toggleAttribute("data-hidden", !change.cropping);
            for (const place of [track, find(".crop-box")]) place.toggleAttribute("data-locked", !!saving);
            drawTool(gapTool, "#ContentCut", gapped ? "Keep This Part" : "Cut Out a Part", gapped);
            drawTool(cropTool, "#Crop", change.cropping ? "Remove Crop" : "Crop", change.cropping);
            gapTool.disabled = !!saving || (!gapped && (!canRecode || change.end - change.start < 10 * step));
            cropTool.disabled = !!saving || (!change.cropping && !canRecode);
            for (const control of part.querySelectorAll(":is(.trim-fields, .audio) :is(button, input), .clip-name-field input")) control.disabled = !!saving;
            const room = step + tolerance;
            start.later.disabled ||= (gapped ? change.gapStart : change.end) - change.start <= room;
            start.earlier.disabled ||= change.start <= 0;
            end.later.disabled ||= change.end >= card.length;
            end.earlier.disabled ||= change.end - (gapped ? change.gapEnd : change.start) <= room;

            draw(save, kind ? "#Save" : shares ? "#Share" : "#Link");
            save.querySelector(".label").textContent = kind ? `Save ${kind}` : shares ? "Share" : "Copy Link";
            save.hidden = !!saving;
            cancel.hidden = progress.hidden = !saving;
            if (!saving) return;
            const left = saving.share > 0.02 ? ((performance.now() - saving.started) / 1000 / saving.share) * (1 - saving.share) : null;
            progress.querySelector(".detail").textContent = `${Math.round(saving.share * 100)}%${left === null ? "" : ` · About ${lengthText(Math.max(1, Math.round(left)))} Left`}`;
            progress.querySelector(".mud-progress-linear-bar").style.transform = `translateX(-${100 - saving.share * 100}%)`;
        };

        const attach = (opening) => letsClip.attach(video, source, find(".timeline-playhead"), track, host, card.length, change.start, change.end, change.gapStart, change.gapEnd, shown(0.5, 1)[1], card.index ? mp4.framesOf(card.index.video) : [], opening);
        const lighten = () => {
            if (source === card.preview) return false;
            source = card.preview;
            attach(false);
            balance();
            return true;
        };
        const told = {
            OnPaused: (paused) => drawTool(play, paused ? "#PlayArrow" : "#Pause", paused ? "Play" : "Pause"),
            OnPlayerReady: () => timeline.classList.remove("loading"),
            OnPlayerStalled: lighten,
            OnPlayerError: () => {
                if (lighten()) return;
                letsClip.detach();
                player.replaceWith(stateElement("#VideocamOff", "This clip could not play this time", "Try Again", () => open(card)));
            },
            OnRange: (start, end, gapStart, gapEnd) => {
                Object.assign(change, { start, end, gapStart, gapEnd });
                show();
            },
            OnRanging: (start, end, gapStart, gapEnd) => show({ ...change, start, end, gapStart, gapEnd }),
            OnCrop: (left, top, width, height) => {
                const crop = { left, top, width, height };
                const [whole, box] = [null, crop].map((each) => saver.boxOf(card, each));
                change.crop = box.width < whole.width || box.height < whole.height ? crop : null;
                show();
            },
            OnCropping: (left, top, width, height) => show({ ...change, crop: { left, top, width, height } }),
        };
        const host = { invokeMethodAsync: async (name, ...values) => told[name](...values) };

        const name = find(".clip-name-field input");
        name.value = card.given ?? "";
        name.placeholder = card.usual;
        name.onkeydown = ({ key }) => {
            if (key === "Escape") name.value = card.given ?? "";
            if (key === "Enter" || key === "Escape") name.blur();
        };
        name.onblur = () => {
            const title = name.value.trim() || null;
            name.value = title ?? "";
            if (title !== card.given) rename(card, title);
        };

        const origin = find(".source-chip");
        origin.append(chipElement(card).firstElementChild);
        origin.dataset.tip = `Show ${card.source} Clips`;
        origin.onclick = () => {
            Object.assign(view, { only: card.source, scrolled: 0 });
            if (cards?.length) showAll();
            goHome();
        };
        find(".back").onclick = () => (history.state?.fromList ? history.back() : goHome());
        save.onclick = () => {
            const kind = kindOf(card, change);
            if (kind) editor.save(card, kind);
            else shareCard(card);
        };
        cancel.onclick = () => card.saving?.cancel();
        find(".menu-place button").onclick = () => openMenu(card, find(".menu-place"));

        showPage(part, card);
        drawn = { card, part, show };
        letsClip.showCrop(frame, change.crop ?? saver.everything);
        heardParts();
        show();
        attach(plays);
        const ready = plays ? buffered(video) : Promise.resolve();
        card.reading ??= ready
            .then(() => saver.read(card.video))
            .then(
                (index) => (card.index = index),
                () => (card.reading = null)
            );
        card.sounds ??= ready.then(() => saver.read(`${card.link}.parts.mp4`)).catch(() => null);
        card.sources ??= card.sounds.then((index) => (index ? saver.playable(index) : [])).catch(() => []);
        card.wave ??= fetch(`${card.link}.sound.txt`).then(async (answer) => (answer.ok ? (await answer.text()).trim().split(" ").map(Number) : null), () => null);
        const strip = find(".timeline-strip");
        ready.then(() => letsClip.showStrip(strip, `${card.link}.strip40.jpg`, 40));
        card.wave.then((levels) => part.isConnected && letsClip.showWave(strip, levels));
        card.reading.then((index) => {
            if (!index || !part.isConnected) return;
            if (index.video) letsClip.setFrames(mp4.framesOf(index.video));
            show();
        });
        Promise.all([card.sounds, card.sources, card.reading]).then(([index, made]) => {
            const names = index ? saver.heardIn(index) : card.index?.sounds.length ? [""] : [];
            sources = made;
            for (const each of names) if (!change.sound.has(each)) change.sound.set(each, { volume: 1, muted: false });
            if (!part.isConnected) return;
            heardParts();
            if (soundOf(change)) balance();
            show();
        });
    };

    return { open, save };
})();
