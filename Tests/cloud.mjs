import { createHash } from "node:crypto";
import { createServer } from "node:http";
import { setTimeout as pause } from "node:timers/promises";

const port = Number(process.argv[2] ?? 9400);
const blobs = new Map();
const blocks = new Map();
const guilds = new Map();
const channels = [["2001", "general", 0], ["2002", "clips", 0], ["2003", "Lounge", 2], ["2004", "news", 5]].map(([id, name, type]) => ({ id, name, type }));
let messages = [];
const challenges = new Map();
let issued = 1;
let rules = [];
let denied = false;
let expired = false;
let seen = [];

const note = (line) => {
    seen.push(line);
    console.log(new Date().toISOString().slice(11, 23), line);
};
const bodyOf = async (request) => Buffer.concat(await Array.fromAsync(request));
const escape = (text) => text.replace(/&/g, "&amp;").replace(/</g, "&lt;");
const json = (response, value, status = 200) => response.writeHead(status, { "Content-Type": "application/json" }).end(JSON.stringify(value));
const end = (response, status) => response.writeHead(status).end();

const ruleFor = ({ method, url }) => {
    const rule = rules.find((each) => (each.times ?? 1) > 0 && (each.method ?? method) === method && new RegExp(each.match ?? "").test(url));
    if (rule) rule.times = (rule.times ?? 1) - 1;
    return rule;
};

const controls = {
    "/_rules": async (request) => void (rules = JSON.parse((await bodyOf(request)).toString() || "[]")),
    "/_set": (_, query) => void ([denied, expired] = [query.get("denied") === "1", query.get("expired") === "1"]),
    "/_drop": (_, query) => [...blobs.keys()].filter((name) => new RegExp(query.get("match")).test(name)).map((name) => blobs.delete(name) && name),
    "/_state": () => [...blobs].map(([name, { data, type }]) => [name, data.length, type]),
    "/_sounds": () => [...guilds].flatMap(([guild, { held }]) => held.map((each) => ({ guild, ...each }))),
    "/_messages": () => messages.splice(0),
    "/_seen": () => seen.splice(0),
};
const shown = ({ sound, ...told }) => told;
const maySee = (guild) => guild && (BigInt(guild.permissions) & 1024n) !== 0n;

function authorize(response, query) {
    if (query.get("scope") === "bot") {
        const guild = query.get("guild_id") ?? "1001";
        guilds.set(guild, { held: guilds.get(guild)?.held ?? [], permissions: query.get("permissions") });
        return response.writeHead(200, { "Content-Type": "text/html" }).end("<script>close()</script>Added");
    }

    const code = `code-${++issued}`;
    challenges.set(code, query.get("code_challenge"));
    const back = new URLSearchParams({ state: query.get("state"), ...(denied ? { error: "access_denied" } : { code }) });
    const mark = query.get("response_mode") === "fragment" ? "#" : "?";
    response.writeHead(302, { Location: query.get("redirect_uri") + mark + back }).end();
}

async function token(request, response) {
    const form = new URLSearchParams((await bodyOf(request)).toString());
    const proof = createHash("sha256").update(form.get("code_verifier") ?? "").digest("base64url");
    const isProven = form.get("grant_type") !== "authorization_code" || challenges.get(form.get("code")) === proof;
    if (denied || !isProven) return json(response, { error: "invalid_grant", error_codes: [70008] }, 400);

    issued++;
    const person = Buffer.from(JSON.stringify({ name: "Test User" })).toString("base64url");
    json(response, { access_token: `access-${issued}`, refresh_token: `refresh-${issued}`, id_token: `e30.${person}.c2ln`, expires_in: 3600 });
}

function list(response) {
    const entries = [...blobs].sort().map(([name, { data, written, metadata }]) => {
        const facts = Object.entries(metadata).map(([key, value]) => `<${key}>${escape(value)}</${key}>`);
        return `<Blob><Name>${escape(name)}</Name><Properties><Last-Modified>${written}</Last-Modified><Content-Length>${data.length}</Content-Length></Properties><Metadata>${facts.join("")}</Metadata></Blob>`;
    });
    response.writeHead(200, { "Content-Type": "application/xml" });
    response.end(`<?xml version="1.0" encoding="utf-8"?><EnumerationResults><Blobs>${entries.join("")}</Blobs><NextMarker /></EnumerationResults>`);
}

