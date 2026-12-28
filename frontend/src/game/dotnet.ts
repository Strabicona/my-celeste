import { guardStart } from "../startguard";
import { guardLevels } from "../levelguard";
import { fetchEngineFile } from "../enginefetch";
import { DotnetHostBuilder, MonoConfig } from "./dotnetdefs";
import { calculateXXH64, recursiveGetDirectory, rootFolder } from "../fs";
import { SteamJS } from "../achievements";
import { JsSplash } from "./loading";
import { epoxyFetch, EpxTcpWs, EpxWs, getWispUrl } from "../epoxy";
import { steamState } from "../steam";
import { event } from "../analytics";

export type Log = { color: string; log: string };
export const gameState: Stateful<{
	ready: boolean;
	initting: boolean;
	playing: boolean;
	hasEverest: boolean;
	memory: number;
	fps: number;
	worstMs: number;
}> = $state({
	ready: false,
	initting: false,
	playing: false,
	hasEverest: false,
	memory: -1,
	fps: -1,
	worstMs: 0,
});
(globalThis as any).gameState = gameState;
export const loglisteners: ((log: Log) => void)[] = [];

let logs: string[] = [];
(globalThis as any).logs = logs;

function proxyConsole(name: string, color: string) {
	// @ts-expect-error ts sucks
	const old = console[name].bind(console);
	// @ts-expect-error ts sucks
	console[name] = (...args) => {
		let str;
		try {
			str = args.join(" ");
		} catch {
			str = "<failed to render>";
		}
		old(...args);
		for (const logger of loglisteners) {
			logger({ color, log: str });
		}
		logs.push(str);
		// keep the log history from growing forever during long sessions
		if (logs.length > 2500) logs.splice(0, logs.length - 2000);
	};
	return old;
}
export const bypassError = proxyConsole("error", "var(--error)");
export const bypassWarn = proxyConsole("warn", "var(--warning)");
export const bypassLog = proxyConsole("log", "var(--fg)");
export const bypassInfo = proxyConsole("info", "var(--info)");
export const bypassDebug = proxyConsole("debug", "var(--fg4)");
(globalThis as any).bypassLog = bypassLog;

function hookfmod() {
	let contexts: AudioContext[] = [];

	(AudioContext as any) = new Proxy(AudioContext, {
		construct(target, argArray) {
			let ctx = new target(...argArray);
			contexts.push(ctx);
			return ctx;
		},
	});

	window.addEventListener("visibilitychange", async () => {
		if (document.visibilityState === "visible") {
			for (let context of contexts) {
				try {
					await context.resume();
				} catch {}
			}
		} else {
			for (let context of contexts) {
				try {
					await context.suspend();
				} catch {}
			}
		}
	});
}
hookfmod();

useChange([gameState.playing, gameState.initting], () => {
	try {
		if (gameState.playing && !gameState.initting) {
			// @ts-expect-error
			navigator.keyboard.lock();
		} else {
			// @ts-expect-error
			navigator.keyboard.unlock();
		}
	} catch (err) {}
});

let nativefetch = window.fetch;
let wasm: any;
let dotnet: DotnetHostBuilder;
let exports: any;

export function getDlls(): (readonly [string, string])[] {
	const config: MonoConfig = wasm.dotnet.instance.config;
	const resources = [
		...(config.resources?.coreAssembly || []),
		...(config.resources?.assembly || []),
	];
	return resources.map((x) => [x.name, x.virtualPath] as const);
}

