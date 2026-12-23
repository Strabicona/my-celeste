// A start that crashes or gets stuck before the title screen reloads the page
// by itself (asked 23 Dec 2026): at most 2 times in a row, with a note on
// screen saying why. After the title screen this is off for good, so it can
// never interrupt playing. What counts as stuck: stuckrules.ts.
import { report, lineWatch } from "./report";
import { StuckRules } from "./stuckrules";

const KEY = "my-celeste-auto-reloads";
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
function show(text: string, button = false) {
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

function reload() {
	const u = new URL(location.href);
	u.searchParams.set("autoplay", "1");
	// replace() keeps the #key part, like the other restarts
	location.replace(u.toString());
}

export function guardStart() {
	// time with the tab in front; a hidden tab loads slowly and proves nothing
	let clock = 0;
	let hiddenAt = -Infinity;
	let last = performance.now();
	let acted = false;
	const rules = new StuckRules(0);
	const used = count();

	// test links only: ?guardtest=crash or hang breaks every start on purpose,
	// crash1 or hang1 only the first one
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
		if (used < MAX_RELOADS) {
			setCount(used + 1);
			const what = why.startsWith("the engine crashed") ? "crashed" : "got stuck";
			show(`The game ${what} while loading. Starting it again by itself (try ${used + 1} of ${MAX_RELOADS})...`);
			const msg = `reload ${used + 1} of ${MAX_RELOADS} after ${Math.round(clock / 1000)} s: ${why}`;
			console.log("[stuck] " + msg);
			report("autoreload", msg);
			stop();
			setTimeout(reload, 5000); // time to read it, and for the report to go out
		} else {
			show(`The game did not start, also after ${MAX_RELOADS} automatic restarts. Your saves were not touched.`, true);
			console.log("[stuck] gave up: " + why);
			report("autoreload", `gave up after ${MAX_RELOADS} reloads: ${why}`);
			// keep listening: if it gets to the title after all, the note goes away
		}
	};
	const line = (text: string) => {
		if (faking || text.startsWith("[stuck]")) return;
		if (fake && text.startsWith("BEGIN LOAD")) {
			rules.line(text, clock);
			faking = true;
			if (fake === "crash") rules.line("RuntimeError: pretend crash (guardtest)", clock);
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