async function put(request, response, name, rule, query) {
    const parts = [];
    let received = 0;
    for await (const part of request) {
        parts.push(part);
        received += part.length;
        if (rule?.after && received >= rule.after) return request.socket.destroy();
    }

    const { headers } = request;
    let data = Buffer.concat(parts);
    if (query.get("comp") === "block") {
        const source = headers["x-ms-copy-source"];
        const [from, to] = (headers["x-ms-source-range"] ?? "").slice(6).split("-").map(Number);
        if (source) data = blobs.get(decodeURIComponent(new URL(source).pathname.replace(/^\/clips\//, ""))).data.subarray(from, to + 1);
        blocks.set(`${name} ${query.get("blockid")}`, data);
        return end(response, 201);
    }

    const isList = query.get("comp") === "blocklist";
    if (isList) data = Buffer.concat([...data.toString().matchAll(/<Latest>(.*?)<\/Latest>/g)].map(([, id]) => blocks.get(`${name} ${id}`)));
    else if (headers["x-ms-blob-type"] !== "BlockBlob") return end(response, 400);
    blobs.set(name, {
        data,
        written: new Date().toUTCString(),
        tag: `"${++issued}"`,
        type: headers[isList ? "x-ms-blob-content-type" : "content-type"],
        encoding: headers["content-encoding"],
        cache: headers["x-ms-blob-cache-control"],
        metadata: Object.fromEntries(Object.entries(headers).filter(([key]) => key.startsWith("x-ms-meta-")).map(([key, value]) => [key.slice(10), value])),
    });
    if (rule?.storedThenDrop) return request.socket.destroy();
    end(response, 201);
}

async function get(request, response, name, rule) {
    const blob = blobs.get(name);
    if (!blob) return end(response, 404);
    const shared = {
        ETag: blob.tag,
        "Last-Modified": blob.written,
        ...(blob.cache && { "Cache-Control": blob.cache }),
        ...Object.fromEntries(Object.entries(blob.metadata).map(([key, value]) => [`x-ms-meta-${key}`, value])),
    };
    const total = blob.data.length;
    const range = /^bytes=(\d+)-(\d*)$/.exec(request.headers.range ?? "");
    if (!range && request.headers["if-none-match"] === blob.tag) return response.writeHead(304, shared).end();

    const first = Number(range?.[1] ?? 0);
    const past = range?.[2] ? Math.min(total, Number(range[2]) + 1) : total;
    if (range && first >= total) return response.writeHead(416, { "Content-Range": `bytes */${total}` }).end();
    response.writeHead(range ? 206 : 200, {
        ...shared,
        "Accept-Ranges": "bytes",
        "Content-Type": blob.type,
        "Content-Length": past - first,
        ...(blob.encoding && { "Content-Encoding": blob.encoding }),
        ...(range && { "Content-Range": `bytes ${first}-${past - 1}/${total}` }),
    });
    if (request.method === "HEAD") return response.end();
    if (rule?.after) return response.write(blob.data.subarray(first, first + rule.after), () => request.socket.destroy());

    const step = rule?.rate ? Math.ceil(rule.rate / 20) : total;
    for (let sent = first; sent < past && !response.destroyed; sent += step) {
        response.write(blob.data.subarray(sent, Math.min(past, sent + step)));
        if (rule?.rate) await pause(50);
    }
    response.end();
}

async function sounds(request, response, guild, id) {
    const held = guilds.get(guild)?.held;
    if (!held) return json(response, { message: "Missing Access", code: 50001 }, 403);
    if (request.method === "GET") return json(response, { items: held.map(shown) });
    if (request.method === "DELETE") {
        const at = held.findIndex((each) => each.sound_id === id);
        if (at < 0) return json(response, { message: "Unknown Sound", code: 10097 }, 404);
        held.splice(at, 1);
        return end(response, 204);
    }

    const { name, sound } = JSON.parse((await bodyOf(request)).toString());
    const data = Buffer.from(/^data:audio\/ogg;base64,(.+)$/.exec(sound ?? "")?.[1] ?? "", "base64");
    const isSound = name?.length >= 2 && name.length <= 32 && data.length <= 512_000 && data.subarray(0, 4).toString() === "OggS";
    if (!isSound) return json(response, { message: "Invalid Form Body", code: 50035 }, 400);
    held.push({ sound_id: String(++issued), name, volume: 1, sound });
    json(response, shown(held.at(-1)), 201);
}

async function message(request, response, channel) {
    const body = await bodyOf(request);
    if (![...guilds.values()].some(maySee)) return json(response, { message: "Missing Access", code: 50001 }, 403);
    if (!channels.some(({ id }) => id === channel)) return json(response, { message: "Unknown Channel", code: 10003 }, 404);

    const type = request.headers["content-type"];
    const mark = /boundary="?([^";]+)/.exec(type)?.[1];
    const parts = !mark
        ? [{ data: body.toString() }]
        : body.toString("latin1").split(`--${mark}`).slice(1, -1).map((part) => {
            const at = part.indexOf("\r\n\r\n");
            return { file: /filename="?([^";\r]+)/.exec(part.slice(0, at))?.[1], data: part.slice(at + 4, -2) };
        });
    const told = parts.find(({ file }) => !file);
    const files = parts.filter(({ file }) => file).map(({ file, data }) => ({ name: file, size: data.length }));
    messages.push({ channel, files, ...(told && JSON.parse(told.data)) });
    json(response, { id: String(++issued) });
}