// the funny custom rsa
// https://github.com/MercuryWorkshop/wispcraft/blob/main/src/connection/crypto.ts
function encryptRSA(data: Uint8Array, n: bigint, e: bigint): Uint8Array {
	const modExp = (base: bigint, exp: bigint, mod: bigint) => {
		let result = 1n;
		base = base % mod;
		while (exp > 0n) {
			if (exp % 2n === 1n) {
				result = (result * base) % mod;
			}
			exp = exp >> 1n;
			base = (base * base) % mod;
		}
		return result;
	};
	// thank you jippity
	const pkcs1v15Pad = (messageBytes: Uint8Array, n: bigint) => {
		const messageLength = messageBytes.length;
		const nBytes = Math.ceil(n.toString(16).length / 2);

		if (messageLength > nBytes - 11) {
			throw new Error("Message too long for RSA encryption");
		}

		const paddingLength = nBytes - messageLength - 3;
		const padding = Array(paddingLength).fill(0xff);

		return BigInt(
			"0x" +
				[
					"00",
					"02",
					...padding.map((byte) => byte.toString(16).padStart(2, "0")),
					"00",
					...Array.from(messageBytes).map((byte: any) =>
						byte.toString(16).padStart(2, "0")
					),
				].join("")
		);
	};
	const paddedMessage = pkcs1v15Pad(data, n);
	let int = modExp(paddedMessage, e, n);

	let hex = int.toString(16);
	if (hex.length % 2) {
		hex = "0" + hex;
	}

	// ????
	return new Uint8Array(
		Array.from(hex.match(/.{2}/g) || []).map((byte) => parseInt(byte, 16))
	);
}

export async function downloadEverest() {
	const branch = "stable";
	const res = await epoxyFetch(
		"https://everestapi.github.io/everestupdater.txt"
	);
	const versionsUrl = await res.text();
	const versRes = await epoxyFetch(
		versionsUrl.trim() + "?supportsNativeBuilds=true"
	);
	const versions = await versRes.json();

	const build = versions.filter((v: any) => v.branch == branch)[0];

	console.log(
		`Installing Everest ${branch} ${build.commit} ${build.date} from ${build.mainDownload}`
	);
	const zipres = await epoxyFetch(build.mainDownload);
	const zipbin = await zipres.arrayBuffer();

	const file = await rootFolder.getFileHandle("everest.zip", { create: true });
	const writable = await file.createWritable();
	await writable.write(new Uint8Array(zipbin));
	await writable.close();

	console.log("Successfully downloaded Everest");
}

let downloadsFolder: FileSystemDirectoryHandle | null = null;

export async function pickDownloadsFolder() {
	let d = await showDirectoryPicker();
	downloadsFolder = d;
}

let libcurlresolver: any;
export const loadedLibcurlPromise = new Promise((r) => (libcurlresolver = r));
export async function preInit() {
	if (gameState.ready) return;

	let url = "../_framework/dotnet.js";
	if (import.meta.env.DEV) {
		url = "/_framework/dotnet.js";
	}

	// tie the engine loader to this exact build, so a cached older copy is never mixed in
	url += "?v=" + (import.meta.env.VITE_BUILD_ID || "dev");

	try {
		await loadRuntime(url);
	} catch (e) {
		// usually a site update happened while this page was open or cached:
		// reload once with fresh files instead of showing the error
		if ((window as any).myCelesteReloadFresh?.()) await new Promise(() => {});
		throw e;
	}
	try {
		sessionStorage.removeItem("my-celeste-fresh-reload");
	} catch {}
	await afterRuntime();
}

