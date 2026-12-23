import fs from "node:fs";
import { setTimeout as pause } from "node:timers/promises";

export { pause };

const keyCodes = { Backspace: 8, Tab: 9, Enter: 13, Escape: 27, End: 35, Home: 36, ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40, Delete: 46 };

export async function connect(port = 9588, address = "") {
    const targets = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
    const target = targets.find((each) => each.type === "page" && each.url.includes(address));
    const socket = new WebSocket(target.webSocketDebuggerUrl);
    await new Promise((resolve, reject) => ((socket.onopen = resolve), (socket.onerror = reject)));

    let last = 0;
    const waiting = new Map();
    const errors = [];
    socket.onmessage = ({ data }) => {
        const message = JSON.parse(data);
        waiting.get(message.id)?.(message);
        waiting.delete(message.id);
        const { method, params } = message;
        if (method === "Runtime.exceptionThrown") errors.push(params.exceptionDetails.exception?.description ?? params.exceptionDetails.text);
        if (method === "Runtime.consoleAPICalled" && params.type === "error") errors.push(params.args.map((each) => each.value ?? each.description).join(" "));
        if (method === "Log.entryAdded" && params.entry.level === "error") errors.push(`${params.entry.text} ${params.entry.url ?? ""}`);
    };
    const send = (method, params = {}) =>
        new Promise((resolve, reject) => {
            const id = ++last;
            waiting.set(id, ({ error, result }) => (error ? reject(new Error(`${method}: ${error.message}`)) : resolve(result)));
            socket.send(JSON.stringify({ id, method, params }));
        });
    await send("Runtime.enable");
    await send("Log.enable");

    const run = async (body) => {
        const answer = await send("Runtime.evaluate", { expression: `(async () => { ${body} })()`, awaitPromise: true, returnByValue: true });
        if (answer.exceptionDetails) throw new Error(answer.exceptionDetails.exception?.description ?? answer.exceptionDetails.text);
        return answer.result.value;
    };
    const until = async (condition, seconds = 8) => {
        for (const end = Date.now() + seconds * 1000; Date.now() < end; await pause(100)) if (await run(`return !!(${condition});`)) return true;
        throw new Error(`Never Came: ${condition}`);
    };
    const boxOf = async (element) => {
        const box = await run(`const found = ${element}; if (!found) return null; found.scrollIntoViewIfNeeded(); const { x, y, width, height } = found.getBoundingClientRect(); return { x, y, width, height };`);
        if (!box) throw new Error(`Not Found: ${element}`);
        return { ...box, centre: [box.x + box.width / 2, box.y + box.height / 2] };
    };

    const mouse = (type, x, y, button = "none") => send("Input.dispatchMouseEvent", { type, x, y, button, buttons: type === "mouseReleased" ? 0 : { none: 0, left: 1, right: 2 }[button], clickCount: type === "mouseMoved" ? 0 : 1 });
    const move = (x, y) => mouse("mouseMoved", x, y);
    const click = async (x, y, button = "left") => {
        await move(x, y);
        await mouse("mousePressed", x, y, button);
        await mouse("mouseReleased", x, y, button);
    };
    const drag = async (from, to, steps = 12) => {
        await move(...from);
        await mouse("mousePressed", ...from, "left");
        for (let step = 1; step <= steps; step++) {
            await mouse("mouseMoved", from[0] + ((to[0] - from[0]) * step) / steps, from[1] + ((to[1] - from[1]) * step) / steps, "left");
            await pause(16);
        }
        await mouse("mouseReleased", ...to, "left");
    };
    const press = async (element, button) => click(...(await boxOf(element)).centre, button);
    const hover = async (element) => {
        const [x, y] = (await boxOf(element)).centre;
        await move(x - 8, y);
        await move(x, y);
    };
    const key = async (name) => {
        const event = { key: name, code: name, windowsVirtualKeyCode: keyCodes[name] ?? 0, ...(name === "Enter" ? { text: "\r" } : {}) };
        await send("Input.dispatchKeyEvent", { type: "keyDown", ...event });
        await send("Input.dispatchKeyEvent", { type: "keyUp", ...event });
    };
    const type = async (element, text) => {
        await press(element);
        await run(`document.activeElement.select?.();`);
        await send("Input.insertText", { text });
    };

    const text = (element = "document.body") => run(`return (${element})?.innerText ?? null;`);
    const byText = (words, tags = "button, [role=button], .mud-menu-item, .mud-nav-link, .mud-tab, .mud-chip, .mud-list-item") =>
        `[...document.querySelectorAll(${JSON.stringify(tags)})].find((each) => each.innerText.trim() === ${JSON.stringify(words)})`;
    const byLabel = (label) => `[...document.querySelectorAll("[aria-label]")].filter((each) => each.ariaLabel === ${JSON.stringify(label)}).at(-1)`;
    const go = (address) => run(`Blazor.navigateTo(${JSON.stringify(address)});`);
    const size = async (width, height, { deviceScaleFactor = 1, mobile = false } = {}) => {
        await send("Emulation.setTouchEmulationEnabled", { enabled: mobile });
        if (!width) return send("Emulation.clearDeviceMetricsOverride");
        const fit = (zoom) => send("Emulation.setDeviceMetricsOverride", { width: Math.round(width * zoom), height: Math.round(height * zoom), deviceScaleFactor, mobile });
        await fit(1);
        await fit(width / (await run(`return innerWidth;`)));
    };
    const shot = async (file) => fs.writeFileSync(file, (await send("Page.captureScreenshot", { format: "png" })).data, "base64");

    return { send, run, until, boxOf, move, click, drag, press, hover, key, type, text, byText, byLabel, go, size, shot, errors, end: () => socket.close() };
}
