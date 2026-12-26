import { execFile, spawn } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { promisify } from "node:util";
import { connect, pause } from "./cdp.mjs";

const [target, only] = process.argv.slice(2);
const ffmpeg = join(import.meta.dirname, "../LetsClip.Desktop/FFmpeg/ffmpeg.exe");
const scratch = mkdtempSync(join(tmpdir(), "letsclip-edit-"));
const rate = 48000;
const length = 30;
const names = ["Game", "Microphone"];
const kinds = {
    cut: { parts: [[2.35, 17.9]] },
    part: { parts: [[1, 5.02], [9.5, 20]] },
    crop: { parts: [[0, 12]], crop: { left: 0.25, top: 0.1, width: 0.5, height: 0.6 } },
    muted: { parts: [[3, 25]], sound: [1, 0] },
    levels: { sound: [0.8, 0.5] },
    silent: { sound: [0, 0] },
    all: { parts: [[2, 10], [14.3, 28]], crop: { left: 0, top: 0, width: 0.6, height: 1 }, sound: [1, 0.3] },
};

const run = (...parameters) => promisify(execFile)(ffmpeg, ["-hide_banner", "-y", ...parameters], { encoding: "buffer", maxBuffer: Infinity, windowsHide: true });

const noise = (loudness, pulse) => {
    let seed = 12345 + pulse * 100;
    let low = 0;
    return Float32Array.from({ length: length * rate }, (_, at) => {
        seed = (seed * 1103515245 + 12345) & 0x7fffffff;
        low += 0.35 * (seed / 0x3fffffff - 1 - low);
        return low * loudness * (0.35 + 0.65 * Math.abs(Math.sin((at / rate) * pulse)));
    });
};