let runtime: Awaited<ReturnType<DotnetHostBuilder["create"]>>;
async function loadRuntime(url: string) {
	wasm = await eval(`import("${url}")`);
	dotnet = wasm.dotnet;

	console.debug("initializing dotnet");
	runtime = await dotnet
		.withConfig({
			pthreadPoolInitialSize: 16,
		})
		// memory clean-ups: a bigger nursery (default 4 MB) means far fewer
		// small clean-ups, and fewer short-lived objects pushed into the big
		// heap, where they force the full clean-ups that freeze the game
		.withEnvironmentVariable("MONO_GC_PARAMS", await gcParams())
		.withRuntimeOptions([
			// jit functions quickly and jit more functions
			`--jiterpreter-minimum-trace-hit-count=${500}`,

			// monitor jitted functions for less time
			`--jiterpreter-trace-monitoring-period=${100}`,

			// reject less funcs
			`--jiterpreter-trace-monitoring-max-average-penalty=${150}`,

			// increase jit function limits
			`--jiterpreter-wasm-bytes-limit=${64 * 1024 * 1024}`,
			`--jiterpreter-table-size=${32 * 1024}`,

			// print jit stats
			`--jiterpreter-stats-enabled`,
		])
		.withResourceLoader((type, _name, defaultUri, integrity, behavior) => {
			// a damaged copy in the browser's cache is fetched again (enginefetch.ts)
			if (type === "assembly" || type === "globalization")
				return fetchEngineFile(nativefetch, defaultUri, integrity || undefined);

			// for split wasm
			if (type === "dotnetwasm" && behavior === "dotnetwasm") {
				return (async () => {
					let idx = 0;

					let fetchNext = async () => {
						let res = await fetchEngineFile(nativefetch, defaultUri + idx, undefined, true);
						idx++;
						if (!res.body) throw new Error("no body in fetch response");
						return res.status === 200 &&
							!(res.headers.get("content-type") || "").includes("text/html")
							? res.body.getReader()
							: null;
					};

					let chunk = await fetchNext();
					if (!chunk) throw new Error("failed to fetch first chunk");
					let currentStream: ReadableStreamDefaultReader<Uint8Array> = chunk;

					let stream = new ReadableStream({
						async pull(controller) {
							let { value, done } = await currentStream.read();
							if (done || !value) {
								chunk = await fetchNext();

								if (chunk) {
									currentStream = chunk;
									await this.pull!(controller);
								} else {
									controller.close();
								}
							} else {
								controller.enqueue(value);
							}
						},
					});

					let res = new Response(stream, {
						headers: new Headers({ "Content-Type": "application/wasm" }),
					});
					return res;
				})();
			}
		})
		.create();
}

