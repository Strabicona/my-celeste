// A lobby or map that never finishes loading (asked 27 Dec 2026): send the
// save, reload the game and say why, at most 2 times in a row. The save the
// game wrote when leaving the last map already points at the place that did
// not load, so "Continue" on the file goes there. While a level is being
// played this only acts on an engine freeze, which kills the game anyway.
import { report, lineWatch, flushNow } from "./report";
import { reload, show } from "./startguard";
import { FATAL } from "./stuckrules";

type Scene = { name: string; map: string; frames: number };

const KEY = "my-celeste-level-reloads";
const MAX = 2;
const HOUR = 3600_000;
// screens that end by themselves (LevelEnter can show a card that waits for a key)
const LOADING = new Set(["LevelLoader", "LevelExit", "LevelExitToLobby", "OverworldLoader"]);
const LOAD_MS = 90_000; // a level or lobby still loading
const FROZEN_MS = 45_000; // no frame drawn while loading or just after

function count(): number {
	try {
		const s = JSON.parse(sessionStorage.getItem(KEY) || "null");
		return s && Date.now() - s.t < HOUR ? Number(s.n) || 0 : 0;
	} catch {
		return 0;
	}
}
function setCount(n: number) {
	try {
		if (n) sessionStorage.setItem(KEY, JSON.stringify({ n, t: Date.now() }));
		else sessionStorage.removeItem(KEY);
	} catch {}
}

const place = (s: Scene) => s.map.split("/").pop() || "level";

export function guardLevels(scene: () => Scene) {
	const q = new URLSearchParams(location.search);
	const testing = /^test/.test(q.get("mods") || "");
	// test links only: ?levelwait=20 (seconds), ?levelfake=1 (every level "never loads")
	const loadMs = testing && Number(q.get("levelwait")) ? Number(q.get("levelwait")) * 1000 : LOAD_MS;
	const fake = testing && q.has("levelfake");

	let name = "";
	let inScene = 0; // time on this screen with the tab in front
	let still = 0; // time without a new frame
	let frames = -1;
	let last = performance.now();
	let acted = false;
	let counted = count();

	if (counted) {
		show("The game got stuck, so it started again by itself. Open your file and press Continue to go back to your last save.");
		const mine = document.getElementById("my-celeste-startguard");
		setTimeout(() => mine?.remove(), 30_000);
	}

	const act = async (why: string, fatal: boolean) => {
		if (acted) return;
		acted = true;
		const s = scene();
		const msg = `${why} (${s.name} ${s.map}, ${Math.round(inScene / 1000)} s)`;
		// a frozen page cannot show a button that works, so that one always reloads
		if (counted >= MAX && !fatal) {
			console.log("[level] gave up: " + msg);
			report("autoreload", `level: gave up after ${MAX} reloads: ${msg}`);
			show(`${place(s)} does not load, also after ${MAX} automatic restarts. Your last save was not touched.`, true);
			setCount(0);
			flushNow();
			return;
		}
		counted++;
		setCount(counted);
		console.log("[level] reloading: " + msg);
		report("autoreload", `level: reload ${counted} of ${MAX}: ${msg}`);
		if (fatal) show("The game froze. Starting it again by itself...");
		else show(`The game got stuck loading ${place(s)}. Starting it again by itself (try ${counted} of ${MAX})...`);
		setTimeout(flushNow, 200);
		if (fatal) {
			// the page stops 3 s after this one
			setTimeout(() => reload(), 700);
			return;
		}
		const { syncNow } = await import("./savesync");
		await Promise.race([syncNow().catch(() => {}), new Promise((r) => setTimeout(r, 8000))]);
		setTimeout(() => reload(), 3000);
	};

	lineWatch.fn = (line) => {
		if (!line.startsWith("[level]") && FATAL.test(line)) act("the engine froze itself: " + line.slice(0, 200), true);
	};

	setInterval(() => {
		const now = performance.now();
		const passed = Math.min(now - last, 2000); // a sleeping computer does not count
		last = now;
		if (acted || document.hidden) return;
		const s = scene();
		const screen = fake && s.name === "Level" ? "LevelLoader" : s.name;
		if (screen !== name) {
			name = screen;
			inScene = 0;
			still = 0;
		}
		inScene += passed;
		still = s.frames === frames ? still + passed : 0;
		frames = s.frames;
		if (LOADING.has(name) && inScene > loadMs) act("still loading", false);
		else if ((LOADING.has(name) || (name === "Level" && inScene < 120_000)) && still > FROZEN_MS) act("the game stopped drawing", false);
		// it loaded and has been running for a while: the next problem starts from zero
		else if (counted && name === "Level" && inScene > 10_000 && !still) setCount((counted = 0));
	}, 1000);
}
