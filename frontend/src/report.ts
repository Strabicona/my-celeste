// Sends this page's errors to the site's cloud storage (added 8 Nov 2026), so a
// problem on a phone can be read there without copying anything off the screen.
// Sent in small batches; never more than 40 error entries per page load
// (health samples are separate and do not count).
import { profile } from "./profile";

type Entry = { time: string; step: string; message: string; device: string; link: string; build: string };

// which version of the site this page is (shown on the loading screen too)
export const BUILD = (import.meta.env.VITE_BUILD_ID || "dev").slice(0, 7);

const queue: Entry[] = [];
let sent = 0;
let timer: ReturnType<typeof setTimeout> | null = null;
const MAX = 40;

const device = () => {
	const nav = navigator as any;
	const mem = nav.deviceMemory ? ` mem=${nav.deviceMemory}GB` : "";
	return navigator.userAgent.slice(0, 220) + mem;
};

function text(e: unknown): string {
	if (e instanceof Error) return `${e.name}: ${e.message}\n${(e.stack || "").slice(0, 1500)}`;
	if (typeof e === "string") return e;
	try {
		return JSON.stringify(e);
	} catch {
		return String(e);
	}
}

// send everything now (the page is about to reload or freeze)
export function flushNow() {
	flushDump();
	// kept here too, in case the page goes before they are sent
	try {
		localStorage.setItem(HELD_KEY, JSON.stringify(queue.slice(-300)));
	} catch {}
	flush();
}

async function flush() {
	timer = null;
	if (!queue.length) return;
	const entries = queue.splice(0, queue.length);
	try {
		const { call } = await import("./cloud");
		await call("report", {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ entries }),
			// no keepalive: on the GitHub address a keepalive request reaches
			// the cloud without the key, which locked the page (28 Nov 2026);
			// unsent reports are held and resent anyway
		});
		try {
			localStorage.removeItem(HELD_KEY);
		} catch {}
	} catch {
		// offline or locked: keep them and try again later (27 Nov 2026; they
		// used to be dropped, which hid why saves were failing)
		queue.unshift(...entries.slice(-300));
		queue.splice(300);
		try {
			localStorage.setItem(HELD_KEY, JSON.stringify(queue));
		} catch {}
		if (!timer) timer = setTimeout(flush, 30000);
	}
}

// reports held back by an earlier page (offline or locked then)
const HELD_KEY = "my-celeste-held-reports";
try {
	const held = JSON.parse(localStorage.getItem(HELD_KEY) || "[]");
	if (Array.isArray(held) && held.length) {
		queue.push(...held.slice(-300));
		setTimeout(() => {
			if (!timer) timer = setTimeout(flush, 100);
		}, 5000);
	}
} catch {}

// save problems have their own, larger budget: the general one (40) is used up
// by the startup messages, which hid every "sync failed" (found 19 Nov 2026)
let savesSent = 0;
// so do the [level] lines: what the game does between two places (27 Dec
// 2026: the budget was used up when a lobby did not load)
let levelsSent = 0;
export function report(step: string, e: unknown) {
	const important = step === "saves" || /\[saves\]|sync failed/.test(text(e).slice(0, 200));
	if (important) {
		if (savesSent >= 300) return;
		savesSent++;
	} else if (step === "level" || step === "autoreload") {
		if (levelsSent >= 300) return;
		levelsSent++;
	} else if (step !== "health") {
		if (sent >= MAX) return;
		sent++;
	}
	queue.push({
		time: new Date().toISOString(),
		step,
		message: text(e).slice(0, 3000),
		device: device(),
		link: profile?.id ?? "none",
		build: BUILD,
	});
	if (!timer) timer = setTimeout(flush, 1500);
}