async function afterRuntime() {
	runtime.setModuleImports("SteamJS", SteamJS);
	runtime.setModuleImports("JsSplash", JsSplash);

	console.log("loading epoxy");

	window.WebSocket = new Proxy(WebSocket, {
		construct(t, a, n) {
			const url = new URL(a[0]);
			if (a[0] === getWispUrl() || url.host === location.host)
				return Reflect.construct(t, a, n);
			if (url.hostname.startsWith("__celestewasm_wisp_proxy_ws__"))
				return new EpxTcpWs(
					url.pathname.substring(1),
					url.hostname.replace("__celestewasm_wisp_proxy_ws__", "")
				);

			// @ts-expect-error
			return new EpxWs(...a);
		},
	});

	let dl = document.createElement("a");
	dl.style.display = "none";
	document.body.appendChild(dl);

	window.fetch = async (...args) => {
		// don't try native for steam depots
		if (typeof args[0] !== "string" || !args[0].includes("/depot/")) {
			try {
				return await nativefetch(...args);
			} catch (e) {
				// Not through the proxy (27 Dec 2026). What fails here is
				// either this site's own storage while offline (it tries again
				// by itself) or a mod looking for updates, which the browser
				// refuses and this fixed set of mods does not need. The proxy
				// could freeze the whole page (see epoxy.ts tryInit).
				const at = typeof args[0] === "string" ? args[0] : (args[0] as any)?.url || String(args[0]);
				bypassLog("[net] no answer from " + at.split("?")[0].slice(0, 120));
				throw e;
			}
		} else if (downloadsFolder != null) {
			let last = args[0].split("/").pop()!;
			try {
				let file = await downloadsFolder.getFileHandle(last, { create: false });
				let h = await file.getFile();
				console.log("got file cached", last);
				return new Response(h.stream());
			} catch {}
			dl.download = "cross origin lol";
			dl.href = args[0];
			dl.click();

			while (true) {
				try {
					let file = await downloadsFolder.getFileHandle(last, {
						create: false,
					});
					let h = await file.getFile();
					console.log("got file", last);
					return new Response(h.stream());
				} catch {}
				await new Promise((r) => setTimeout(r, 100));
			}
		}

		// @ts-expect-error
		return await epoxyFetch(...args);
	};
	libcurlresolver();

	const config = runtime.getConfig();
	exports = await runtime.getAssemblyExports(config.mainAssemblyName!);
	exports.SteamJS = (
		await runtime.getAssemblyExports("Steamworks.NET.dll")
	).Steamworks.SteamJS;

	// TODO: replace with native openssl
	runtime.setModuleImports("interop.js", {
		encryptrsa: (
			publicKeyModulusHex: string,
			publicKeyExponentHex: string,
			data: Uint8Array
		) => {
			let modulus = BigInt("0x" + publicKeyModulusHex);
			let exponent = BigInt("0x" + publicKeyExponentHex);
			let encrypted = encryptRSA(data, modulus, exponent);
			return new Uint8Array(encrypted);
		},
		XXHash64_Fast: async (path: string) => {
			if (!path.startsWith("/libsdl/"))
				throw new Error("can't hash things not in opfs");
			path = path.slice("/libsdl/".length);

			let start = performance.now();
			let hex = await calculateXXH64(path);
			let bytes = new Uint8Array(8);
			for (let i = 0; i < 8; i++) {
				bytes[i] = parseInt(hex.slice(i * 2, i * 2 + 2), 16);
			}
			let end = performance.now();

			console.debug("xxh64_fast:", path, (end - start).toFixed(1));

			return { ret: bytes };
		},
	});

	(self as any).wasm = {
		Module: runtime.Module,
		// @ts-expect-error
		FS: runtime.Module.FS,
		dotnet,
		runtime,
		config,
		exports,
	};

	const dlls = getDlls();

	const loc = location.pathname;

	await runtime.runMain();
	await exports.CelesteBootstrap.MountFilesystems(
		loc.substring(0, loc.lastIndexOf("/")) + "/",
		dlls.map((x) => `${x[0]}|${x[1]}`)
	);
	await exports.CelesteLoader.PreInit();
	console.debug("dotnet initialized");

	await exports.SteamJS.Init();
	if (await exports.SteamJS.InitSteamSaved()) {
		console.log("Logged in via saved login");
		steamState.login = 2;
	}

	try {
		await recursiveGetDirectory(rootFolder, ["Celeste", "Everest"]);
		gameState.hasEverest = true;
	} catch {
		gameState.hasEverest = false;
	}

	gameState.ready = true;
}

export async function PatchCeleste(installEverest: boolean) {
	if (installEverest) {
		try {
			await (
				await recursiveGetDirectory(rootFolder, ["Celeste", "Everest"])
			).getFileHandle("Celeste.Mod.mm.dll", { create: false });
		} catch {
			try {
				await rootFolder.getFileHandle("everest.zip", { create: false });
			} catch {
				await downloadEverest();
			}

			if (!(await exports.Patcher.ExtractEverest())) {
				throw "failed to extract everest";
			}
		}
	}

	if (!(await exports.Patcher.PatchCeleste(installEverest))) {
		throw "failed to patch celeste";
	}
	gameState.hasEverest = installEverest;
}

export async function initSteam(
	username: string | null,
	password: string | null,
	qr: boolean
): Promise<boolean> {
	return await exports.SteamJS.InitSteam(username, password, qr);
}

export async function DownloadApp() {
	return await exports.SteamJS.DownloadApp();
}

export async function DownloadSteamCloud() {
	return await exports.SteamJS.DownloadSteamCloud();
}
export async function UploadSteamCloud() {
	return await exports.SteamJS.UploadSteamCloud();
}

const SEAMLESSCOUNT = 5;

