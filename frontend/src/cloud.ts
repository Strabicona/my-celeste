// Talks to the site's own storage (Cloudflare, behind the site password).
// The password cookie is sent automatically with every request, so nothing
// here deals with sign-in. Data travels as base64 text (see functions/_middleware.ts).

export const cloudState: Stateful<{
	syncing: boolean;
	waiting: number;
	lastSaved: string;
	error: string;
}> = $state({
	syncing: false,
	waiting: 0,
	lastSaved: "",
	error: "",
});
(globalThis as any).cloudState = cloudState;

export class LockedError extends Error {
	constructor() {
		super("The site password is needed again");
	}
}

// Where the locked storage lives. The GitHub Pages copy of the site calls the
// Cloudflare copy's storage; the access token comes from the password check.
const API_BASE: string = (import.meta.env.VITE_API_BASE || "").replace(/\/$/, "");
const TOKEN_KEY = "my-celeste-access";

// The access key (27 Nov 2026). It used to be deleted after any refused
// request, which locked every save and report out until a reload ("Password
// needed again"). Now:
//  - it is never deleted; a refused request is tried again
//  - after the password is typed once, the key is also written into the page
//    address after "#key=" (that part never leaves the browser). Bookmark that
//    address and every computer opening it starts unlocked; if the key is ever
//    missing or refused, it is taken back from the address without stopping
//    the game
//  - only if no key works anywhere, a small password box appears over the game
let memoryToken: string | null = null;

