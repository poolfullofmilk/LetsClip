Object.assign(
    window.letsClip,
    (() => {
        const step = 0.1;

        const inside = 0.0005;
        const startup = 0.07;
        let state = null;

        let left = null;

        const duration = () => state.duration;
        const clamp = (time) => Math.min(duration(), Math.max(0, time));
        const percent = (time) => `round(${Math.min(100, Math.max(0, (time / duration()) * 100))}%, var(--device-pixel))`;

        const loop = () => {
            if (!state) return;
            state.rest = null;
            const { video, playhead, dotnet } = state;
            const range = readRange();
            if (state.stops && !video.paused && video.currentTime >= range.end) {
                video.pause();
                video.currentTime = Math.max(0, range.end - inside);
            }
            if (!video.paused && inGap(range, video.currentTime)) video.currentTime = range.gapEnd + inside;
            follow();
            const time = video.currentTime;
            const place = `${(time / duration()) * 100}cqw`;
            playhead.style.translate = video.paused ? `round(${place}, var(--device-pixel))` : place;
            const now = performance.now();
            if (video.paused !== state.paused || (time !== state.sent && now - state.reported > 95)) {
                state.reported = now;
                state.sent = time;
                state.paused = video.paused;
                dotnet.invokeMethodAsync("OnPlayerTime", time, video.paused).catch(() => {});
            }
            if (video.paused) return void (time !== state.sent && kick());
            const ahead = [range.gapStart, range.end].filter((bound) => bound > time).map((bound) => ((bound - time) / video.playbackRate) * 1000);
            state.rest = window.letsClip.nextFrame(video, loop, Math.min(100, ...ahead));
        };

        const follow = () => {
            const { video, parts, levels } = state;
            const plays = !video.paused && !video.seeking && video.readyState > 2;
            let together = true;
            parts.forEach((part, index) => {
                if (!levels[index + 1]) return part.pause();
                const late = video.currentTime - part.currentTime;
                const lost = !part.seeking && Math.abs(late) > (part.paused ? 0.01 : 0.3);
                if (lost) part.currentTime = video.currentTime + (plays ? startup : 0);
                part.playbackRate = lost || part.seeking ? 1 : 1 + Math.round(late * 20) / 20;
                if (plays === part.paused) plays ? part.play().catch(() => {}) : part.pause();
                if (plays && (part.seeking || part.readyState < 3 || Math.abs(late) > 0.05)) together = false;
            });
            if (!together || state.shown === levels) return;
            state.shown = levels;
            [video, ...parts].forEach((media, index) => {
                media.dataset.level = levels[index] ?? 0;
                window.letsClip.applySound(media);
            });
        };

        const balance = (levels, sources) => {
            if (!state) return;
            state.levels = levels;
            if (!state.parts.length) {
                state.parts = sources.map((source) => {
                    const part = document.createElement("audio");
                    part.dataset.level = 0;
                    part.preload = "auto";
                    part.src = source;
                    window.letsClip.applySound(part);
                    state.video.parentElement.append(part);
                    return part;
                });
            }
            follow();
        };

        const wakers = ["play", "pause", "seeking", "seeked", "waiting"];
        const kick = () => {
            if (!state) return;
            follow();
            state.rest?.();
            const frame = requestAnimationFrame(loop);
            state.rest = () => cancelAnimationFrame(frame);
        };

        const boundsOf = (frames, length) => [...new Set(frames.map((time) => Math.max(0, time)).filter((time) => time < length)), length].sort((first, second) => first - second);

        const attach = (video, source, playhead, timeline, dotnet, length, start, end, gapStart, gapEnd, separator, frames, opening, waits) => {
            detach();
            const kept = opening ? null : left;
            left = null;
            if (video.getAttribute("src") !== source) video.setAttribute("src", source);
            const bounds = boundsOf(frames, length);
            const listening = new AbortController();
            const { signal } = listening;
            state = { video, playhead, timeline, dotnet, separator, bounds, listening, duration: length, reported: 0, sent: -1, paused: true, stops: false, rest: null, plays: opening || (!waits && kept?.playing), drag: null, timelineBox: null, live: { busy: false, next: null }, parts: [], levels: [1], shown: null };
            const saved = { start, end, gapStart, gapEnd };
            const range = snapped(saved);
            paint(range);
            if (edges.some((edge) => range[edge] !== saved[edge])) commit(range);
            const hadData = video.readyState >= 2;
            video.currentTime = kept && Math.abs(kept.duration - length) <= step / 2 ? kept.time : range.start + inside;
            const failed = () => {
                release(video);
                dotnet.invokeMethodAsync("OnPlayerError", video.currentTime).catch(() => {});
            };
            const loaded = () => {
                dotnet.invokeMethodAsync("OnPlayerReady").catch(() => {});
                if (state.plays) play();
                if (video.seeking) video.addEventListener("seeked", () => release(video), { signal, once: true });
                else release(video);
            };
            video.addEventListener("error", failed, { signal });
            video.addEventListener("loadeddata", loaded, { signal, once: true });
            if (hadData || video.readyState >= 2) loaded();
            if (video.error) failed();
            video.parentElement.addEventListener("click", click, { signal });
            video.parentElement.addEventListener("dblclick", fullScreen, { signal });
            video.parentElement.addEventListener("pointerdown", cropDown, { signal });
            cropSizes.observe(video);
            cropSizes.observe(video.parentElement);
            timeline.addEventListener("pointerdown", down, { signal });
            timeline.addEventListener("pointermove", move, { signal });
            timeline.addEventListener("pointerup", up, { signal });
            timeline.addEventListener("pointercancel", up, { signal });
            for (const name of wakers) video.addEventListener(name, kick, { signal });
            video.addEventListener("seeking", () => (state.stops = video.currentTime <= readRange().end), { signal });
            video.addEventListener("volumechange", () => video.volume && !state.shown[0] && window.letsClip.applySound(video), { signal });
            video.addEventListener("play", () => (state.plays = true), { signal });
            video.addEventListener("pause", () => (state.plays &&= !!video.error), { signal });
            video.addEventListener("play", () => document.fullscreenElement && play(), { signal });
            const player = video.parentElement;
            let stalled = 0;
            const stall = () => dotnet.invokeMethodAsync("OnPlayerStalled").catch(() => {});
            video.addEventListener(
                "waiting",
                () => {
                    player.dataset.waiting = "";
                    clearTimeout(stalled);
                    stalled = setTimeout(stall, 2000);
                },
                { signal },
            );
            const ready = () => {
                delete player.dataset.waiting;
                clearTimeout(stalled);
            };
            for (const name of ["playing", "canplay", "pause", "emptied"]) video.addEventListener(name, ready, { signal });
            signal.addEventListener("abort", () => clearTimeout(stalled));
            kick();
        };

        const frozenOf = (video) => video.parentElement.querySelector(".player-frozen");
        const release = (video) => delete frozenOf(video).dataset.held;

        const hold = (video) => {
            if (video.readyState < 2) return;
            const canvas = frozenOf(video);
            const box = video.getBoundingClientRect();
            canvas.width = video.videoWidth;
            canvas.height = video.videoHeight;
            canvas.getContext("2d").drawImage(video, 0, 0);
            canvas.style.width = `${box.width}px`;
            canvas.style.height = `${box.height}px`;
            canvas.dataset.held = "";
        };

        const detach = (holdFrame) => {
            if (!state) return;
            state.rest?.();
            state.listening.abort();
            const { video } = state;
            left = { time: video.currentTime, duration: state.duration, playing: state.plays };
            delete video.parentElement.dataset.waiting;
            cropSizes.disconnect();
            if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
            else if (holdFrame) hold(video);
            video.controls = false;
            for (const media of [video, ...state.parts]) {
                media.pause();
                media.removeAttribute("src");
                media.load();
            }
            state.parts.forEach((part) => part.remove());
            state = null;
        };

        const handleOf = (edge) => state.timeline.querySelector(`[data-handle="${edge}"]`);
        const edges = ["start", "end", "gapStart", "gapEnd"];
        const readRange = () => Object.fromEntries(edges.map((edge) => [edge, parseFloat(handleOf(edge)?.dataset.time ?? 0)]));
        const hasGap = ({ gapStart, gapEnd }) => gapEnd > gapStart;
        const inGap = (range, time) => hasGap(range) && time >= range.gapStart && time < range.gapEnd;

        const floorIndex = (time) => {
            const { bounds } = state;
            let low = 0;
            let high = bounds.length - 1;
            while (low < high) {
                const middle = (low + high + 1) >> 1;
                if (bounds[middle] <= time + 1e-6) low = middle;
                else high = middle - 1;
            }
            return low;
        };

        const fit = (time, low, high) => {
            const clamped = Math.min(high, Math.max(low, time));
            const index = floorIndex(clamped);
            const near = [state.bounds[index], state.bounds[index + 1]]
                .filter((bound) => bound !== undefined && bound >= low - 1e-6 && bound <= high + 1e-6 && Math.abs(bound - clamped) <= step / 2)
                .sort((first, second) => Math.abs(first - clamped) - Math.abs(second - clamped))[0];
            return near ?? Math.round(clamped * 1000) / 1000;
        };

        const setEdge = (range, edge, time) => {
            if (duration() <= step) return;
            const gapped = hasGap(range);
            if (edge === "start") range.start = fit(time, 0, (gapped ? range.gapStart : range.end) - step);
            else if (edge === "end") range.end = fit(time, (gapped ? range.gapEnd : range.start) + step, duration());
            else if (edge === "gapStart") range.gapStart = fit(time, range.start + step, range.gapEnd - step);
            else range.gapEnd = fit(time, range.gapStart + step, range.end - step);
        };

        const snapped = (range) => {
            const moved = { ...range };
            for (const edge of hasGap(range) ? edges : ["start", "end"]) setEdge(moved, edge, range[edge]);
            return moved;
        };

        const showEdge = (range, edge) => {
            const first = edge === "start" || edge === "gapEnd";
            state.video.currentTime = first ? range[edge] + inside : Math.max(range.start, range[edge] - inside);
        };

        const paint = (range) => {
            const { start, end } = range;
            const selection = state.timeline.querySelector(".timeline-selection");
            selection.style.left = percent(start);
            selection.style.width = `calc(${percent(end)} - ${percent(start)})`;
            for (const edge of edges) {
                const handle = handleOf(edge);
                if (!handle) continue;
                handle.style.left = percent(range[edge]);
                handle.dataset.time = range[edge];
            }
            const gap = state.timeline.querySelector(".timeline-gap");
            if (gap) {
                gap.style.left = percent(range.gapStart);
                gap.style.width = `calc(${percent(range.gapEnd)} - ${percent(range.gapStart)})`;
            }
            showTimes({ start, end });
        };

        const showTimes = ({ start, end }) => {
            for (const [edge, time] of [["Start", start], ["End", end]]) {
                const field = document.querySelector(`.trim-field[data-edge="${edge}"]`);
                const input = field?.querySelector("input");
                if (!input || input === document.activeElement) continue;
                input.value = window.letsClip.lengthText(time, state.separator);
                field.dataset.seconds = String(window.letsClip.tenthsOf(time) / 10).replace(".", state.separator);
            }
        };

        const tell = (method, ...values) => {
            const live = state?.live;
            if (!live) return;
            if (live.busy) {
                live.next = [method, values];
                return;
            }
            live.busy = true;
            state.dotnet
                .invokeMethodAsync(method, ...values)
                .catch(() => {})
                .finally(() => {
                    live.busy = false;
                    const next = live.next;
                    live.next = null;
                    if (next && state?.live === live) tell(next[0], ...next[1]);
                });
        };

        const settle = (method, ...values) => {
            state.live.next = null;
            state.dotnet.invokeMethodAsync(method, ...values).catch(() => {});
        };

        const valuesOf = (range) => edges.map((edge) => range[edge]);
        const commit = (range) => settle("OnRange", ...valuesOf(range));

        const timeAt = (event) => {
            const box = state.timelineBox ?? state.timeline.getBoundingClientRect();
            return ((event.clientX - box.left) / box.width) * duration();
        };

        const seek = (time) => {
            state.stops = time <= readRange().end;
            state.video.currentTime = clamp(time);
        };

        const down = (event) => {
            if (!state || event.button !== 0) return;
            const handle = event.target instanceof Element ? event.target.closest("[data-handle]") : null;
            state.drag = handle ? handle.dataset.handle : "seek";
            state.timelineBox = state.timeline.getBoundingClientRect();
            state.range = readRange();
            state.moved = false;
            state.grip = handle ? timeAt(event) - state.range[state.drag] : 0;
            state.timeline.setPointerCapture(event.pointerId);
            event.preventDefault();
            if (!handle) seek(timeAt(event));
        };

        const apply = (time) => {
            if (state.drag === "seek") return seek(time);
            setEdge(state.range, state.drag, time);
            paint(state.range);
            showEdge(state.range, state.drag);
        };

        const move = (event) => {
            if (!state?.drag) return;
            if (!event.buttons) return up(event);
            state.moved = true;
            apply(timeAt(event) - state.grip);
            if (state.drag !== "seek") tell("OnRanging", ...valuesOf(state.range));
        };

        const up = (event) => {
            if (!state?.drag) return;
            if (state.moved) {
                if (event.type === "pointerup") apply(timeAt(event) - state.grip);
                if (state.drag !== "seek") {
                    const range = snapped(state.range);
                    paint(range);
                    commit(range);
                }
            }
            state.drag = null;
            state.timelineBox = null;
        };

        const play = () => {
            if (!state) return;
            const { video } = state;
            const { start, end } = readRange();
            const time = video.currentTime;
            const atEnd = Math.abs(time - end) < 0.05 || time >= duration() - 0.05;
            if (atEnd) video.currentTime = start + inside;
            state.stops = atEnd || time <= end;
            video.play().catch(() => {});
        };

        const pause = () => {
            if (!state) return;
            state.plays = false;
            state.video.pause();
        };

        const paintStrip = (canvas) => {
            if (!canvas.isConnected) return void stripSizes.unobserve(canvas);
            const { clientWidth: width, clientHeight: height } = canvas;
            const pad = parseFloat(getComputedStyle(canvas.parentElement).paddingLeft) || 0;
            canvas.width = Math.round(width * devicePixelRatio);
            canvas.height = Math.round(height * devicePixelRatio);
            const context = canvas.getContext("2d");
            context.imageSmoothingQuality = "high";
            for (const { image, cells, shown } of [canvas.under, canvas.strip].filter(Boolean)) {
                const cellWidth = image.naturalWidth / cells;
                const count = Math.max(1, Math.round(width / ((height * cellWidth) / image.naturalHeight)));
                context.globalAlpha = shown;
                for (let index = 0; index < count; index++) {
                    const centre = ((index + 0.5) * width) / count;
                    const share = Math.min(Math.max((centre - pad) / Math.max(1, width - 2 * pad), 0), 1);
                    const cell = Math.min(cells - 1, Math.max(0, Math.floor(share * cells)));
                    const left = Math.round((index * canvas.width) / count);
                    const right = Math.round(((index + 1) * canvas.width) / count);
                    context.drawImage(image, cell * cellWidth, 0, cellWidth, image.naturalHeight, left, 0, right - left, canvas.height);
                }
            }

            const wave = canvas.wave;
            if (!wave) return;
            context.globalAlpha = wave.shown;
            const band = Math.round(canvas.height * 0.55);
            const top = Math.round((canvas.height - band) / 2);
            const side = Math.round(pad * devicePixelRatio);
            const shade = context.createLinearGradient(0, top, 0, top + band);
            shade.addColorStop(0, "transparent");
            shade.addColorStop(0.5, getComputedStyle(canvas).getPropertyValue("--shade"));
            shade.addColorStop(1, "transparent");
            context.fillStyle = shade;
            context.fillRect(0, top, canvas.width, band);

            context.fillStyle = getComputedStyle(canvas).getPropertyValue("--mud-palette-text-secondary");
            const across = canvas.width - 2 * side;
            const middle = top + band / 2;
            drawWave(context, wave.levels, side, across, middle, band / 2);
        };
        const drawWave = (context, levels, side, across, middle, half) => {
            const leftOf = (share) => side + share * across;
            const points = [[leftOf(0), 0], ...levels.map((level, index) => [leftOf((index + 0.5) / levels.length), Math.max(level, 0.04) * half]), [leftOf(1), 0]];
            context.beginPath();
            context.moveTo(points[0][0], middle);
            for (const sign of [-1, 1]) {
                const path = sign < 0 ? points : [...points].reverse();
                for (let index = 1; index < path.length; index++) {
                    const [lastLeft, lastLevel] = path[index - 1];
                    const [left, level] = path[index];
                    context.quadraticCurveTo(lastLeft, middle + sign * lastLevel, (lastLeft + left) / 2, middle + sign * ((lastLevel + level) / 2));
                }
            }
            context.closePath();
            context.fill();
        };
        const stripSizes = new ResizeObserver((entries) => entries.forEach((entry) => paintStrip(entry.target)));

        const fadeLayer = (canvas, name, layer) => {
            canvas[name] = layer;
            const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
            const fade = still ? 0 : parseFloat(getComputedStyle(canvas).getPropertyValue("--fade-time"));
            const start = performance.now();
            const step = (now) => {
                if (canvas[name] !== layer) return;
                const done = fade > 0 ? Math.min(1, Math.max(0, now - start) / fade) : 1;
                layer.shown = 1 - (1 - done) ** 2;
                paintStrip(canvas);
                if (done < 1) requestAnimationFrame(step);
                else if (name === "strip") canvas.under = null;
            };
            step(start);
        };
        const showStrip = async (canvas, source, cells) => {
            canvas.wanted = source;
            const image = new Image();
            image.src = source ?? "";
            await image.decode().catch(() => {});
            if (canvas.wanted !== source || !image.naturalWidth) return;
            canvas.under = canvas.strip && { ...canvas.strip, shown: 1 };
            fadeLayer(canvas, "strip", { image, cells, shown: 0 });
            stripSizes.observe(canvas, { box: "device-pixel-content-box" });
        };

        const showWave = (canvas, levels) => {
            if (levels?.length && !canvas.wave) return fadeLayer(canvas, "wave", { levels, shown: 0 });
            canvas.wave = levels?.length ? { levels, shown: 1 } : null;
            paintStrip(canvas);
        };

        const place = (edge, time) => {
            if (!state) return;
            const range = readRange();
            setEdge(range, edge, time);
            paint(range);
            showEdge(range, edge);
            commit(range);

            const input = document.querySelector(`.trim-field[data-edge="${edge === "start" ? "Start" : "End"}"] input`);
            if (input) input.value = window.letsClip.lengthText(range[edge], state.separator);
        };

        const cutOut = () => {
            if (!state) return;
            const { start, end } = readRange();
            const length = Math.max(step, (end - start) / 5);
            const from = Math.min(end - step - length, Math.max(start + step, state.video.currentTime));
            const range = snapped({ start, end, gapStart: from, gapEnd: from + length });
            pause();
            commit(range);
        };

        const stepEdge = (edge, direction) => state && place(edge, readRange()[edge] + direction * step);

        const mark = (edge) => {
            if (!state) return;
            const { bounds, video } = state;
            const index = Math.min(floorIndex(video.currentTime), bounds.length - 2);
            const frame = edge === "start" ? bounds[index] : bounds[index + 1];
            place(edge, frame !== undefined && Math.abs(frame - video.currentTime) <= step / 2 ? frame : video.currentTime);
        };

        const setFrames = (frames) => {
            if (!state) return;
            state.bounds = boundsOf(frames, duration());
            if (state.drag) return;
            const kept = readRange();
            const range = snapped(kept);
            if (edges.every((edge) => range[edge] === kept[edge])) return;
            paint(range);
            commit(range);
        };

        const fullScreen = () => {
            if (!state) return;
            if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
            else state.video.requestFullscreen().catch(() => {});
        };

        const click = () => {
            if (!state) return;
            if (state.cropMoved) state.cropMoved = false;
            else if (!document.fullscreenElement) state.video.paused ? play() : pause();
        };

        document.addEventListener("fullscreenchange", () => {
            if (state) state.video.controls = document.fullscreenElement === state.video;
        });

        document.addEventListener("visibilitychange", () => document.hidden && pause());

        window.addEventListener("keydown", (event) => {
            if (event.key === "Escape" && document.fullscreenElement) document.exitFullscreen().catch(() => {});
        });

        const placeCrop = () => {
            if (!state) return;
            const { video } = state;
            const box = video.parentElement.querySelector(".crop-box");
            if (!box) return;
            const player = video.parentElement.getBoundingClientRect();
            const picture = video.getBoundingClientRect();
            box.style.left = `${picture.left - player.left}px`;
            box.style.top = `${picture.top - player.top}px`;
            box.style.width = `${picture.width}px`;
            box.style.height = `${picture.height}px`;
        };
        const cropSizes = new ResizeObserver(() => placeCrop());

        const cropDown = (event) => {
            if (state) state.cropMoved = false;
            const frame = event.target instanceof Element ? event.target.closest(".crop-frame") : null;
            if (!state || !frame || event.button !== 0) return;
            const box = frame.parentElement.getBoundingClientRect();
            const rim = -parseFloat(getComputedStyle(frame).marginTop) || 0;
            const drawn = frame.getBoundingClientRect();
            const start = new DOMRect(drawn.x + rim, drawn.y + rim, drawn.width - 2 * rim, drawn.height - 2 * rim);
            const grip = event.target.closest(".crop-grip")?.dataset.grip;
            const share = parseFloat(frame.dataset.smallest) || 0.1;
            const smallestWidth = Math.min(box.width, Math.max(box.width * share, 80));
            const smallestHeight = Math.min(box.height, Math.max(box.height * share, 80));
            const clamp = (value, low, high) => Math.min(high, Math.max(low, value));
            const snap = (value) => (value < 0.001 ? 0 : value > 0.999 ? 1 : value);
            const placed = (left, top, right, bottom) => {
                const crop = { left: snap((left - box.left) / box.width), top: snap((top - box.top) / box.height) };
                crop.width = snap((right - box.left) / box.width) - crop.left;
                crop.height = snap((bottom - box.top) / box.height) - crop.top;
                return crop;
            };
            const at = (clientX, clientY) => {
                const [across, down] = [clientX - event.clientX, clientY - event.clientY];
                if (!grip) {
                    const left = clamp(start.left + across, box.left, box.right - start.width);
                    const top = clamp(start.top + down, box.top, box.bottom - start.height);
                    return placed(left, top, left + start.width, top + start.height);
                }

                const moves = (side) => grip.includes(side);
                const left = moves("w") ? clamp(start.left + across, box.left, start.right - smallestWidth) : start.left;
                const right = moves("e") ? clamp(start.right + across, start.left + smallestWidth, box.right) : start.right;
                const top = moves("n") ? clamp(start.top + down, box.top, start.bottom - smallestHeight) : start.top;
                const bottom = moves("s") ? clamp(start.bottom + down, start.top + smallestHeight, box.bottom) : start.bottom;
                return placed(left, top, right, bottom);
            };
            const show = (crop) => {
                for (const side of ["left", "top", "width", "height"]) frame.style.setProperty(`--crop-${side}`, crop[side]);
                frame.toggleAttribute("data-whole", crop.width === 1 && crop.height === 1);
            };
            frame.setPointerCapture(event.pointerId);
            event.preventDefault();
            const dragged = new AbortController();
            const moved = (pointer) => state && (state.cropMoved ||= Math.hypot(pointer.clientX - event.clientX, pointer.clientY - event.clientY) > 3);
            let last = null;
            frame.addEventListener(
                "pointermove",
                (move) => {
                    if (!moved(move)) return;
                    last = at(move.clientX, move.clientY);
                    show(last);
                    tell("OnCropping", last.left, last.top, last.width, last.height);
                },
                { signal: dragged.signal }
            );
            const done = (pointer) => {
                dragged.abort();
                const crop = pointer.type === "pointerup" && moved(pointer) ? at(pointer.clientX, pointer.clientY) : last;
                if (!crop || !state) return;
                show(crop);
                settle("OnCrop", crop.left, crop.top, crop.width, crop.height);
            };
            frame.addEventListener("pointerup", done, { signal: dragged.signal, once: true });
            frame.addEventListener("pointercancel", done, { signal: dragged.signal, once: true });
        };

        return { attach, detach, balance, play, pause, place, cutOut, stepEdge, mark, setFrames, showStrip, showWave, fullScreen, placeCrop };
    })()
);
