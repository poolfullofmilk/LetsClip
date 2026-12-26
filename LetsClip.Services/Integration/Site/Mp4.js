const mp4 = (() => {
    const close = 0.001;

    const viewOf = (bytes) => new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    const typeAt = (bytes, at) => String.fromCharCode(...bytes.subarray(at, at + 4));

    const boxesIn = (bytes) => {
        const view = viewOf(bytes);
        const boxes = [];
        for (let at = 0, size; at + 8 <= bytes.length; at += size) {
            size = view.getUint32(at) || bytes.length - at;
            if (size < 8) throw new Error("A Broken Index");
            boxes.push({ type: typeAt(bytes, at + 4), whole: bytes.subarray(at, at + size), body: bytes.subarray(at + 8, at + size) });
        }
        return boxes;
    };
    const find = (bytes, ...path) => path.reduce((inside, type) => inside && boxesIn(inside).find((box) => box.type === type)?.body, bytes);

    const joined = (parts) => {
        const bytes = new Uint8Array(parts.reduce((sum, part) => sum + part.length, 0));
        let at = 0;
        for (const part of parts) {
            bytes.set(part, at);
            at += part.length;
        }
        return bytes;
    };
    const numbers = (...given) => {
        const values = given.flat(2);
        const bytes = new Uint8Array(values.length * 4);
        const view = viewOf(bytes);
        values.forEach((value, index) => view.setUint32(index * 4, value));
        return bytes;
    };
    const boxOf = (type, ...parts) => {
        const body = joined(parts);
        return joined([numbers(body.length + 8), Uint8Array.from(type, (letter) => letter.charCodeAt(0)), body]);
    };

    const wide = (bytes) => bytes[0] === 1;
    const scaleOf = (header) => viewOf(header).getUint32(wide(header) ? 20 : 12);
    const lasting = (box, place, duration) => {
        const whole = box.whole.slice();
        const view = viewOf(whole);
        if (wide(box.body)) view.setBigUint64(8 + place + 8, BigInt(duration));
        else view.setUint32(8 + place, duration);
        return whole;
    };

    const spread = (table, count) => {
        const values = new Array(count).fill(0);
        if (!table) return values;
        const view = viewOf(table);
        for (let at = 8, sample = 0; at < table.length && sample < count; at += 8) {
            const until = Math.min(count, sample + view.getUint32(at));
            values.fill(view.getInt32(at + 4), sample, until);
            sample = until;
        }
        return values;
    };

    const offsetsOf = (tables, sizes) => {
        const [near, far, groups] = ["stco", "co64", "stsc"].map((type) => find(tables, type));
        const chunks = viewOf(near ?? far);
        const view = viewOf(groups);
        const offsets = [];
        for (let chunk = 0, group = 8; chunk < chunks.getUint32(4) && offsets.length < sizes.length; chunk++) {
            if (group + 12 < groups.length && view.getUint32(group + 12) === chunk + 1) group += 12;
            let at = near ? chunks.getUint32(8 + chunk * 4) : Number(chunks.getBigUint64(8 + chunk * 8));
            for (let left = view.getUint32(group + 4); left > 0 && offsets.length < sizes.length; left--) {
                offsets.push(at);
                at += sizes[offsets.length - 1];
            }
        }
        return offsets;
    };

    const editOf = (list, movieScale) => {
        const edit = { delay: 0, from: 0 };
        if (!list) return edit;
        const view = viewOf(list);
        const size = wide(list) ? 20 : 12;
        for (let at = 8; at < list.length; at += size) {
            const [length, from] = wide(list) ? [Number(view.getBigUint64(at)), Number(view.getBigInt64(at + 8))] : [view.getUint32(at), view.getInt32(at + 4)];
            if (from >= 0) return { ...edit, from };
            edit.delay += length / movieScale;
        }
        return edit;
    };

    const trackOf = (whole, body, movieScale) => {
        const media = find(body, "mdia");
        const handler = find(media, "hdlr");
        const tables = find(media, "minf", "stbl");
        const scale = scaleOf(find(media, "mdhd"));
        const { delay, from } = editOf(find(body, "edts", "elst"), movieScale);
        const weights = viewOf(find(tables, "stsz"));
        const count = weights.getUint32(8);
        const sizes = Array.from({ length: count }, (_, sample) => weights.getUint32(4) || weights.getUint32(12 + sample * 4));
        const offsets = offsetsOf(tables, sizes);
        const lasts = spread(find(tables, "stts"), count);
        const late = spread(find(tables, "ctts"), count);
        const synced = find(tables, "stss");
        const keys = new Set(synced && Array.from({ length: viewOf(synced).getUint32(4) }, (_, key) => viewOf(synced).getUint32(8 + key * 4) - 1));
        let start = 0;
        const samples = sizes.map((size, sample) => {
            const read = { size, offset: offsets[sample], start, shown: start + late[sample], lasts: lasts[sample], key: !synced || keys.has(sample) };
            start += lasts[sample];
            return read;
        });
        const header = find(body, "tkhd");
        const sides = viewOf(header.subarray(-8));
        const description = find(tables, "stsd");
        return {
            whole,
            kind: typeAt(handler, 8),
            name: new TextDecoder().decode(handler.subarray(24)).replace(/\0+$/, ""),
            scale,
            delay,
            from,
            samples,
            description,
            width: sides.getUint32(0) >>> 16,
            height: sides.getUint32(4) >>> 16,
        };
    };

    const read = async (range) => {
        let bytes = await range(0, 1 << 18);
        for (let at = 0, size; ; at += size) {
            if (at + 8 > bytes.length) throw new Error("No Index");
            size = viewOf(bytes).getUint32(at);
            if (size < 8) throw new Error("No Index");
            if (typeAt(bytes, at + 4) !== "moov") continue;
            if (at + size > bytes.length) bytes = await range(0, at + size);
            const movie = bytes.subarray(at + 8, at + size);
            const scale = scaleOf(find(movie, "mvhd"));
            const tracks = boxesIn(movie)
                .filter(({ type }) => type === "trak")
                .map(({ whole, body }) => trackOf(whole, body, scale))
                .filter(({ kind, samples }) => (kind === "vide" || kind === "soun") && samples.length);
            const video = tracks.find(({ kind }) => kind === "vide");
            return { opening: boxesIn(bytes.subarray(0, at)).find(({ type }) => type === "ftyp").whole, movie, scale, tracks, video, sounds: tracks.filter((track) => track !== video) };
        }
    };

    const tickAt = ({ from, scale, delay }, time) => Math.round((time - delay) * scale) + from;
    const framesOf = ({ samples, from, scale, delay }) => samples.map(({ shown }) => (shown - from) / scale + delay).sort((first, second) => first - second);

    const pick = (track, start, end) => {
        const { kind, samples, scale } = track;
        const near = Math.round(scale * close);
        let from = tickAt(track, start);
        const until = tickAt(track, end);
        let first;
        let last;
        if (kind === "vide") {
            const shown = samples.reduce((best, { shown }, index) => (shown <= from + near && !(best >= 0 && samples[best].shown > shown) ? index : best), -1);
            if (shown >= 0 && Math.abs(samples[shown].shown - from) <= near) from = samples[shown].shown;
            first = Math.max(0, samples.slice(0, Math.max(0, shown) + 1).findLastIndex(({ key }) => key));
            last = samples.findLastIndex(({ shown }) => shown < until - near);
        } else {
            first = Math.max(0, samples.findLastIndex((sample) => sample.start <= from) - 1);
            last = samples.findLastIndex((sample) => sample.start < until);
        }
        const picked = samples.slice(first, last + 1);
        return { track, samples: picked, from: picked.length ? from - picked[0].start : 0 };
    };

    const entryOf = ({ description }) => {
        const [{ type, body }] = boxesIn(description.subarray(8));
        return { type, facts: body.slice(0, 78), boxes: boxesIn(body.subarray(78)) };
    };
    const setupOf = (track) => {
        const { type, boxes } = entryOf(track);
        const setup = boxes.find((box) => box.type === "avcC")?.body;
        return setup && { codec: `${type}.${[...setup.subarray(1, 4)].map((byte) => byte.toString(16).padStart(2, "0")).join("")}`, description: setup };
    };
    const describe = (track, setup, width, height) => {
        const { type, facts, boxes } = entryOf(track);
        viewOf(facts).setUint32(24, width * 65536 + height);
        const kept = boxes.filter((box) => box.type !== "btrt").map((box) => (box.type === "avcC" ? boxOf("avcC", setup) : box.whole));
        return joined([numbers(0, 1), boxOf(type, facts, ...kept)]);
    };

    const runs = (values) => {
        const found = [];
        for (const value of values) {
            if (found.length && found.at(-1)[1] === value) found.at(-1)[0]++;
            else found.push([1, value]);
        }
        return found;
    };

    const tablesOf = (samples, description, shift) => {
        const times = runs(samples.map(({ lasts }) => lasts));
        const late = runs(samples.map(({ start, shown }) => shown - start));
        const keys = samples.flatMap(({ key }, index) => (key ? index + 1 : []));
        return boxOf(
            "stbl",
            boxOf("stsd", description),
            boxOf("stts", numbers(0, times.length, times)),
            ...(late.length > 1 || late[0][1] ? [boxOf("ctts", numbers(1 << 24, late.length, late))] : []),
            ...(keys.length < samples.length ? [boxOf("stss", numbers(0, keys.length, keys))] : []),
            boxOf("stsc", numbers(0, 1, 1, 1, 1)),
            boxOf("stsz", numbers(0, 0, samples.length, samples.map(({ size }) => size))),
            boxOf("stco", numbers(0, samples.length, samples.map(({ offset }) => offset + shift)))
        );
    };

    const rebuilt = (bytes, changes) => boxesIn(bytes).flatMap((box) => changes[box.type]?.(box) ?? box.whole);

    const trackBox = (index, { track, samples, from, description, name, width, height }, seconds, shift) => {
        const { scale } = index;
        const empty = Math.round((Math.max(0, -from) / track.scale) * scale);
        const whole = Math.round(seconds * scale);
        const edits = [...(empty ? [[empty, -1, 1 << 16]] : []), [whole - empty, Math.max(0, from), 1 << 16]];
        const header = (box) => {
            const bytes = lasting(box, 20, whole);
            bytes[11] |= 1;
            if (width) viewOf(bytes).setUint32(bytes.length - 8, width << 16);
            if (height) viewOf(bytes).setUint32(bytes.length - 4, height << 16);
            return [bytes, boxOf("edts", boxOf("elst", numbers(0, edits.length, edits)))];
        };
        const called = (box) => (name === undefined ? box.whole : boxOf("hdlr", box.body.subarray(0, 24), new TextEncoder().encode(`${name}\0`)));
        const information = (box) => boxOf("minf", ...rebuilt(box.body, { stbl: () => tablesOf(samples, description ?? track.description, shift) }));
        const media = (box) => boxOf("mdia", ...rebuilt(box.body, { mdhd: (header) => lasting(header, 16, samples.reduce((sum, { lasts }) => sum + lasts, 0)), hdlr: called, minf: information }));
        return boxOf("trak", ...rebuilt(track.whole.subarray(8), { tkhd: header, edts: () => [], mdia: media }));
    };

    const headOf = (index, picks, seconds, bytes) => {
        if (bytes > 0xfff00000) throw new Error("Over 4 GB");
        const build = (shift) => {
            const tracks = picks.map((picked) => trackBox(index, picked, seconds, shift));
            const others = rebuilt(index.movie, { mvhd: (box) => lasting(box, 16, Math.round(seconds * index.scale)), trak: () => [], udta: (box) => [...tracks.splice(0), box.whole] });
            return joined([index.opening, boxOf("moov", ...others, ...tracks), numbers(bytes + 8), Uint8Array.from("mdat", (letter) => letter.charCodeAt(0))]);
        };
        return build(build(0).length);
    };

    const cut = (index, start, end) => {
        const picks = index.tracks.map((track) => pick(track, start, end)).filter(({ samples }) => samples.length);
        const [from, to] = picks.flatMap(({ samples }) => samples).reduce(([from, to], { offset, size }) => [Math.min(from, offset), Math.max(to, offset + size)], [Infinity, 0]);
        const moved = picks.map((picked) => ({ ...picked, samples: picked.samples.map((sample) => ({ ...sample, offset: sample.offset - from })) }));
        return { from, to, head: headOf(index, moved, end - start, to - from) };
    };

    return { read, framesOf, tickAt, pick, headOf, cut, setupOf, describe, joined };
})();