function tokenFromAddress(): string | null {
	const m = /(?:^#|&)key=([^&]+)/.exec(location.hash);
	return m ? decodeURIComponent(m[1]) : null;
}

function readToken(): string | null {
	if (memoryToken) return memoryToken;
	try {
		memoryToken = localStorage.getItem(TOKEN_KEY);
	} catch {}
	memoryToken ||= tokenFromAddress();
	if (memoryToken) keep(memoryToken);
	return memoryToken;
}

// remember the key in this browser and in the page address
function keep(token: string) {
	memoryToken = token;
	try {
		if (localStorage.getItem(TOKEN_KEY) !== token) localStorage.setItem(TOKEN_KEY, token);
	} catch {}
	if (tokenFromAddress() !== token) {
		const rest = location.hash.replace(/^#/, "").split("&").filter((p) => p && !p.startsWith("key="));
		history.replaceState(history.state, "", location.pathname + location.search + "#" + ["key=" + encodeURIComponent(token), ...rest].join("&"));
	}
}

export function hasAccess(): boolean {
	return !!readToken();
}

export async function unlock(password: string): Promise<boolean> {
	const res = await fetch(API_BASE + "/api/login", {
		method: "POST",
		headers: { "Content-Type": "application/json" },
		body: JSON.stringify({ password }),
	});
	if (!res.ok) return false;
	const { token } = (await res.json()) as { token: string };
	keep(token);
	window.dispatchEvent(new Event("my-celeste-unlocked"));
	return true;
}

// put the key back in the address on every load, so the address bar always
// holds the bookmarkable link
queueMicrotask(() => readToken());

let locked = false;
export const isLocked = () => locked;

// tell the cloud why a request was refused (27 Nov 2026), through the one
// endpoint that needs no key; at most 20 notes per page load
let lockNotes = 0;
const pageStart = Date.now();
let unlockedAt = 0;
window.addEventListener("my-celeste-unlocked", () => (unlockedAt = Date.now()));
function lockReport(path: string, init: RequestInit, token: string | null, attempt: number, res: Response) {
	if (lockNotes++ >= 20) return;
	res
		.clone()
		.text()
		.catch(() => "?")
		.then((body) => {
			let stored: string | null = null;
			try {
				stored = localStorage.getItem(TOKEN_KEY);
			} catch {}
			const note = {
				path: path.slice(0, 80),
				method: init.method || "GET",
				keepalive: !!init.keepalive,
				attempt,
				usedKey: token ? token.slice(0, 6) : "none",
				memoryKey: memoryToken ? memoryToken.slice(0, 6) : "none",
				storedKey: stored ? stored.slice(0, 6) : "none",
				addressKey: tokenFromAddress()?.slice(0, 6) || "none",
				answer: body.slice(0, 100),
				address: location.host + location.pathname,
				build: (import.meta.env.VITE_BUILD_ID || "").slice(0, 7),
				secondsSinceLoad: Math.round((Date.now() - pageStart) / 1000),
				secondsSinceUnlock: unlockedAt ? Math.round((Date.now() - unlockedAt) / 1000) : -1,
				hidden: document.hidden,
				serviceWorker: !!navigator.serviceWorker?.controller,
			};
			const headers: Record<string, string> = { "Content-Type": "text/plain" };
			if (token) headers.Authorization = "Bearer " + token;
			return fetch(API_BASE + "/api/lockreport", { method: "POST", headers, body: JSON.stringify(note) });
		})
		.catch(() => {});
}

// test links only: break the key, to test that it comes back from the address
if (/^test/.test(new URLSearchParams(location.search).get("mods") || "")) {
	const t = ((globalThis as any).__myCeleste ||= {});
	t.breakKey = (alsoAddress: boolean) => {
		memoryToken = "wrong";
		try {
			localStorage.setItem(TOKEN_KEY, "wrong");
		} catch {}
		if (alsoAddress) history.replaceState(history.state, "", location.pathname + location.search + "#key=wrong");
	};
	t.keyState = () => ({ address: tokenFromAddress()?.slice(0, 6), stored: localStorage.getItem(TOKEN_KEY)?.slice(0, 6), locked });
	t.cloudCheck = async () => {
		try {
			await call("session?scope=test");
			return "ok";
		} catch (e) {
			return String(e);
		}
	};
}

export async function call(path: string, init: RequestInit = {}): Promise<Response> {
	for (let attempt = 0; ; attempt++) {
		const headers = new Headers(init.headers);
		const token = readToken();
		if (token) headers.set("Authorization", "Bearer " + token);
		const res = await fetch(API_BASE + "/api/" + path, { ...init, headers });
		if (res.status === 401 && init.keepalive) {
			// a background request (page closing / hidden) can lose the key on
			// the GitHub address; send it again the normal way, never lock for it
			init = { ...init, keepalive: false };
			continue;
		}
		if (res.status === 401) {
			lockReport(path, init, token, attempt, res);
			// this browser holds another key (typed in another tab): use it
			let stored: string | null = null;
			try {
				stored = localStorage.getItem(TOKEN_KEY);
			} catch {}
			if (stored && stored !== token && stored !== "wrong") {
				memoryToken = stored;
				continue;
			}
			// the address holds another key: use that one
			const fromAddress = tokenFromAddress();
			if (fromAddress && fromAddress !== token) {
				keep(fromAddress);
				continue;
			}
			// maybe a one-off refusal: try again a little later
			if (attempt < 2) {
				await new Promise((r) => setTimeout(r, 2000 * (attempt + 1)));
				continue;
			}
			if (!locked) {
				locked = true;
				console.error("[saves] the cloud refused the access key 3 times; asking for the password");
				window.dispatchEvent(new Event("my-celeste-locked"));
			}
			throw new LockedError();
		}
		locked = false;
		if (!res.ok) {
			throw new Error(`Storage error ${res.status}: ${await res.text()}`);
		}
		return res;
	}
}

// --- base64 helpers ----------------------------------------------------------

export function toBase64(bytes: Uint8Array): string {
	const anyU8 = Uint8Array.prototype as any;
	if (typeof anyU8.toBase64 === "function") return (bytes as any).toBase64();
	let out = "";
	const step = 0x8000;
	for (let i = 0; i < bytes.length; i += step) {
		out += String.fromCharCode(...bytes.subarray(i, i + step));
	}
	return btoa(out);
}

export function fromBase64(text: string): Uint8Array {
	const anyU8 = Uint8Array as any;
	if (typeof anyU8.fromBase64 === "function") return anyU8.fromBase64(text);
	const bin = atob(text);
	const out = new Uint8Array(bin.length);
	for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
	return out;
}

// --- saves -------------------------------------------------------------------

export type CloudSave = { name: string; modified: number };

export async function listSaves(): Promise<CloudSave[]> {
	return (await call("saves")).json();
}

// Save files are sent shrunk (gzip, marked "gz:") since 11 Dec 2026: a
// Strawberry Jam helper save (CollabUtils2, one snapshot per map visited) grew
// past the cloud's limit for one stored value. Older saves (plain base64)
// still load. A file still too big after shrinking is sent in parts.
const GZ = "gz:";
const PART_CHARS = 1_900_000; // the cloud takes up to 1,950,000 per value

async function gzip(data: Uint8Array): Promise<Uint8Array> {
	const s = new Blob([data as BlobPart]).stream().pipeThrough(new CompressionStream("gzip"));
	return new Uint8Array(await new Response(s).arrayBuffer());
}
async function gunzip(data: Uint8Array): Promise<Uint8Array> {
	const s = new Blob([data as BlobPart]).stream().pipeThrough(new DecompressionStream("gzip"));
	return new Uint8Array(await new Response(s).arrayBuffer());
}

export async function packSave(data: Uint8Array): Promise<string> {
	if (data.length < 16_000 || typeof CompressionStream === "undefined") return toBase64(data);
	return GZ + toBase64(await gzip(data));
}
export async function unpackSave(text: string): Promise<Uint8Array> {
	if (text.startsWith(GZ)) return gunzip(fromBase64(text.slice(GZ.length)));
	return fromBase64(text);
}

export async function getSave(name: string): Promise<Uint8Array> {
	return unpackSave(await (await call("saves/" + encodeURIComponent(name))).text());
}

export async function putSave(
	name: string,
	data: Uint8Array,
	keepalive = false
): Promise<CloudSave> {
	const packed = await packSave(data);
	// too big even shrunk: the parts after the first go up first, then the
	// first part with the count, which makes the new version the current one
	const parts: string[] = [];
	for (let i = 0; i < packed.length; i += PART_CHARS) parts.push(packed.slice(i, i + PART_CHARS));
	for (let i = 1; i < parts.length; i++) await putSaveText(name, parts[i], false, `?part=${i}`);
	return putSaveText(name, parts[0], keepalive, parts.length > 1 ? `?parts=${parts.length}` : "");
}

async function putSaveText(name: string, body: string, keepalive: boolean, query: string): Promise<CloudSave> {
	// retried like the game pieces: one dropped request no longer means a
	// failed save (19 Nov 2026)
	for (let attempt = 0; ; attempt++) {
		try {
			const res = await call("saves/" + encodeURIComponent(name) + query, {
				method: "PUT",
				headers: { "Content-Type": "text/plain" },
				body,
				keepalive: keepalive && body.length < 60_000,
			});
			return await res.json();
		} catch (e) {
			if (e instanceof LockedError || keepalive || attempt >= 3) throw e;
			await new Promise((r) => setTimeout(r, 1000 * 2 ** attempt));
		}
	}
}

// test links only: big saves go up and come back unchanged (11 Dec 2026)
if (/^test/.test(new URLSearchParams(location.search).get("mods") || "")) {
	((globalThis as any).__myCeleste ||= {}).bigSaves = async () => {
		const out: Record<string, string> = {};
		const roundTrip = async (label: string, name: string, data: Uint8Array) => {
			try {
				const packed = await packSave(data);
				await putSave(name, data);
				const back = await getSave(name);
				const same = back.length === data.length && back.every((b, i) => b === data[i]);
				out[label] = `${data.length} bytes -> sent ${packed.length} chars in ${Math.ceil(packed.length / PART_CHARS)} part(s), came back ${same ? "identical" : "DIFFERENT"}`;
			} catch (e) {
				out[label] = "failed: " + e;
			}
		};
		// the real Strawberry Jam helper save, doubled (bigger than today's)
		const cu = await getSave("tsj~0-modsave-CollabUtils2.celeste");
		const doubled = new Uint8Array(cu.length * 2);
		doubled.set(cu);
		doubled.set(cu, cu.length);
		await roundTrip("collab doubled", "test~bigcollab.celeste", doubled);
		// something that cannot shrink: random bytes, 3 MB
		const rnd = new Uint8Array(3_000_000);
		for (let i = 0; i < rnd.length; i += 65536) crypto.getRandomValues(rnd.subarray(i, i + 65536));
		await roundTrip("random 3 MB", "test~bigrandom.celeste", rnd);
		// a small one still plain
		await roundTrip("small", "test~small.celeste", new TextEncoder().encode("hello"));
		// an old-style (plain) save still loads
		const old = await getSave("tsj~settings.celeste");
		out["old plain save"] = `${old.length} bytes, starts ${new TextDecoder().decode(old.slice(0, 5))}`;
		return out;
	};
}

// --- game archive ------------------------------------------------------------

export const PIECE = 1_400_000; // bytes per stored piece (base64 stays under 2 MB)

export type GameInfo = { version: string; pieces: number; size: number; uploaded: number };

export async function gameInfo(): Promise<GameInfo | null> {
	return (await call("game/info")).json();
}

export async function startGameUpload() {
	await call("game/start", { method: "POST" });
}

export async function putPiece(version: string, index: number, data: Uint8Array) {
	const body = toBase64(data);
	for (let attempt = 0; ; attempt++) {
		try {
			await call(`game/piece/${version}/${index}`, {
				method: "PUT",
				headers: { "Content-Type": "text/plain" },
				body,
			});
			return;
		} catch (e) {
			if (e instanceof LockedError || attempt >= 4) throw e;
			await new Promise((r) => setTimeout(r, 1500 * (attempt + 1)));
		}
	}
}

export async function getPiece(version: string, index: number): Promise<Uint8Array> {
	for (let attempt = 0; ; attempt++) {
		try {
			return fromBase64(await (await call(`game/piece/${version}/${index}`)).text());
		} catch (e) {
			if (e instanceof LockedError || attempt >= 4) throw e;
			await new Promise((r) => setTimeout(r, 1500 * (attempt + 1)));
		}
	}
}

export async function commitGame(info: { version: string; pieces: number; size: number }) {
	await call("game/commit", {
		method: "POST",
		headers: { "Content-Type": "application/json" },
		body: JSON.stringify(info),
	});
}

// --- packs (Everest, mod packs) ------------------------------------------------
// Same piece scheme as the game archive, one named bundle each.

export type PackInfo = {
	version: string;
	pieces: number;
	size: number;
	uploaded: number;
	game?: string; // for the Everest pack: which game copy it was patched from
	soundFrom?: number; // mod packs: byte where the music/sound mods start (stubs before it)
};

export async function packInfo(name: string): Promise<PackInfo | null> {
	return (await call(`pack/${name}/info`)).json();
}

export async function startPackUpload(name: string) {
	await call(`pack/${name}/start`, { method: "POST" });
}

async function retry<T>(f: () => Promise<T>): Promise<T> {
	for (let attempt = 0; ; attempt++) {
		try {
			return await f();
		} catch (e) {
			if (e instanceof LockedError || attempt >= 4) throw e;
			await new Promise((r) => setTimeout(r, 1500 * (attempt + 1)));
		}
	}
}

export async function putPackPiece(name: string, version: string, index: number, data: Uint8Array) {
	const body = toBase64(data);
	await retry(() =>
		call(`pack/${name}/piece/${version}/${index}`, {
			method: "PUT",
			headers: { "Content-Type": "text/plain" },
			body,
		})
	);
}

export async function getPackPiece(name: string, version: string, index: number): Promise<Uint8Array> {
	return retry(async () =>
		fromBase64(await (await call(`pack/${name}/piece/${version}/${index}`)).text())
	);
}

export async function commitPack(name: string, info: Record<string, unknown>) {
	await call(`pack/${name}/commit`, {
		method: "POST",
		headers: { "Content-Type": "application/json" },
		body: JSON.stringify(info),
	});
}