// a thread dump (the game printing where it is stuck, one line at a time)
// goes up as ONE entry with all its lines (20 Dec 2026: the 40-entry budget
// cut dumps after 12 lines, hiding which mod froze the game)
let dump: string[] | null = null;
let dumpTimer: ReturnType<typeof setTimeout> | undefined;
let dumpsSent = 0;
const DUMP_LINE = /^\s+at |^"<unnamed thread>"|^".*" tid=0x|thread handle :|^\s*$/;
function dumpLine(line: string): boolean {
	const starts = /tid=0x[0-9a-f]+ .*thread handle/.test(line);
	if (!dump && !starts) return false;
	if (dump && !starts && !DUMP_LINE.test(line)) {
		flushDump();
		return false;
	}
	(dump ||= []).push(line);
	clearTimeout(dumpTimer);
	dumpTimer = setTimeout(flushDump, 1500);
	return true;
}
function flushDump() {
	if (!dump) return;
	const lines = dump;
	dump = null;
	if (dumpsSent >= 20) return;
	dumpsSent++;
	queue.push({
		time: new Date().toISOString(),
		step: "dump",
		message: `[dump] ${lines.length} lines\n` + lines.join("\n").slice(0, 20000),
		device: device(),
		link: profile?.id ?? "none",
		build: BUILD,
	});
	if (!timer) timer = setTimeout(flush, 1500);
}

// startguard.ts listens here to every line printed until the title screen
export const lineWatch: { fn: ((line: string) => void) | null } = { fn: null };
// test links: the last lines, for a test browser that cannot read the console
const testLines: string[] | null = /^test/.test(new URLSearchParams(location.search).get("mods") || "") ? ((globalThis as any).__lines = []) : null;
const watched = (line: string) => {
	if (testLines && testLines.push(line.slice(0, 600)) > 4000) testLines.splice(0, 1000);
	try {
		lineWatch.fn?.(line);
	} catch {}
};

// anything the page or the game prints as an error
const original = console.error.bind(console);
console.error = (...args: unknown[]) => {
	original(...args);
	try {
		const line = args.map(text).join(" ");
		watched(line);
		if (dumpLine(line)) return;
		report("console", line);
	} catch {}
};
// the game prints some of its errors as ordinary lines ("error init()!")
const ERRORISH = /error|exception|fail/i;
for (const level of ["log", "warn", "info"] as const) {
	const orig = console[level].bind(console);
	console[level] = (...args: unknown[]) => {
		orig(...args);
		try {
			const line = args.map(text).join(" ");
			watched(line);
			if (line.startsWith("[level]")) {
				report("level", line);
				return;
			}
			// past the title screen the start's messages no longer count
			if (line.startsWith("[slim] on:")) sent = 0;
			// clean-ups show a small note on screen (cleanup.ts)
			if (dumpLine(line)) return;
			if (line.startsWith("[gc] clean-up")) window.dispatchEvent(new CustomEvent("my-celeste-cleanup", { detail: line }));
			// the once-a-minute memory lines go with the health samples, so they
			// never push errors out of the list
			if (line.startsWith("[gc] last minute") || line.startsWith("[gc] clean-up at")) {
				report("health", line);
				return;
			}
			if ((ERRORISH.test(line) && !line.startsWith("[saves]")) || line.startsWith("[away]") || line.startsWith("[frames]") || line.startsWith("[autosave]") || line.startsWith("[mods]") || line.startsWith("[gc]") || line.startsWith("[slim]") || line.startsWith("[session]") || line.startsWith("[wipe]") || line.startsWith("[test]") || line.startsWith("[gravity]"))
				report("console." + level, line);
		} catch {}
	};
}
addEventListener("error", (e) => {
	const what = (e as ErrorEvent).error || (e as ErrorEvent).message;
	watched(text(what));
	report("page", what);
});
addEventListener("unhandledrejection", (e) => {
	watched(text((e as PromiseRejectionEvent).reason));
	report("promise", (e as PromiseRejectionEvent).reason);
});
addEventListener("pagehide", () => flush());