const make = async (folder) => {
    const parts = [noise(0.5, 1.3), noise(0.4, 2.1)];
    const tracks = { mix: parts[0].map((value, at) => value + parts[1][at]), game: parts[0], microphone: parts[1] };
    const sounds = Object.entries(tracks).flatMap(([name, samples]) => {
        writeFileSync(join(scratch, name), Buffer.from(samples.buffer));
        return ["-f", "f32le", "-ar", String(rate), "-ac", "1", "-i", join(scratch, name)];
    });
    const pattern = ["-f", "lavfi", "-i", `testsrc2=size=1920x1080:rate=60:duration=${length},noise=alls=6:allf=t`];
    const picture = ["-c:v", "libx264", "-preset", "ultrafast", "-b:v", "24M", "-g", "60", "-bf", "0", "-pix_fmt", "yuv420p", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"];
    const labels = ["Game and Microphone", ...names].flatMap((name, track) => [`-metadata:s:a:${track}`, `handler_name=${name}`]);
    const file = join(folder, "Noise 2026-12-01 12-00-00.mp4");
    await run(...pattern, ...sounds, "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:a", ...picture, "-c:a", "aac", "-ac", "2", "-b:a", "192k", ...labels, "-movflags", "+faststart", file);
    console.log(file);
};

const soundOf = async (file, track) => {
    const { stdout } = await run("-v", "error", "-i", file, "-map", `0:a:${track}`, "-ac", "1", "-ar", String(rate), "-f", "f32le", "-");
    return new Float32Array(Uint8Array.from(stdout).buffer);
};

const offsetOf = (made, wanted, at) => {
    let best = { offset: 0, likeness: -1, loudness: 0 };
    for (let offset = -1500; offset <= 1500; offset++) {
        let [together, first, second] = [0, 0, 0];
        for (let index = 0; index < 9600; index += 3) {
            const [here, there] = [made[at + index + offset] ?? 0, wanted[at + index] ?? 0];
            together += here * there;
            first += here * here;
            second += there * there;
        }
        const likeness = together / Math.sqrt(first * second || 1);
        if (likeness > best.likeness) best = { offset, likeness, loudness: Math.sqrt(first / (second || 1)) };
    }
    return best;
};

const compare = async (kind, source, parts, { parts: ranges = [[0, length]], crop, sound = [1, 1] }) => {
    const file = join(scratch, `${kind}.mp4`);
    const select = ranges.map(([from, to]) => `gt(t\\,${from - 1 / 60 + 0.0005})*lt(t\\,${to - 0.0005})`).join("+");
    const cropped = crop ? `,crop=${crop.width * 1920}:${crop.height * 1080}:${crop.left * 1920}:${crop.top * 1080}` : "";
    const { stderr } = await run("-i", file, "-i", source, "-an", "-filter_complex", `[0:v]setpts=N/60/TB[made];[1:v]select='${select}',setpts=N/60/TB${cropped}[wanted];[made][wanted]psnr`, "-f", "null", "-");
    const worst = Number(/PSNR.*min:(\S+)/.exec(stderr)[1].replace("inf", "Infinity"));
    const isPicture = crop || ranges[1] ? worst > 35 : worst === Infinity;
    if (!sound.some(Boolean)) return { worst, isRight: isPicture, heard: "silent" };

    const wanted = Float32Array.from(ranges.flatMap(([from, to]) => Array.from({ length: Math.round((to - from) * rate) }, (_, at) => parts.reduce((sum, part, index) => sum + sound[index] * (part[Math.round(from * rate) + at] ?? 0), 0))));
    const made = await soundOf(file, 0);
    const first = ranges[0][1] - ranges[0][0];
    const places = [0.3, first / 2, first - 0.5, first + 0.3, wanted.length / rate - 0.6].filter((time) => time < wanted.length / rate - 0.4);
    const heard = places.map((time) => offsetOf(made, wanted, Math.round(time * rate)));
    const isHeard = heard.every(({ offset, likeness, loudness }) => Math.abs(offset) <= (ranges[1] ? 530 : 48) && likeness > 0.95 && Math.abs(loudness - 1) < 0.05);
    return {
        worst,
        isRight: isHeard && Math.abs(made.length - wanted.length) <= 2048 && isPicture,
        heard: heard.map(({ offset, likeness, loudness }) => `${(offset / 48).toFixed(2)} ms ${likeness.toFixed(3)} x${loudness.toFixed(2)}`).join(", "),
    };
};

const check = async (link) => {
    const edge = spawn("C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", ["--headless=new", "--guest", "--disable-sync", "--no-first-run", "--mute-audio", "--remote-debugging-port=9414", `--user-data-dir=${join(scratch, "edge")}`, "about:blank"], { windowsHide: true });
    try {
        let page = null;
        for (let tries = 0; !page; tries++) {
            page = await connect(9414).catch(async (error) => {
                if (tries > 40) throw error;
                await pause(500);
            });
        }
        const source = join(scratch, "source.mp4");
        writeFileSync(source, Buffer.from(await (await fetch(`${link}.mp4`)).arrayBuffer()));
        const parts = await Promise.all([1, 2].map((track) => soundOf(source, track)));
        await page.send("Page.navigate", { url: link.replace(/[^/]+$/, "card.json") });
        await pause(500);
        await page.run(`localStorage.setItem("letsclip-gallery", JSON.stringify({ access: "access-1", refresh: "refresh-1", until: Date.now() + 3600000 })); return "";`);
        await page.send("Page.navigate", { url: `${link}#edit` });
        await page.until(`document.querySelectorAll(".audio .volume").length === 2`, 20);
        for (const kind of only?.split(",") ?? Object.keys(kinds)) {
            const { parts: ranges = [[0, length]], crop = null, sound = [1, 1] } = kinds[kind];
            const change = { parts: ranges, crop, sound: sound.every((level) => level === 1) ? null : names.map((name, index) => [name, sound[index]]).filter(([, level]) => level) };
            const began = Date.now();
            const made = await page.run(`const { card, undo } = await saver.save(cardAt(here()), ${JSON.stringify(change)}, () => {}, new AbortController().signal); window.undo = undo; return card.link;`);
            const took = Date.now() - began;
            writeFileSync(join(scratch, `${kind}.mp4`), Buffer.from(await (await fetch(`${made}.mp4`)).arrayBuffer()));
            const isLeft = !(await fetch(link)).headers.get("x-ms-meta-details");
            await page.run(`await window.undo(); return "";`);
            const isBack = !!(await fetch(link)).headers.get("x-ms-meta-details") && !(await fetch(made)).headers.get("x-ms-meta-details");
            const { worst, isRight, heard } = await compare(kind, source, parts, kinds[kind]);
            const passes = isRight && isLeft && isBack;
            if (!passes) process.exitCode = 1;
            console.log(passes ? "PASS" : "FAIL", kind.padEnd(7), `${took} ms, picture at worst ${worst} dB, sound ${heard}${isLeft ? "" : ", the old page keeps its details"}${isBack ? "" : ", Undo failed"}`);
        }
        page.end();
    } finally {
        edge.kill();
        await pause(1000);
    }
};

try {
    await (target.startsWith("http://127.0.0.1") ? check(target) : make(target));
} finally {
    rmSync(scratch, { recursive: true, force: true, maxRetries: 5, retryDelay: 500 });
}
