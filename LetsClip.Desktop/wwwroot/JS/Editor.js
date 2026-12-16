// The Editor's Player, Timeline And Crop Join The Page's Calls
Object.assign(
    window.letsClip,
    (() => {
        // The Shortest Selection, Matching TrimRange.Step
        const step = 0.1;

        // A Shown Edge Sits Half A Millisecond Inside Its Frame
        const inside = 0.0005;
        let state = null;

        // Where It Was Let Go, A Reload Goes On There
        let left = null;

        // The Editor Attaches Only A Clip Longer Than Zero
        const duration = () => state.duration;
        const clamp = (time) => Math.min(duration(), Math.max(0, time));
        // Whole Screen Pixels Of The Timeline, Edges Meet Exactly
        const percent = (time) => `round(${Math.min(100, Math.max(0, (time / duration()) * 100))}%, var(--device-pixel))`;

        // The Playhead Follows Each Frame, Blazor Hears Ten A Second
        const loop = () => {
            if (!state) return;
            state.frame = 0;
            const { video, playhead, dotnet } = state;
            const range = readRange();
            if (state.stops && !video.paused && video.currentTime >= range.end) {
                video.pause();
                video.currentTime = Math.max(0, range.end - inside);
            }
            if (!video.paused && inGap(range, video.currentTime)) video.currentTime = range.gapEnd + inside;
            const time = video.currentTime;
            // Glides Between Pixels While Playing, Rests On A Whole One
            const place = `${(time / duration()) * 100}cqw`;
            playhead.style.translate = video.paused ? `round(${place}, var(--device-pixel))` : place;
            const now = performance.now();
            if (video.paused !== state.paused || (time !== state.sent && now - state.reported > 100)) {
                state.reported = now;
                state.sent = time;
                state.paused = video.paused;
                dotnet.invokeMethodAsync("OnPlayerTime", time, video.paused).catch(() => {});
            }
            // A Paused, Drawn Video Stops The Loop, Saving CPU
            if (!video.paused || time !== state.sent) state.frame = requestAnimationFrame(loop);
        };

        // Play, Pause And Every Seek Start The Loop Again
        const wakers = ["play", "pause", "seeking", "seeked"];
        const kick = () => {
            if (state && !state.frame) state.frame = requestAnimationFrame(loop);
        };

        // Frame Starts, Then The Clip's End
        const boundsOf = (frames, length) => [...new Set(frames.map((time) => Math.max(0, time)).filter((time) => time < length)), length].sort((first, second) => first - second);

        // Opening Plays, A Cut Or Restore Waits, Reloads Go On
        const attach = (video, source, playhead, timeline, dotnet, length, start, end, gapStart, gapEnd, volume, muted, separator, frames, opening, waits) => {
            detach();
            const kept = opening ? null : left;
            left = null;
            // Detach Removed The Source Behind Blazor's Back
            if (video.getAttribute("src") !== source) video.setAttribute("src", source);
            const bounds = boundsOf(frames, length);
            // One Signal Takes Every Listener Off On Detach
            const listening = new AbortController();
            const { signal } = listening;
            state = { video, playhead, timeline, dotnet, separator, bounds, listening, duration: length, reported: 0, sent: -1, paused: true, stops: false, frame: 0, plays: opening || (!waits && kept?.playing), drag: null, timelineBox: null, live: { busy: false, next: null } };
            // Points Saved Before Snapping Move Onto Their Frames
            const saved = { start, end, gapStart, gapEnd };
            const range = snapped(saved);
            paint(range);
            if (edges.some((edge) => range[edge] !== saved[edge])) commit(range);
            // Read Before The Seek, Which Hides Data Already There
            const hadData = video.readyState >= 2;
            // Another Length Is Another Cut, Shown From Its Start
            video.currentTime = kept && Math.abs(kept.duration - length) <= step / 2 ? kept.time : range.start + inside;
            setVolume(volume, muted);
            const failed = () => {
                release(video);
                dotnet.invokeMethodAsync("OnPlayerError").catch(() => {});
            };
            const loaded = () => {
                dotnet.invokeMethodAsync("OnPlayerReady").catch(() => {});
                if (state.plays) play();
                // The Held Frame Lets Go Once The Right One Shows
                if (video.seeking) video.addEventListener("seeked", () => release(video), { signal, once: true });
                else release(video);
            };
            video.addEventListener("error", failed, { signal });
            video.addEventListener("loadeddata", loaded, { signal, once: true });
            if (hadData || video.readyState >= 2) loaded();
            if (video.error) failed();
            // The Crop Covers The Picture, So The Player Hears Clicks
            video.parentElement.addEventListener("click", click, { signal });
            video.parentElement.addEventListener("dblclick", fullScreen, { signal });
            // The Crop Follows The Picture, Dragged To Move Or Size
            video.parentElement.addEventListener("pointerdown", cropDown, { signal });
            cropSizes.observe(video);
            // A Wider Player Moves The Picture Without Resizing It
            cropSizes.observe(video.parentElement);
            timeline.addEventListener("pointerdown", down, { signal });
            timeline.addEventListener("pointermove", move, { signal });
            timeline.addEventListener("pointerup", up, { signal });
            timeline.addEventListener("pointercancel", up, { signal });
            for (const name of wakers) video.addEventListener(name, kick, { signal });
            // An Error Pauses Too, Its Reload Still Plays On
            video.addEventListener("play", () => (state.plays = true), { signal });
            video.addEventListener("pause", () => (state.plays &&= !!video.error), { signal });
            // The Browser's Own Play Starts Over At The End Too
            video.addEventListener("play", () => document.fullscreenElement && play(), { signal });
            // Waiting On Data Shows The Spinner, The Controls Stay Usable
            const player = video.parentElement;
            // Two Seconds Waiting Asks For A Copy Fetched Side By Side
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

        // The Frame On Screen Stays While The File Changes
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

        // Playback Stops And Releases The File When The Editor Closes
        const detach = (holdFrame) => {
            if (!state) return;
            cancelAnimationFrame(state.frame);
            state.listening.abort();
            const { video } = state;
            left = { time: video.currentTime, duration: state.duration, playing: state.plays };
            delete video.parentElement.dataset.waiting;
            cropSizes.disconnect();
            // A Frame Held In Full Screen Takes The Monitor's Size
            if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
            else if (holdFrame) hold(video);
            // Full Screen's Controls Leave With The Clip
            video.controls = false;
            video.pause();
            video.removeAttribute("src");
            video.load();
            state = null;
        };

        // The Kept Range Lives In The Handles, Millisecond Exact
        const handleOf = (edge) => state.timeline.querySelector(`[data-handle="${edge}"]`);
        const edges = ["start", "end", "gapStart", "gapEnd"];
        // A Part Cut Out Has Handles Too, Zeros Mean None
        const readRange = () => Object.fromEntries(edges.map((edge) => [edge, parseFloat(handleOf(edge)?.dataset.time ?? 0)]));
        const hasGap = ({ gapStart, gapEnd }) => gapEnd > gapStart;
        const inGap = (range, time) => hasGap(range) && time >= range.gapStart && time < range.gapEnd;

        // The Last Frame Edge At Or Before A Time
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

        // Nearest Frame Edge Within Half A Step, Else The Time
        const fit = (time, low, high) => {
            const clamped = Math.min(high, Math.max(low, time));
            const index = floorIndex(clamped);
            const near = [state.bounds[index], state.bounds[index + 1]]
                .filter((bound) => bound !== undefined && bound >= low - 1e-6 && bound <= high + 1e-6 && Math.abs(bound - clamped) <= step / 2)
                .sort((first, second) => Math.abs(first - clamped) - Math.abs(second - clamped))[0];
            return near ?? Math.round(clamped * 1000) / 1000;
        };

        // A Point Stays Inside, A Frame From The Other
        const setEdge = (range, edge, time) => {
            // Too Short To Trim, The Whole Clip Stays
            if (duration() <= step) return;
            const gapped = hasGap(range);
            if (edge === "start") range.start = fit(time, 0, (gapped ? range.gapStart : range.end) - step);
            else if (edge === "end") range.end = fit(time, (gapped ? range.gapEnd : range.start) + step, duration());
            else if (edge === "gapStart") range.gapStart = fit(time, range.start + step, range.gapEnd - step);
            else range.gapEnd = fit(time, range.gapStart + step, range.end - step);
        };

        // Every Point Moved Onto Its Frame
        const snapped = (range) => {
            const moved = { ...range };
            for (const edge of hasGap(range) ? edges : ["start", "end"]) setEdge(moved, edge, range[edge]);
            return moved;
        };

        // A Kept Part's First Frame, Or The Last One Kept
        const showEdge = (range, edge) => {
            const first = edge === "start" || edge === "gapEnd";
            state.video.currentTime = first ? range[edge] + inside : Math.max(range.start, range[edge] - inside);
        };

        // A Drag Paints The Handles, Blazor Hears Once It Settles
        const paint = (range) => {
            const { start, end } = range;
            const selection = state.timeline.querySelector(".timeline-selection");
            selection.style.left = percent(start);
            selection.style.width = `calc(${percent(end)} - ${percent(start)})`;
            // The Handles Stay The One Truth Between Inputs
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

        // Float Noise Absorbed, Then Halves Go Up Like Formatter
        const tenthsOf = (seconds) => Math.round(Number((Math.max(0, seconds) * 10).toFixed(6)));

        // Written Like Formatter.FormatDuration, 1m30,5s
        const formatTime = (seconds) => {
            const tenths = tenthsOf(seconds);
            const hours = Math.floor(tenths / 36000);
            const minutes = Math.floor(tenths / 600) % 60;
            const rest = (tenths % 600) / 10;
            const text = (hours ? `${hours}h` : "") + (minutes ? `${minutes}m` : "");
            return rest > 0 || !text ? `${text}${String(rest).replace(".", state.separator)}s` : text;
        };

        // Start And End Follow A Drag, Blazor Writes The Rest
        const showTimes = ({ start, end }) => {
            for (const [edge, time] of [["Start", start], ["End", end]]) {
                const field = document.querySelector(`.trim-field[data-edge="${edge}"]`);
                const input = field?.querySelector("input");
                if (!input || input === document.activeElement) continue;
                input.value = formatTime(time);
                field.dataset.seconds = String(tenthsOf(time) / 10).replace(".", state.separator);
            }
        };

        // Blazor Hears A Drag Live, One Call At A Time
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

        // A Settled Value Drops The Live One Still Waiting
        const settle = (method, ...values) => {
            state.live.next = null;
            state.dotnet.invokeMethodAsync(method, ...values).catch(() => {});
        };

        const valuesOf = (range) => edges.map((edge) => range[edge]);
        const commit = (range) => settle("OnRange", ...valuesOf(range));

        // Unclamped, So A Handle Grabbed Anywhere Reaches Both Ends
        const timeAt = (event) => {
            const box = state.timelineBox ?? state.timeline.getBoundingClientRect();
            return ((event.clientX - box.left) / box.width) * duration();
        };

        // A Seek Past The Stop Plays On From There
        const seek = (time) => {
            if (time > readRange().end) state.stops = false;
            state.video.currentTime = clamp(time);
        };

        // A Handle Drags From Where It Was Grabbed, Else Seeks
        const down = (event) => {
            if (!state || event.button !== 0) return;
            const handle = event.target instanceof Element ? event.target.closest("[data-handle]") : null;
            state.drag = handle ? handle.dataset.handle : "seek";
            // Measured Once A Drag, Never Again Per Move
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

        // Pointer Moves Already Arrive Once Per Frame
        const move = (event) => {
            if (!state?.drag) return;
            state.moved = true;
            apply(timeAt(event) - state.grip);
            if (state.drag !== "seek") tell("OnRanging", ...valuesOf(state.range));
        };

        const up = (event) => {
            if (!state?.drag) return;
            if (state.moved) {
                // A Cancelled Pointer Has No Place, The Last Move Stands
                if (event.type === "pointerup") apply(timeAt(event) - state.grip);
                // Frames Listed Mid Drag Take Every Point, Not Only This One
                if (state.drag !== "seek") {
                    const range = snapped(state.range);
                    paint(range);
                    commit(range);
                }
            }
            state.drag = null;
            state.timelineBox = null;
        };

        // From The Playhead, Stopping At The End Point Before It
        const play = () => {
            if (!state) return;
            const { video } = state;
            const { start, end } = readRange();
            const time = video.currentTime;
            // Resting On Either End Starts Over From Cut Start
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

        // Whole Frames Across The Strip, Each The Moment Under It
        const paintStrip = (canvas) => {
            // A Closed Editor's Strip Reports Its Removal, Then Is Let Go
            if (!canvas.isConnected) return void stripSizes.unobserve(canvas);
            const { clientWidth: width, clientHeight: height } = canvas;
            const pad = parseFloat(getComputedStyle(canvas.parentElement).paddingLeft) || 0;
            canvas.width = Math.round(width * devicePixelRatio);
            canvas.height = Math.round(height * devicePixelRatio);
            const context = canvas.getContext("2d");
            context.imageSmoothingQuality = "high";
            // The Last Pictures Stay Under The New Ones Fading In
            for (const { image, cells, shown } of [canvas.under, canvas.strip].filter(Boolean)) {
                const cellWidth = image.naturalWidth / cells;
                // Each Tile Is A Moment Of The Whole Timeline
                const count = Math.max(1, Math.round(width / ((height * cellWidth) / image.naturalHeight)));
                context.globalAlpha = shown;
                for (let index = 0; index < count; index++) {
                    // Times Run Over The Track, Between The Handles
                    const centre = ((index + 0.5) * width) / count;
                    const share = Math.min(Math.max((centre - pad) / Math.max(1, width - 2 * pad), 0), 1);
                    const cell = Math.min(cells - 1, Math.max(0, Math.floor(share * cells)));
                    const left = Math.round((index * canvas.width) / count);
                    const right = Math.round(((index + 1) * canvas.width) / count);
                    context.drawImage(image, cell * cellWidth, 0, cellWidth, image.naturalHeight, left, 0, right - left, canvas.height);
                }
            }

            // The Sound Across The Strip's Middle, Timed Between The Handles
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

            // One Soft White Outline, Mirrored Around The Middle
            context.fillStyle = getComputedStyle(canvas).getPropertyValue("--mud-palette-text-secondary");
            const across = canvas.width - 2 * side;
            const middle = top + band / 2;
            drawWave(context, wave.levels, side, across, middle, band / 2);
        };
        // The Columns As One Rounded, Curved Shape
        const drawWave = (context, levels, side, across, middle, half) => {
            const leftOf = (share) => side + share * across;
            // Ends Taper To The Middle, Never A Hard Edge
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

        // A Layer Fades In Like The Crossfades, Never Pops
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
            };
            step(start);
        };
        const showStrip = async (canvas, source, cells) => {
            canvas.wanted = source;
            const image = new Image();
            image.src = source ?? "";
            await image.decode().catch(() => {});
            // A Newer Strip Wins, An Unreadable One Changes Nothing
            if (canvas.wanted !== source || !image.naturalWidth) return;
            canvas.under = canvas.strip && { ...canvas.strip, shown: 1 };
            fadeLayer(canvas, "strip", { image, cells, shown: 0 });
            // Device Pixels, So A Monitor's Scale Change Repaints Too
            stripSizes.observe(canvas, { box: "device-pixel-content-box" });
        };

        // A Swapped Clip's Sound Changes With Its Page
        const showWave = (canvas, levels) => {
            if (levels?.length && !canvas.wave) return fadeLayer(canvas, "wave", { levels, shown: 0 });
            canvas.wave = levels?.length ? { levels, shown: 1 } : null;
            paintStrip(canvas);
        };

        // A Typed Or Marked Point Moves Like A Drag
        const place = (edge, time) => {
            if (!state) return;
            const range = readRange();
            setEdge(range, edge, time);
            paint(range);
            showEdge(range, edge);
            commit(range);

            // The Typed Field Shows Where It Landed, Focus Kept
            const input = document.querySelector(`.trim-field[data-edge="${edge === "start" ? "Start" : "End"}"] input`);
            if (input) input.value = formatTime(range[edge]);
        };

        // A Fifth From The Playhead, Both Sides Kept
        const cutOut = () => {
            if (!state) return;
            const { start, end } = readRange();
            const length = Math.max(step, (end - start) / 5);
            const from = Math.min(end - step - length, Math.max(start + step, state.video.currentTime));
            const range = snapped({ start, end, gapStart: from, gapEnd: from + length });
            pause();
            commit(range);
        };

        // A Field's Arrows Step Its Point A Tenth, Onto A Frame Near There
        const stepEdge = (edge, direction) => state && place(edge, readRange()[edge] + direction * step);

        // The Frame On Screen Starts The Clip Or Ends It
        const mark = (edge) => {
            if (!state) return;
            const { bounds, video } = state;
            const index = Math.min(floorIndex(video.currentTime), bounds.length - 2);
            const frame = edge === "start" ? bounds[index] : bounds[index + 1];
            place(edge, frame !== undefined && Math.abs(frame - video.currentTime) <= step / 2 ? frame : video.currentTime);
        };

        // A Long Clip's Frames Arrive Late, Points Move Onto Them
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

        const setVolume = (volume, muted) => {
            if (!state) return;
            state.video.volume = volume;
            state.video.muted = muted;
        };

        // Full Screen Shows The Clip With The Browser's Controls
        const fullScreen = () => {
            if (!state) return;
            if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
            else state.video.requestFullscreen().catch(() => {});
        };

        // A Click Plays Or Pauses, Not The One Ending A Crop Drag
        const click = () => {
            if (!state) return;
            if (state.cropMoved) state.cropMoved = false;
            else if (!document.fullscreenElement) state.video.paused ? play() : pause();
        };

        document.addEventListener("fullscreenchange", () => {
            if (state) state.video.controls = document.fullscreenElement === state.video;
        });

        // Closed To The Tray, The Player Stops
        document.addEventListener("visibilitychange", () => document.hidden && pause());

        // Escape Leaves Full Screen, Browser Keys Are Off
        window.addEventListener("keydown", (event) => {
            if (event.key === "Escape" && document.fullscreenElement) document.exitFullscreen().catch(() => {});
        });

        // The Crop Box Lies Exactly Over The Picture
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

        // Dragged To Move, Grips Size It, Blazor Hears It Live
        const cropDown = (event) => {
            if (state) state.cropMoved = false;
            const frame = event.target instanceof Element ? event.target.closest(".crop-frame") : null;
            if (!state || !frame || event.button !== 0) return;
            const box = frame.parentElement.getBoundingClientRect();
            // The Frame Reaches A Pixel Past The Crop, Its Margin
            const rim = -parseFloat(getComputedStyle(frame).marginTop) || 0;
            const drawn = frame.getBoundingClientRect();
            const start = new DOMRect(drawn.x + rim, drawn.y + rim, drawn.width - 2 * rim, drawn.height - 2 * rim);
            const grip = event.target.closest(".crop-grip")?.dataset.grip;
            // A Share Of Each Side, Room For Every Grip
            const share = parseFloat(frame.dataset.smallest) || 0.1;
            const smallestWidth = Math.min(box.width, Math.max(box.width * share, 80));
            const smallestHeight = Math.min(box.height, Math.max(box.height * share, 80));
            const clamp = (value, low, high) => Math.min(high, Math.max(low, value));
            // Shares Of The Picture, Its Own Edges Exact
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

                // Only The Grip's Own Sides Follow, The Others Stay Put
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
            // A Few Pixels Of Wobble Still Count As A Click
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
            // A Cancelled Pointer Has No Place, The Last Move Stands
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

        return { attach, detach, play, pause, place, cutOut, stepEdge, mark, setFrames, showStrip, showWave, setVolume, fullScreen, placeCrop };
    })()
);
