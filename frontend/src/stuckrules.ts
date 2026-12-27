// Is a start stuck? (23 Dec 2026). Decided only from what the game prints
// between Play and the title screen, so it can be replayed on recorded starts.
//
// Two signs, both measured on 50 recorded starts:
// - an engine crash or code-change freeze is printed and then the game says
//   nothing more for 30 s (3 minutes while the mods still load: one start
//   printed a crash there, was quiet for a while and went on fine)
// - after "BEGIN LOAD", two "[gc] last minute" lines in a row with almost no
//   memory used. Starts that worked never used less than 241 MB in a minute;
//   stuck ones use 0-59 MB.
// - the engine finds its own state broken and prints a thread dump. It then
//   kills itself 3 s later and the page stops answering, so this one has to be
//   acted on at once (24 Dec 2026: waiting for silence never got a chance on
//   his PC). Never seen in a start that worked.
export const FATAL = /mono-threads-state-machine\.c|, thread handle : |forcing abort \d+ms/;
const CRASH = /RuntimeError|worker sent an error|TryStrategies|RunOneFrame\(\) Failed/;
// lines that come from the page or the memory watcher, not from the loading game
const NOT_GAME = /^\[(gc|saves|files|DOM|away|session|dreamland\.js|frames|autosave|stuck|level|0x)|MONO_WASM|^\s+at |thread handle|^\s*$/;
const SILENT_MS = 30_000;
const SILENT_MODS_MS = 180_000;
const LOW_MB = 60;

export class StuckRules {
	private lastGameLine = 0;
	private crash = "";
	private loading = false;
	private low = 0;
	private wentOn = 0; // game lines seen after the crash
	done = false; // reached the title (or the game is restarting by itself)

	constructor(now: number) {
		this.lastGameLine = now;
	}

	line(text: string, now: number): string {
		if (this.done) return "";
		if (/^\[slim\] (on:|off|failed|restart|title screen never came)/.test(text)) {
			this.done = true;
			return "";
		}
		if (FATAL.test(text)) return "the engine froze itself: " + text.slice(0, 200);
		if (CRASH.test(text)) {
			this.crash ||= text.slice(0, 200);
			this.wentOn = 0;
			// the silence is counted from the crash
			this.lastGameLine = now;
			return "";
		}
		const m = /^\[gc\] last minute: (-?\d+) MB/.exec(text);
		if (m) {
			this.low = this.loading && Number(m[1]) < LOW_MB ? this.low + 1 : 0;
			return this.low >= 2 ? "nothing loaded for 2 minutes" : "";
		}
		if (NOT_GAME.test(text)) return "";
		if (text.startsWith("BEGIN LOAD")) this.loading = true;
		this.lastGameLine = now;
		this.low = 0;
		// the game carried on after the crash: it was harmless
		if (this.crash && ++this.wentOn >= 5) this.crash = "";
		return "";
	}

	tick(now: number): string {
		if (this.done || !this.crash) return "";
		return now - this.lastGameLine > (this.loading ? SILENT_MS : SILENT_MODS_MS) ? "the engine crashed: " + this.crash : "";
	}
}
