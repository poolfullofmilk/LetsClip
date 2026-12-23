import { createHash } from "node:crypto";
import { createServer } from "node:http";
import { setTimeout as pause } from "node:timers/promises";

const port = Number(process.argv[2] ?? 9400);
const blobs = new Map();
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
    "/_seen": () => seen.splice(0),
};

function authorize(response, query) {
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

async function put(request, response, name, rule) {
    const parts = [];
    let received = 0;
    for await (const part of request) {
        parts.push(part);
        received += part.length;
        if (rule?.after && received >= rule.after) return request.socket.destroy();
    }

    const { headers } = request;
    if (headers["x-ms-blob-type"] !== "BlockBlob") return end(response, 400);
    blobs.set(name, {
        data: Buffer.concat(parts),
        written: new Date().toUTCString(),
        tag: `"${++issued}"`,
        type: headers["content-type"],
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

async function answer(request, response) {
    const { pathname, searchParams } = new URL(request.url, "http://localhost");
    if (controls[pathname]) return json(response, (await controls[pathname](request, searchParams)) ?? "Done");

    const rule = ruleFor(request);
    note([request.method, request.url.slice(0, 120), request.headers.range, rule && `Rule=${JSON.stringify(rule)}`].filter(Boolean).join(" "));
    if (rule?.wait) await pause(rule.wait);
    if (rule?.hang) return;
    if (rule?.drop) return request.socket.destroy();
    if (rule?.status) return end(response, rule.status);
    if (pathname.endsWith("/authorize")) return authorize(response, searchParams);
    if (pathname.endsWith("/token")) return token(request, response);

    const isSignedIn = !expired && /^Bearer access-/.test(request.headers.authorization ?? "");
    const isListing = pathname === "/clips" && searchParams.get("comp") === "list";
    if ((isListing || ["PUT", "DELETE"].includes(request.method)) && !isSignedIn) return end(response, 401);
    if (isListing) return list(response);

    const name = decodeURIComponent(pathname.replace(/^\/clips\//, ""));
    if (request.method === "PUT") return put(request, response, name, rule);
    if (request.method === "DELETE") return end(response, blobs.delete(name) ? 202 : 404);
    return get(request, response, name, rule);
}

createServer((request, response) => {
    answer(request, response).catch((error) => note(`Failed: ${request.method} ${request.url} ${error.message}`));
}).listen(port, "127.0.0.1", () => note(`Listening On ${port}`));