async function answer(request, response) {
    const { pathname, searchParams } = new URL(request.url, "http://localhost");
    if (controls[pathname]) return json(response, (await controls[pathname](request, searchParams)) ?? "Done");

    const rule = ruleFor(request);
    note([request.method, request.url.slice(0, 120), request.headers.range, rule && `Rule=${JSON.stringify(rule)}`].filter(Boolean).join(" "));
    if (rule?.wait) await pause(rule.wait);
    if (rule?.hang) return;
    if (rule?.drop) return request.socket.destroy();
    if (rule?.status) return rule.code ? json(response, { message: "Scripted", code: rule.code }, rule.status) : end(response, rule.status);
    if (pathname.endsWith("/authorize")) return authorize(response, searchParams);
    if (pathname.endsWith("/token")) return token(request, response);

    if (pathname.startsWith("/v10/")) {
        if (!/^Bot bot-/.test(request.headers.authorization ?? "")) return json(response, { message: "401: Unauthorized", code: 0 }, 401);
        if (pathname === "/v10/oauth2/applications/@me") return json(response, { id: "9400" });
        if (pathname === "/v10/users/@me/guilds") return json(response, [...guilds].map(([id, { permissions }]) => ({ id, name: "Test Server", permissions })));

        const [, , place, id, kind, sound] = pathname.split("/");
        if (place === "channels") return message(request, response, id);
        if (kind === "soundboard-sounds") return sounds(request, response, id, sound);
        return guilds.has(id) ? json(response, maySee(guilds.get(id)) ? channels : []) : json(response, { message: "Unknown Guild", code: 10004 }, 404);
    }

    const isSignedIn = !expired && /^Bearer access-/.test(request.headers.authorization ?? "");
    const isListing = pathname === "/clips" && searchParams.get("comp") === "list";
    if ((isListing || ["PUT", "DELETE"].includes(request.method)) && !isSignedIn) return end(response, 401);
    if (isListing) return list(response);

    const name = decodeURIComponent(pathname.replace(/^\/clips\//, ""));
    if (request.method === "PUT") return put(request, response, name, rule, searchParams);
    if (request.method === "DELETE") return end(response, blobs.delete(name) ? 202 : 404);
    return get(request, response, name, rule);
}

createServer((request, response) => {
    answer(request, response).catch((error) => note(`Failed: ${request.method} ${request.url} ${error.message}`));
}).listen(port, "127.0.0.1", () => note(`Listening On ${port}`));
