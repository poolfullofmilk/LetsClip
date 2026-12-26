const saver = (() => {
    const lasting = "public, max-age=31536000, immutable";
    const lightOver = 25e6;
    const blockBytes = 8e6;
    const copyBytes = 64e6;
    const hole = 65536;
    const rate = 48000;
    const packet = 1024;
    const soundBits = 192000;
    const cells = 40;
    const cellHeight = 144;

    const again = async (ask, signal) => {
        for (let wait = 1000; ; wait *= 2) {
            let answer = null;
            try {
                answer = await ask();
                if (answer.ok) return answer;
            } catch (error) {
                if (signal?.aborted || error.refused) throw error;
            }
            const { status } = answer ?? {};
            if (status === 401) expire();
            if (wait > 16000 || (answer && status < 500 && ![401, 408, 429].includes(status))) throw Object.assign(new Error(`Refused ${status}`), { status });
            await new Promise((done) => setTimeout(done, wait));
        }
    };

    const put = (url, headers, body, signal, method = "PUT") =>
        again(async () => {
            const key = await access();
            if (!key) throw Object.assign(new Error("Signed Out"), { refused: true });
            return fetch(url, { method, headers: { Authorization: `Bearer ${key}`, "x-ms-version": "__VERSION__", ...headers }, body, signal });
        }, signal);
    const putFile = (url, type, body, signal) => put(url, { "x-ms-blob-type": "BlockBlob", "x-ms-blob-cache-control": lasting, "Content-Type": type }, body, signal);

    const ask = (url, from, to, signal) => again(() => fetch(url, { headers: { Range: `bytes=${from}-${to - 1}` }, cache: "no-store", signal }), signal);
    const read = async (url, signal) => {
        const index = await mp4.read(async (from, to) => new Uint8Array(await (await ask(url, from, to, signal)).arrayBuffer()));
        return Object.assign(index, { url });
    };

    async function* streamed(url, from, to, signal) {
        for (let idle = 0; from < to; idle++) {
            if (idle > 5) throw new Error("Cut Short");
            const parts = (await ask(url, from, to, signal)).body.getReader();
            try {
                for (let part; !(part = await parts.read()).done; idle = 0) {
                    from += part.value.length;
                    yield part.value;
                }
            } catch (error) {
                if (signal?.aborted) throw error;
            }
        }
    }

    const endOf = ({ offset, size }) => offset + size;
    async function* samplesOf(url, samples, signal) {
        const ordered = [...samples].sort((first, second) => first.offset - second.offset);
        for (let next = 0; next < ordered.length; ) {
            let last = next;
            while (last + 1 < ordered.length && ordered[last + 1].offset - endOf(ordered[last]) < hole) last++;
            let at = ordered[next].offset;
            let held = new Uint8Array();
            for await (const part of streamed(url, at, endOf(ordered[last]), signal)) {
                held = mp4.joined([held, part]);
                for (; next <= last && endOf(ordered[next]) <= at + held.length; next++) yield [ordered[next], held.slice(ordered[next].offset - at, endOf(ordered[next]) - at)];
                const used = next > last ? held.length : Math.min(held.length, ordered[next].offset - at);
                held = held.subarray(used);
                at += used;
            }
        }
    }

    const sinkOf = (url, signal, told) => {
        const nameOf = (number) => btoa(String(number).padStart(6, "0"));
        const names = [];
        const running = new Set();
        let parts = [];
        let held = 0;
        const send = (bytes, body, headers = {}) => {
            names.push(nameOf(names.length + 1));
            const work = put(`${url}?comp=block&blockid=${encodeURIComponent(names.at(-1))}`, headers, body, signal).then(() => {
                running.delete(work);
                told(bytes);
            });
            work.catch(() => {});
            running.add(work);
        };
        const flush = () => {
            if (held) send(held, new Blob(parts));
            [parts, held] = [[], 0];
        };
        const room = async () => {
            while (running.size > 3) await Promise.race(running);
        };
        const sink = {
            size: 0,
            room,
            write(bytes) {
                parts.push(bytes);
                held += bytes.length;
                sink.size += bytes.length;
                if (held >= blockBytes) flush();
            },
            async copy(source, from, to) {
                sink.size = to - from;
                for (; from < to; from += copyBytes) {
                    const until = Math.min(to, from + copyBytes);
                    send(until - from, undefined, { "x-ms-copy-source": source, "x-ms-source-range": `bytes=${from}-${until - 1}` });
                    await room();
                }
            },
            async finish(head) {
                flush();
                await Promise.all([put(`${url}?comp=block&blockid=${encodeURIComponent(nameOf(0))}`, {}, head, signal), ...running]);
                const list = [nameOf(0), ...names].map((name) => `<Latest>${name}</Latest>`).join("");
                await put(`${url}?comp=blocklist`, { "x-ms-blob-content-type": "video/mp4", "x-ms-blob-cache-control": lasting }, `<?xml version="1.0" encoding="utf-8"?><BlockList>${list}</BlockList>`, signal);
                return sink.size + head.length;
            },
        };
        return sink;
    };

    const secondsOf = (parts) => parts.reduce((sum, [start, end]) => sum + end - start, 0);
    const even = (value) => Math.max(2, Math.floor(Number(value.toFixed(1)) / 2) * 2);
    const pixelsOf = (crop, width, height) => {
        const side = (whole, from, share) => {
            const size = Math.min(even(whole * share), even(whole));
            return [Math.min(Math.max(even(whole * (from + share)), size), even(whole)) - size, size];
        };
        const [x, across] = side(width, crop.left, crop.width);
        const [y, down] = side(height, crop.top, crop.height);
        return { x, y, width: across, height: down };
    };

    const joinedSound = (track, parts) => {
        const [[start, gapStart], after] = parts;
        const first = mp4.pick(track, start, gapStart);
        if (!after) return first;
        const until = mp4.tickAt(track, gapStart);
        const kept = first.samples.filter(({ start: tick, lasts }) => tick + lasts / 2 <= until);
        const past = kept.length ? kept.at(-1).start + kept.at(-1).lasts - until : 0;
        const [from, to] = [mp4.tickAt(track, after[0]) + past, mp4.tickAt(track, after[1])];
        return { ...first, samples: [...kept, ...track.samples.filter(({ start: tick, lasts }) => tick + lasts / 2 > from && tick < to)] };
    };

    const shownIn = (track, parts) => {
        const times = new Map();
        const samples = new Set();
        let base = 0;
        for (const [start, end] of parts) {
            const picked = mp4.pick(track, start, end);
            const entry = picked.samples[0].start + picked.from;
            const shown = picked.samples.map((sample) => sample.shown);
            const first = shown.filter((tick) => tick <= entry).reduce((best, tick) => Math.max(best, tick), -Infinity);
            const opening = first === -Infinity ? shown.reduce((best, tick) => Math.min(best, tick)) : first;
            for (const sample of picked.samples) {
                samples.add(sample);
                if (sample.shown >= opening) times.set(sample, sample.shown === opening ? base : base + sample.shown - entry);
            }
            base += Math.round((end - start) * track.scale);
        }
        return { samples, times, whole: base };
    };

    const everything = { left: 0, top: 0, width: 1, height: 1 };
    const boxOf = ({ width, height }, crop) => pixelsOf(crop ?? everything, width, height);
    const sizeOf = (samples) => samples.reduce((sum, { size }) => sum + size, 0);
    const recodes = ({ parts, crop }) => !!crop || parts.length > 1;

    const picturesIn = ({ video }, change) => {
        if (!recodes(change)) return sizeOf(mp4.pick(video, ...change.parts[0]).samples);
        const box = boxOf(video, change.crop);
        return (sizeOf([...shownIn(video, change.parts).times.keys()]) * box.width * box.height) / (video.width * video.height);
    };
    const weigh = (index, change) => {
        const { parts, sound } = change;
        const heard = sound ? (sound.length && (soundBits / 8) * secondsOf(parts)) : index.sounds.reduce((sum, track) => sum + sizeOf(joinedSound(track, parts).samples), 0);
        return Math.round(heard + (index.video ? picturesIn(index, change) : 0));
    };

    const encoderFor = async (width, height, frames, bits) => {
        const blocks = Math.ceil(width / 16) * Math.ceil(height / 16);
        const level = blocks <= 8704 && blocks * frames <= 522240 ? "2a" : blocks * frames <= 983040 ? "33" : "34";
        for (const profile of ["6400", "4d00", "42e0"]) {
            const wanted = { codec: `avc1.${profile}${level}`, width, height, bitrate: Math.round(bits), framerate: Math.round(frames), avc: { format: "avc" } };
            const answer = await VideoEncoder.isConfigSupported(wanted).catch(() => null);
            if (answer?.supported) return wanted;
        }
        throw new Error("No Encoder");
    };

    const croppedFrame = async (frame, box, timestamp, way) => {
        if (!way.canvas)
            try {
                const bytes = new Uint8Array(frame.allocationSize({ rect: box }));
                const layout = await frame.copyTo(bytes, { rect: box });
                return new VideoFrame(bytes, { format: frame.format, codedWidth: box.width, codedHeight: box.height, layout, timestamp, colorSpace: frame.colorSpace });
            } catch {
                way.canvas = true;
            }
        const canvas = new OffscreenCanvas(box.width, box.height);
        canvas.getContext("2d").drawImage(frame, -box.x, -box.y);
        return new VideoFrame(canvas, { timestamp });
    };

    const recoderOf = async (index, change, sink, before, way) => {
        const { video: track } = index;
        const { samples: needed, times, whole } = shownIn(track, change.parts);
        const box = boxOf(track, change.crop);
        const smaller = box.width < track.width || box.height < track.height;
        const seconds = whole / track.scale;
        const micro = (tick) => Math.round((tick / track.scale) * 1e6);
        const outs = new Map([...times].map(([sample, out]) => [micro(sample.shown), out]));
        const ticks = new Map([...times.values()].map((out) => [micro(out), out]));
        const settings = await encoderFor(box.width, box.height, times.size / seconds, (picturesIn(index, change) * 8) / seconds);
        const samples = [];
        let setup = null;
        let failed = null;
        let busy = 0;
        let nextKey = 0;
        let tail = Promise.resolve();
        let wake = () => {};
        const fail = (error) => {
            failed ??= error;
            wake();
        };
        const encoder = new VideoEncoder({
            output: (chunk, { decoderConfig: { description } = {} } = {}) => {
                if (description) setup = new Uint8Array(ArrayBuffer.isView(description) ? description.buffer.slice(description.byteOffset, description.byteOffset + description.byteLength) : description);
                const bytes = new Uint8Array(chunk.byteLength);
                chunk.copyTo(bytes);
                const shown = ticks.get(chunk.timestamp);
                before(shown / track.scale);
                samples.push({ size: bytes.length, offset: sink.size, shown, key: chunk.type === "key" });
                sink.write(bytes);
            },
            error: fail,
        });
        const decoder = new VideoDecoder({
            output: (frame) => {
                const out = outs.get(frame.timestamp);
                if (out === undefined || failed) return frame.close();
                busy++;
                tail = tail
                    .then(async () => {
                        const made = smaller ? await croppedFrame(frame, box, micro(out), way) : new VideoFrame(frame, { timestamp: micro(out) });
                        const keyFrame = out >= nextKey;
                        if (keyFrame) nextKey = out + track.scale;
                        encoder.encode(made, { keyFrame });
                        made.close();
                    })
                    .catch(fail)
                    .finally(() => {
                        frame.close();
                        busy--;
                        wake();
                    });
            },
            error: fail,
        });
        encoder.ondequeue = decoder.ondequeue = () => wake();
        encoder.configure(settings);
        decoder.configure(mp4.setupOf(track));
        return {
            needed,
            async push(sample, bytes) {
                decoder.decode(new EncodedVideoChunk({ type: sample.key ? "key" : "delta", timestamp: micro(sample.shown), data: bytes }));
                while (!failed && decoder.decodeQueueSize + encoder.encodeQueueSize + busy > 12)
                    await new Promise((done) => {
                        wake = done;
                        setTimeout(done, 250);
                    });
                if (failed) throw failed;
            },
            async finish() {
                await decoder.flush();
                await tail;
                await encoder.flush();
                if (failed) throw failed;
                const starts = samples.map(({ shown }) => shown).sort((first, second) => first - second);
                samples.forEach((sample, index) => Object.assign(sample, { start: starts[index], lasts: (starts[index + 1] ?? whole) - starts[index] }));
                return { track, samples, from: 0, description: mp4.describe(track, setup, box.width, box.height), width: box.width, height: box.height };
            },
            end() {
                for (const coder of [decoder, encoder]) if (coder.state !== "closed") coder.close();
            },
        };
    };

    const soundFile = (index, { track, samples, from }, seconds, bytesOf) => {
        let size = 0;
        const placed = samples.map((sample) => ({ ...sample, offset: (size += sample.size) - sample.size }));
        return mp4.joined([mp4.headOf(index, [{ track, samples: placed, from }], seconds, size), ...samples.map(bytesOf)]);
    };
    const heardOf = (index, track, samples, bytesOf) => {
        const seconds = samples.reduce((sum, { lasts }) => sum + lasts, 0) / track.scale;
        return new OfflineAudioContext(2, 1, rate).decodeAudioData(soundFile(index, { track, samples, from: 0 }, seconds, bytesOf).buffer);
    };
    const bytesIn = async (index, signal) => {
        const past = index.sounds.reduce((most, { samples }) => Math.max(most, endOf(samples.at(-1))), 0);
        const buffer = await (index.buffer ??= ask(index.url, 0, past, signal).then((answer) => answer.arrayBuffer()));
        return ({ bytes, offset, size }) => bytes ?? new Uint8Array(buffer, offset, size);
    };
    const lengthOf = ({ samples, scale }) => (samples.at(-1).start + samples.at(-1).lasts) / scale;
    const playable = async (index) => {
        const bytesOf = await bytesIn(index);
        return index.sounds.map((track) => {
            const seconds = lengthOf(track);
            return URL.createObjectURL(new Blob([soundFile(index, mp4.pick(track, 0, seconds), seconds, bytesOf)], { type: "audio/mp4" }));
        });
    };
    const heardIn = ({ sounds }) => {
        const heard = sounds.filter((track) => sizeOf(track.samples) >= 750 * lengthOf(track));
        return (heard.length ? heard : sounds).map(({ name }) => name);
    };

    const soundEncoder = (track) => {
        const samples = [];
        let failed = null;
        let fed = 0;
        const encoder = new AudioEncoder({
            output: (chunk) => {
                const bytes = new Uint8Array(chunk.byteLength);
                chunk.copyTo(bytes);
                const lasts = Math.round((packet * track.scale) / rate);
                samples.push({ bytes, size: bytes.length, lasts, start: samples.length * lasts, shown: samples.length * lasts, key: true });
            },
            error: (error) => (failed ??= error),
        });
        encoder.configure({ codec: "mp4a.40.2", sampleRate: rate, numberOfChannels: 2, bitrate: soundBits });
        return {
            feed(channels) {
                const frames = channels[0].length;
                const data = new Float32Array(frames * 2);
                channels.forEach((channel, index) => data.set(channel, index * frames));
                const sound = new AudioData({ format: "f32-planar", sampleRate: rate, numberOfFrames: frames, numberOfChannels: 2, timestamp: Math.round((fed / rate) * 1e6), data });
                encoder.encode(sound);
                sound.close();
                fed += frames;
            },
            async finish() {
                await encoder.flush();
                encoder.close();
                if (failed) throw failed;
                return samples;
            },
        };
    };

    const loudest = (channel) => channel.reduce((best, level, index) => (Math.abs(level) > Math.abs(channel[best]) ? index : best), 0);
    const soft = (level) => (Math.abs(level) <= 0.9 ? level : Math.sign(level) * (0.9 + 0.08 * Math.tanh((Math.abs(level) - 0.9) / 0.08)));

    const mixOf = async (index, parts, sound, signal) => {
        const [track] = index.sounds;
        const bytesOf = await bytesIn(index, signal);
        if (sound.length === 1 && sound[0][1] === 1) {
            const alone = joinedSound(index.sounds.find(({ name }) => name === sound[0][0]), parts);
            let past = 0;
            const placed = (sample) => {
                const start = past;
                past += sample.lasts;
                return { ...sample, bytes: bytesOf(sample), start, shown: start };
            };
            return { ...alone, samples: alone.samples.map(placed) };
        }

        const click = new Float32Array(rate);
        click[rate / 2] = 0.9;
        const trial = soundEncoder(track);
        trial.feed([click, click]);
        const late = loudest((await heardOf(index, track, await trial.finish(), bytesOf)).getChannelData(0)) - rate / 2;

        const encoder = soundEncoder(track);
        for (const [start, end] of parts)
            for (let at = start; at < end; at += 30) {
                const until = Math.min(end, at + 30);
                const context = new OfflineAudioContext(2, Math.max(1, Math.round(until * rate) - Math.round(at * rate)), rate);
                for (const [name, gain] of sound) {
                    const part = index.sounds.find((each) => each.name === name) ?? track;
                    const { samples } = mp4.pick(part, Math.max(0, at - 0.07), until + 0.1);
                    const source = new AudioBufferSourceNode(context, { buffer: await heardOf(index, part, samples, bytesOf) });
                    source.connect(new GainNode(context, { gain })).connect(context.destination);
                    source.start(0, Math.max(0, mp4.tickAt(part, at) - samples[0].start) / part.scale);
                }
                const heard = await context.startRendering();
                encoder.feed([0, 1].map((channel) => heard.getChannelData(channel).map(soft)));
                if (signal?.aborted) throw signal.reason;
            }
        return { track, samples: await encoder.finish(), from: Math.round((late * track.scale) / rate), name: sound.map(([name]) => name).join(", ") };
    };

    const rewrite = async (index, target, change, mix, way, signal, told) => {
        const { parts, sound } = change;
        if (!recodes(change) && !sound)
            try {
                const sink = sinkOf(target, signal, told);
                const { from, to, head } = mp4.cut(index, ...parts[0]);
                await sink.copy(index.url, from, to);
                return await sink.finish(head);
            } catch (error) {
                if (!(error.status < 500)) throw error;
            }

        const sink = sinkOf(target, signal, told);
        let woven = 0;
        const weave = (time) => {
            for (; mix && woven < mix.samples.length && mix.samples[woven].start / mix.track.scale <= time; woven++) {
                const sample = mix.samples[woven];
                sample.offset = sink.size;
                sink.write(sample.bytes);
            }
        };
        const recoder = index.video && recodes(change) ? await recoderOf(index, change, sink, weave, way) : null;
        try {
            const passed = new Map();
            const picks = [...(index.video && !recoder ? [mp4.pick(index.video, ...parts[0])] : []), ...(sound ? [] : index.sounds).map((track) => joinedSound(track, parts))].map((picked) => {
                const samples = picked.samples.map((sample) => ({ ...sample }));
                picked.samples.forEach((sample, place) => passed.set(sample, { sample: samples[place], time: picked.track === index.video ? (sample.start - picked.samples[0].start - picked.from) / picked.track.scale : null }));
                return { ...picked, samples };
            });
            for await (const [sample, bytes] of samplesOf(index.url, [...passed.keys(), ...(recoder?.needed ?? [])], signal)) {
                const kept = passed.get(sample);
                if (kept) {
                    if (kept.time !== null) weave(kept.time);
                    kept.sample.offset = sink.size;
                    sink.write(bytes);
                } else await recoder.push(sample, bytes);
                await sink.room();
            }
            if (recoder) picks.unshift(await recoder.finish());
            weave(Infinity);
            if (mix) picks.push(mix);
            return await sink.finish(mp4.headOf(index, picks, secondsOf(parts), sink.size));
        } finally {
            recoder?.end();
        }
    };

    const drawFrames = async ({ video, url }, samples, draw, signal) => {
        const micro = ({ shown }) => Math.round((shown / video.scale) * 1e6);
        const known = new Map(samples.map((sample) => [micro(sample), sample]));
        let failed = null;
        const decoder = new VideoDecoder({
            output: (frame) => {
                draw(frame, known.get(frame.timestamp));
                frame.close();
            },
            error: (error) => (failed ??= error),
        });
        decoder.configure(mp4.setupOf(video));
        for await (const [sample, data] of samplesOf(url, samples, signal)) {
            if (failed) throw failed;
            decoder.decode(new EncodedVideoChunk({ type: sample.key ? "key" : "delta", timestamp: micro(sample), data }));
        }
        await decoder.flush();
        decoder.close();
    };
    const pictureOf = (canvas) => canvas.convertToBlob({ type: "image/jpeg", quality: 0.85 });

    const frameAt = async (index, time, crop, signal) => {
        const box = boxOf(index.video, crop);
        const share = Math.min(1, 1280 / box.width);
        const canvas = new OffscreenCanvas(Math.round(box.width * share), Math.round(box.height * share));
        const pen = canvas.getContext("2d");
        const { samples } = mp4.pick(index.video, time, time + 0.002);
        const wanted = samples.reduce((best, sample) => (sample.shown > best.shown ? sample : best));
        await drawFrames(index, samples, (frame, sample) => sample === wanted && pen.drawImage(frame, box.x, box.y, box.width, box.height, 0, 0, canvas.width, canvas.height), signal);
        return canvas;
    };
    const sourceOf = (parts, time) => {
        for (const [start, end] of parts) {
            if (time < end - start) return start + time;
            time -= end - start;
        }
        return parts.at(-1)[1];
    };

    const stripOf = async (index, seconds, signal) => {
        const { video } = index;
        const cellWidth = even((cellHeight * video.width) / video.height);
        const canvas = new OffscreenCanvas(cellWidth * cells, cellHeight);
        const pen = canvas.getContext("2d");
        const keys = video.samples.filter(({ key }) => key);
        const places = new Map();
        for (let cell = 0; cell < cells; cell++) {
            const tick = mp4.tickAt(video, ((cell + 0.5) * seconds) / cells);
            const near = keys.reduce((best, sample) => (Math.abs(sample.shown - tick) < Math.abs(best.shown - tick) ? sample : best));
            places.set(near, [...(places.get(near) ?? []), cell]);
        }
        await drawFrames(index, [...places.keys()], (frame, sample) => places.get(sample)?.forEach((cell) => pen.drawImage(frame, cell * cellWidth, 0, cellWidth, cellHeight)), signal);
        return canvas;
    };

    const waveOf = (levels, length, parts) => {
        const seconds = secondsOf(parts);
        const kept = levels.map((_, column) => levels[Math.min(levels.length - 1, Math.floor((sourceOf(parts, ((column + 0.5) * seconds) / levels.length) / length) * levels.length))]);
        const lift = 1 - Math.max(...kept);
        return kept.map((level) => (level ? Number((level + lift).toFixed(3)) : 0));
    };

    const looksLike = (first, second) => {
        const pixels = [first, second].map((picture) => {
            const small = new OffscreenCanvas(32, 18).getContext("2d", { willReadFrequently: true });
            small.imageSmoothingQuality = "high";
            small.drawImage(picture, 0, 0, 32, 18);
            return small.getImageData(0, 0, 32, 18).data;
        });
        return pixels[0].reduce((sum, value, index) => sum + Math.abs(value - pixels[1][index]), 0) / pixels[0].length < 8;
    };

    const encoded = (details) => new TextEncoder().encode(JSON.stringify(details)).toBase64();

    const pageAt = async (link) => {
        const answer = await again(() => fetch(link, { cache: "no-store" }));
        return { text: await answer.text(), version: answer.headers.get("x-ms-meta-version") ?? "0" };
    };
    const writePage = (link, { text, version }, details, signal) => put(link, { "x-ms-blob-type": "BlockBlob", "x-ms-blob-cache-control": "no-cache", "Content-Type": "text/html; charset=utf-8", "x-ms-meta-version": version, ...(details && { "x-ms-meta-details": details }) }, text, signal);
    const changedPage = ({ text, version }, card, facts) => {
        const html = new DOMParser().parseFromString(text, "text/html");
        const say = (name, value) => html.querySelector(name)?.setAttribute("content", value);
        html.title = card.title;
        say("meta[property='og:title']", card.title);
        say("meta[name=clip]", card.details);
        for (const [property, value] of Object.entries(facts ?? {})) say(`meta[property='og:${property}']`, value);
        return { text: `<!doctype html>\n${html.documentElement.outerHTML}`, version };
    };

    const save = async (card, change, told, signal) => {
        const { parts, crop, sound } = change;
        const link = `${container}/${random(12)}`;
        const seconds = secondsOf(parts);
        const pictured = Math.max(seconds / 2, seconds - 2);
        const [whole, light, known] = await Promise.all([read(card.video, signal), card.preview === card.video ? null : read(card.preview, signal), card.sounds]);
        const single = known ?? (await read(`${card.link}.parts.mp4`, signal).catch((error) => (error.status === 404 ? null : Promise.reject(error))));
        const mix = sound?.length ? await mixOf(sound[0][0] ? single : (light ?? whole), parts, sound, signal) : null;
        const uncropped = { ...change, crop: null };
        const total = [whole, light && weigh(whole, change) > lightOver ? light : null].reduce((sum, index) => sum + (index ? weigh(index, change) : 0), single && !sound ? weigh(single, uncropped) : 0);
        let sent = 0;
        const step = (bytes) => told(Math.min(0.99, (sent += bytes) / total));

        const make = async (way) => {
            const bytes = await rewrite(whole, `${link}.mp4`, change, mix, way, signal, step);
            const isLight = light && bytes > lightOver;
            if (isLight) await rewrite(light, `${link}.small.mp4`, change, mix, way, signal, step);
            const video = `${link}${isLight ? ".small" : ""}.mp4`;
            const made = await read(video, signal);
            return { bytes, video, made, poster: await frameAt(made, pictured, null, signal).catch(() => null) };
        };
        const before = recodes(change) ? await frameAt(light ?? whole, sourceOf(parts, pictured), crop, signal) : null;
        const isRight = ({ poster }) => !before || (poster && looksLike(before, poster));
        const way = { canvas: false };
        let result = await make(way);
        if (!isRight(result) && !way.canvas) result = await make({ canvas: true });
        if (!isRight(result)) throw new Error("Not The Same Picture");

        const { bytes, video, made, poster } = result;
        const { width, height } = boxOf(whole.video, crop);
        if (single && !sound) await rewrite(single, `${link}.parts.mp4`, uncropped, null, way, signal, step);
        const strip = await stripOf(made, seconds, signal).catch(() => null);
        const kept = (suffix) => fetch(card.link + suffix, { signal }).then((answer) => (answer.ok ? answer : null), () => null);
        const [wave, icon] = await Promise.all([kept(".sound.txt"), kept(".icon.png")]);
        const levels = wave && (await wave.text()).trim().split(" ").map(Number);
        await Promise.all([
            poster ? putFile(`${link}.jpg`, "image/jpeg", await pictureOf(poster), signal) : kept(".jpg").then(async (still) => still && putFile(`${link}.jpg`, "image/jpeg", await still.blob(), signal)),
            strip && putFile(`${link}.strip40.jpg`, "image/jpeg", await pictureOf(strip), signal),
            levels && !sound && putFile(`${link}.sound.txt`, "text/plain", waveOf(levels, card.length, parts).join(" "), signal),
            icon && putFile(`${link}.icon.png`, "image/png", await icon.blob(), signal),
        ]);

        const old = await pageAt(card.link);
        const facts = decoded(card.details);
        const details = encoded({ ...facts, Details: { ...facts.Details, Duration: Number(seconds.toFixed(3)), FileSize: bytes, FileWriteTimeUtc: new Date().toISOString(), Width: width, Height: height, Cut: true } });
        const next = Object.assign(cardOf(link.slice(container.length + 1), details), { icon: icon ? `${link}.icon.png` : card.icon, preview: video });
        const page = changedPage({ ...old, text: old.text.replaceAll(card.link, link) }, next, { video, "video:secure_url": video, "video:width": width, "video:height": height });
        await writePage(link, page, details, signal);
        await writePage(card.link, page, null);
        return {
            card: next,
            async undo() {
                await writePage(card.link, old, card.details);
                await writePage(link, old, null);
            },
        };
    };

    const titled = (card, title) => {
        const facts = decoded(card.details);
        const details = encoded({ ...facts, Details: { ...facts.Details, Title: title } });
        return Object.assign(cardOf(card.name, details), { icon: card.icon });
    };
    const rename = async (next) => writePage(next.link, changedPage(await pageAt(next.link), next), next.details);

    const remove = async (card) => {
        const old = await pageAt(card.link);
        await put(card.link, {}, null, undefined, "DELETE").catch((error) => {
            if (error.status !== 404) throw error;
        });
        return () => writePage(card.link, old, card.details);
    };

    return { read, weigh, save, titled, rename, remove, boxOf, playable, heardIn, secondsOf, everything };
})();
