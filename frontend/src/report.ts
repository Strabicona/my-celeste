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
export function report(step: string, e: unknown) {
	const important = step === "saves" || /\[saves\]|sync failed/.test(text(e).slice(0, 200));
	if (important) {
		if (savesSent >= 300) return;
		savesSent++;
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

// anything the page or the game prints as an error
const original = console.error.bind(console);
console.error = (...args: unknown[]) => {
	original(...args);
	try {
		report("console", args.map(text).join(" "));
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
			// clean-ups show a small note on screen (cleanup.ts)
			if (line.startsWith("[gc] clean-up")) window.dispatchEvent(new CustomEvent("my-celeste-cleanup", { detail: line }));
			// the once-a-minute memory lines go with the health samples, so they
			// never push errors out of the list
			if (line.startsWith("[gc] last minute") || line.startsWith("[gc] clean-up at")) {
				report("health", line);
				return;
			}
			if ((ERRORISH.test(line) && !line.startsWith("[saves]")) || line.startsWith("[away]") || line.startsWith("[frames]") || line.startsWith("[autosave]") || line.startsWith("[mods]") || line.startsWith("[gc]") || line.startsWith("[slim]") || line.startsWith("[session]") || line.startsWith("[wipe]") || line.startsWith("[test]"))
				report("console." + level, line);
		} catch {}
	};
}
addEventListener("error", (e) => report("page", (e as ErrorEvent).error || (e as ErrorEvent).message));
addEventListener("unhandledrejection", (e) => report("promise", (e as PromiseRejectionEvent).reason));
addEventListener("pagehide", () => flush());