// Memory clean-up settings. On the hidden test links only, ?gc=... replaces
// them, so settings can be compared without a new build.
export const GC_DEFAULT = "nursery-size=32m";
// Clean-ups only at breaks (18 Nov 2026, see loader/Breaks.cs): far more room
// before the runtime cleans up by itself (nursery x ratio sets how much may
// pile up, the soft limit caps the heap), the game cleans up at deaths and
// room changes instead. Not on a start that has to rewrite the mods' code
// (empty cache): that start alone needs ~1.4 GB and restarts anyway.
// (A 256 MB nursery with a 2 GB limit was tried first: at the title the page
// already held 3.4 GB of the browser's 4 GB, because startup piles up garbage
// too and that memory is never handed back. 64 MB x 10 lets ~640 MB pile up.)
export const GC_BIG = "nursery-size=64m,default-allowance-ratio=10";
// live since 18 Nov 2026 (test run 44345418925: 137 deaths, 0 clean-ups during play)
export const BREAKS_LIVE = true;
export const BREAK_DUE_MB = 700;
export const BREAK_PAUSE_MB = 450;
async function modsCacheFilled(): Promise<boolean> {
	try {
		const dir = await recursiveGetDirectory(rootFolder, ["Celeste", "Mods", "Cache"]);
		for await (const [name] of (dir as any).entries()) if (String(name).endsWith(".dll")) return true;
	} catch {}
	return false;
}
async function hasMods(): Promise<boolean> {
	try {
		const dir = await recursiveGetDirectory(rootFolder, ["Celeste", "Mods"]);
		for await (const [name] of (dir as any).entries()) if (String(name).endsWith(".zip")) return true;
	} catch {}
	return false;
}
export const gcPlan = { big: false, why: "" };
async function gcParams(): Promise<string> {
	const q = new URLSearchParams(location.search);
	const testing = /^test/.test(q.get("mods") || "");
	const p = testing ? q.get("gc") : null;
	const mods = await hasMods();
	const warm = !mods || (await modsCacheFilled());
	gcPlan.big = (BREAKS_LIVE || testing) && q.get("breaks") !== "0" && warm;
	gcPlan.why = !mods ? "no mods" : warm ? "mods cache filled" : "mods cache empty (first start)";
	const v = p && /^[a-z0-9=,.\-]+$/.test(p) ? p : gcPlan.big ? GC_BIG : GC_DEFAULT;
	console.log(`[gc] settings: ${v} (${gcPlan.why})`);
	return v;
}

// the real frame counter (see WatchFrames in loader/Celeste.cs)
export const frameInfo = { fps: -1, worstMs: 0 };
(globalThis as any).__myCeleste = Object.assign((globalThis as any).__myCeleste || {}, { frameInfo, sceneInfo: () => sceneInfo });

function monitorFps(): () => void {
	let stop = false;
	let stallUntil = 0;
	const oldCounter = () =>
		exports.CelesteLoader.WatchFps((fps: number) => {
			gameState.fps = stop ? -1 : fps;
			return stop;
		});
	if (exports.CelesteLoader.WatchFrames) {
		exports.CelesteLoader.WatchFrames((info: string) => {
			if (info === "missing") {
				oldCounter();
				return true;
			}
			const [fps, worst] = info.split("|").map(Number);
			frameInfo.fps = fps;
			frameInfo.worstMs = worst;
			gameState.fps = stop ? -1 : fps;
			// a stall (a frame over 25 ms, 60 fps is 17 ms) stays on screen 3 s
			const now = performance.now();
			if (worst > 25 && (worst >= gameState.worstMs || now > stallUntil)) {
				gameState.worstMs = worst;
				stallUntil = now + 3000;
			} else if (now > stallUntil) gameState.worstMs = 0;
			if (stop) gameState.worstMs = 0;
			return stop;
		});
	} else oldCounter();
	return () => {
		stop = true;
		gameState.fps = -1;
	};
}

// what the game is doing (see WatchScene in loader/Celeste.cs)
export const sceneInfo = {
	state: 0, // 0 not in a level, 1 level running, 2 level paused
	gen0: 0,
	gen1: 0,
	gen2: 0,
	gcPauseMs: 0,
	managedMB: 0,
	saving: 0, // 1 while the game is writing its save files
	saves: 0, // how many saves the game has finished since it started
	name: "", // the game's own name for the screen (Level, LevelLoader...)
	map: "",
	frames: 0, // frames the game has drawn; stands still when it is frozen
};

