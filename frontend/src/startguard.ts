// A start that crashes or gets stuck before the title screen reloads the page
// by itself (asked 23 Dec 2026): at most 2 times in a row, with a note on
// screen saying why. After the title screen this is off for good, so it can
// never interrupt playing. What counts as stuck: stuckrules.ts.
import { report, lineWatch, flushNow } from "./report";
import { StuckRules } from "./stuckrules";

const KEY = "my-celeste-auto-reloads";
const GAVE_UP = KEY + "-gave-up";
const MAX_RELOADS = 2;
const HOUR = 3600_000;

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

let box: HTMLDivElement | null = null;
export function show(text: string, button = false) {
	box?.remove();
	box = document.createElement("div");
	box.id = "my-celeste-startguard";
	box.style.cssText =
		"position:fixed;left:50%;top:1.2rem;transform:translateX(-50%);z-index:2147483000;max-width:min(34rem,90vw);" +
		"padding:0.9rem 1.3rem;border-radius:0.7rem;background:rgba(0,0,0,0.88);color:#fff;" +
		"font:600 1.05rem system-ui,sans-serif;text-align:center;box-shadow:0 4px 24px rgba(0,0,0,0.5);";
	box.textContent = text;
	if (button) {
		const b = document.createElement("button");
		b.textContent = "Try again";
		b.style.cssText =
			"display:block;margin:0.8rem auto 0;font:inherit;padding:0.5rem 1.6rem;border-radius:0.6rem;border:0;background:#fff;color:#000;cursor:pointer;";
		b.onclick = () => {
			setCount(0);
			reload();
		};
		box.append(b);
	}
	document.body.append(box);
}

export function reload(play = true) {
	const u = new URL(location.href);
	if (play) u.searchParams.set("autoplay", "1");
	else u.searchParams.set("again", String(Date.now()));
	// replace() keeps the #key part, like the other restarts
	location.replace(u.toString());
}

const gaveUpText = `The game did not start, also after ${MAX_RELOADS} automatic restarts. Your saves were not touched.`;

// the last start froze for good and the page was reloaded only to say so
try {
	if (sessionStorage.getItem(GAVE_UP)) {
		sessionStorage.removeItem(GAVE_UP);
		const u = new URL(location.href);
		u.searchParams.delete("again");
		history.replaceState(null, "", u.toString());
		show(gaveUpText, true);
	}
} catch {}

export function guardStart() {
	box?.remove();
	// time with the tab in front; a hidden tab loads slowly and proves nothing
	let clock = 0;
	let hiddenAt = -Infinity;
	let last = performance.now();
	let acted = false;
	const rules = new StuckRules(0);
	const used = count();
	// the note before a reload can be very short, so say it again here
	if (used) {
		show(`The last start broke while loading, so the game started again by itself (try ${used} of ${MAX_RELOADS}).`);
		const mine = box;
		setTimeout(() => mine?.remove(), 15_000);
	}

	// test links only: ?guardtest=crash, hang or freeze breaks every start on purpose,
	// crash1, hang1 or freeze1 only the first one
	const q = new URLSearchParams(location.search);
	const want = /^test/.test(q.get("mods") || "") ? q.get("guardtest") || "" : "";
	const fake = want && !(want.endsWith("1") && used > 0) ? want.replace("1", "") : "";
	let faking = false;

	const stop = () => {
		clearInterval(timer);
		lineWatch.fn = null;
	};
	const trouble = (why: string) => {
		if (!why || acted) return;
		acted = true;
		// the page itself stops 3 s after this one: be gone before that
		const fatal = why.startsWith("the engine froze itself");
		if (used < MAX_RELOADS) {
			setCount(used + 1);
			const what = why.startsWith("the engine crashed") ? "crashed" : "got stuck";
			show(`The game ${what} while loading. Starting it again by itself (try ${used + 1} of ${MAX_RELOADS})...`);
			const msg = `reload ${used + 1} of ${MAX_RELOADS} after ${Math.round(clock / 1000)} s: ${why}`;
			console.log("[stuck] " + msg);
			report("autoreload", msg);
			stop();
			if (fatal) setTimeout(flushNow, 200);
			setTimeout(() => reload(), fatal ? 700 : 5000); // time to read it, and for the report to go out
		} else {
			show(gaveUpText, true);
			console.log("[stuck] gave up: " + why);
			report("autoreload", `gave up after ${MAX_RELOADS} reloads: ${why}`);
			if (fatal) {
				// "Try again" would not work on a frozen page: show it on a fresh one
				setCount(0);
				try {
					sessionStorage.setItem(GAVE_UP, "1");
				} catch {}
				stop();
				setTimeout(flushNow, 200);
				setTimeout(() => reload(false), 700);
				return;
			}
			// keep listening: if it gets to the title after all, the note goes away
		}
	};
	const line = (text: string) => {
		if (faking || text.startsWith("[stuck]")) return;
		if (fake && text.startsWith("BEGIN LOAD")) {
			rules.line(text, clock);
			faking = true;
			if (fake === "freeze") {
				// what the engine does: a thread dump, and 3 s later the page is dead
				setTimeout(() => {
					for (;;);
				}, 3000);
				trouble(rules.line('"<unnamed thread>" tid=0x1 this=0x1 , thread handle : 0x1, state : not waiting', clock));
			} else if (fake === "crash") rules.line("RuntimeError: pretend crash (guardtest)", clock);
			else {
				rules.line("[gc] last minute: 0 MB", clock);
				trouble(rules.line("[gc] last minute: 0 MB", clock));
			}
			return;
		}
		// a quiet minute only counts if the tab was in front all of it
		if (text.startsWith("[gc] last minute") && clock - hiddenAt < 65_000) return;
		const why = rules.line(text, clock);
		if (rules.done) {
			stop();
			setCount(0);
			box?.remove();
			if (used) report("autoreload", `reached the title after ${used} automatic reload${used > 1 ? "s" : ""}`);
			return;
		}
		trouble(why);
	};
	const timer = setInterval(() => {
		const now = performance.now();
		const passed = Math.min(now - last, 2000); // a sleeping computer does not count
		last = now;
		if (document.hidden) {
			hiddenAt = clock;
			return;
		}
		clock += passed;
		trouble(rules.tick(clock));
	}, 1000);
	lineWatch.fn = line;
}