// called each time the game finishes writing its save files
export const gameEvents = { onSaved: () => {} };

function monitorScene(): () => void {
	let stop = false;
	exports.CelesteLoader.WatchScene((info: string) => {
		const parts = info.split("|");
		const [state, gen0, gen1, gen2, pause, mb, saving] = parts.map(Number);
		const wasSaving = sceneInfo.saving;
		Object.assign(sceneInfo, { state, gen0, gen1, gen2, gcPauseMs: pause, managedMB: mb, saving: saving || 0, name: parts[7] || "", map: parts[8] || "", frames: Number(parts[9]) || 0 });
		if (wasSaving && !sceneInfo.saving) {
			sceneInfo.saves++;
			try {
				gameEvents.onSaved();
			} catch {}
		}
		return stop;
	});
	return () => {
		stop = true;
		sceneInfo.state = 0;
	};
}

// tell the game the player is away (freezes the clock while paused, see SetAway)
export async function setAway(value: boolean) {
	try {
		if (!exports?.CelesteLoader?.SetAway) throw new Error("SetAway missing in this game build");
		await exports.CelesteLoader.SetAway(value);
		console.log(`[away] told the game: ${value ? "away" : "back"}`);
	} catch (e) {
		console.warn("[away] could not tell the game:", e);
	}
}

// Save & Quit like the pause menu does ("level" if it left a level, "menu" if
// it was already outside one)
export async function saveAndQuit(): Promise<string> {
	if (!exports?.CelesteLoader?.SaveAndQuit) return "error: SaveAndQuit missing in this game build";
	return await exports.CelesteLoader.SaveAndQuit();
}

// size of the game's whole memory (MB)
export function wasmMemoryMB(): number {
	try {
		return Math.round((runtime as any).Module.HEAPU8.buffer.byteLength / 1048576);
	} catch {
		return -1;
	}
}

function monitorMem(): () => void {
	let stop = false;
	exports.CelesteLoader.WatchMemoryUsage((mem: number) => {
		gameState.memory = mem;
		return stop;
	});
	return () => (stop = true);
}

// Per-lobby map loading and the one-time restart after a first start
// (loader/SlimMaps.cs), on every modded link. Measured 16 Nov 2026 on the
// Strawberry Jam test link: first start 1393 MB, after the restart 551 MB,
// with per-map loading 330-350 MB in lobbies and maps. ?slim=0 turns per-map
// loading off.
const RESTARTED = "my-celeste-restarted";
function startSlimMaps() {
	const q = new URLSearchParams(location.search);
	const testing = /^test/.test(q.get("mods") || "");
	if (!exports.CelesteLoader.StartSlimMaps) return;
	const on = q.get("slim") !== "0";
	// never restart twice within 15 minutes (a cache that will not fill)
	let last = 0;
	try {
		last = Number(sessionStorage.getItem(RESTARTED) || 0);
	} catch {}
	const mayRestart = Date.now() - last > 15 * 60 * 1000;
	exports.CelesteLoader.StartSlimMaps(on, mayRestart).then(
		async (r: string) => {
			console.log("[slim] " + r);
			if (!r.startsWith("restart")) {
				guardLevels(() => sceneInfo);
				preloadGravity();
				purpleHair();
				return;
			}
			try {
				sessionStorage.setItem(RESTARTED, String(Date.now()));
			} catch {}
			const { syncNow } = await import("../savesync");
			await syncNow().catch(() => {});
			const u = new URL(location.href);
			u.searchParams.set("autoplay", "1");
			console.log("[slim] restarting the game once, so it starts from the mods cache");
			setTimeout(() => location.replace(u.toString()), 1500);
		},
		(e: unknown) => console.warn("[slim] could not start:", e)
	);
	if (!testing) return;
	const t = (globalThis as any).__myCeleste;
	t.hair = () => exports.CelesteLoader.TestHair();
	t.load = (sid: string) => exports.CelesteLoader.TestLoad(sid);
	t.back = (lobby: string) => exports.CelesteLoader.TestReturn(lobby);
	t.summary = () => exports.CelesteLoader.TestSummary();
	t.dropAllMaps = () => exports.CelesteLoader.TestDropAllMaps();
	t.relinker = (clear: boolean) => exports.CelesteLoader.TestRelinker(clear);
}

// the gravity mod's code changes, once, at the title screen (loader/Gravity.cs)
function preloadGravity() {
	if (!exports.CelesteLoader.PreloadGravity) return;
	exports.CelesteLoader.PreloadGravity().then(
		(r: string) => console.log("[gravity] " + r),
		(e: unknown) => console.warn("[gravity] could not load:", e)
	);
}

// Madeline's purple hair (loader/Hair.cs)
function purpleHair() {
	if (!exports.CelesteLoader.SetHair) return;
	exports.CelesteLoader.SetHair().then(
		(r: string) => console.log("[hair] " + r),
		(e: unknown) => console.warn("[hair] could not set:", e)
	);
}

// the menu's "Clean memory now" (and F8)
export async function cleanMemoryNow(): Promise<string> {
	if (!exports?.CelesteLoader?.CleanNow) return "not available yet";
	return exports.CelesteLoader.CleanNow();
}

// Rafa's keys on the spot (loader/Rafa.cs)
export async function setRafaControls(on: boolean): Promise<string> {
	if (!exports?.CelesteLoader?.SetRafa) return "not available yet";
	return exports.CelesteLoader.SetRafa(on);
}

// clean-ups at deaths and room changes (loader/Breaks.cs). Test links may set
// ?due=MB and ?pausedue=MB.
function startBreaks() {
	const q = new URLSearchParams(location.search);
	const testing = /^test/.test(q.get("mods") || "");
	if (!exports.CelesteLoader.StartBreaks) return;
	const num = (k: string, d: number) => (testing && Number(q.get(k)) > 0 ? Number(q.get(k)) : d);
	exports.CelesteLoader.StartBreaks(gcPlan.big, num("due", BREAK_DUE_MB), num("pausedue", BREAK_PAUSE_MB)).then(
		(r: string) => console.log("[gc] breaks " + r),
		(e: unknown) => console.warn("[gc] breaks could not start:", e)
	);
	if (testing) (globalThis as any).__rafaInputs = () => exports.CelesteLoader.TestRafaInputs();
	if (testing) Object.assign(((globalThis as any).__myCeleste ||= {}), { die: () => exports.CelesteLoader.TestDie(), wasmMB: () => wasmMemoryMB(), cleanNow: () => exports.CelesteLoader.CleanNow() });
}

export async function play() {
	event("play-begin");
	guardStart();
	gameState.playing = true;
	gameState.initting = true;

	let stopMonitoring = monitorMem();
	let stopFps = monitorFps();
	let stopScene = monitorScene();

	console.debug("Init...");
	const before = performance.now();

	await exports.CelesteLoader.Init(false);
	const q = new URLSearchParams(location.search);
	if (exports.CelesteLoader.UseSmallMaps && q.get("slim") !== "0" && q.get("slimcache") !== "0")
		console.log("[slim] small copies: " + (await exports.CelesteLoader.UseSmallMaps()));
	startSlimMaps();
	startBreaks();

	// run some frames for seamless transition
	for (let i = 0; i < SEAMLESSCOUNT; i++) {
		console.debug(`SeamlessInit${i}...`);
		if (!(await exports.CelesteLoader.RunOneFrame()))
			throw new Error("CelesteLoader.RunOneFrame() Failed!");
	}

	const after = performance.now();
	console.debug(`Init : ${(after - before).toFixed(2)}ms`);
	window.dispatchEvent(new Event("my-celeste-game-started"));
	gameState.initting = false;

	await exports.CelesteLoader.MainLoop();

	stopMonitoring();
	stopFps();
	stopScene();

	console.debug("Cleanup...");
	await exports.CelesteLoader.Cleanup();
	gameState.ready = false;
	gameState.playing = false;
}
