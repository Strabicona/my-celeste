// "Rafa" controls switch (asked 9 Dec 2026). Changes the keyboard keys on the
// spot, mid-level, no restart (loader/Rafa.cs):
//   Jump: Space, V   Move: arrows   Climb: Z   Dash: X   Demo dash: C
// Switched from the start page (under the mod buttons), from the menu, or with
// F9 while playing. Remembered in this browser only; the saved game controls
// (shared by every link and computer) are never changed.
import { gameState, setRafaControls } from "./game/dotnet";

const KEY = "my-celeste-rafa";
function stored(): boolean {
	try {
		return localStorage.getItem(KEY) === "1";
	} catch {
		return false;
	}
}

export const rafa: Stateful<{ on: boolean }> = $state({ on: stored() });

const note = document.createElement("div");
note.style.cssText =
	"position:fixed;left:50%;top:0.8rem;transform:translateX(-50%);z-index:97;display:none;padding:0.45rem 0.9rem;border-radius:0.5rem;background:rgba(0,0,0,0.8);color:#fff;font:700 1rem system-ui,sans-serif;pointer-events:none;";
document.body.append(note);
let hideAt = 0;
function show(text: string) {
	note.textContent = text;
	note.style.display = "block";
	hideAt = performance.now() + 2000;
	setTimeout(() => {
		if (performance.now() >= hideAt) note.style.display = "none";
	}, 2100);
}

async function apply(announce: boolean) {
	if (!gameState.playing) return;
	const r = await setRafaControls(rafa.on);
	console.log("[rafa] " + r);
	if (announce) show(rafa.on ? "Rafa controls ON" : "Rafa controls OFF (your own keys)");
}

export function setRafa(on: boolean) {
	rafa.on = on;
	try {
		localStorage.setItem(KEY, on ? "1" : "0");
	} catch {}
	apply(true);
}

export function toggleRafa() {
	setRafa(!rafa.on);
}

// when the game finishes starting, put Rafa's keys on if the switch is on
window.addEventListener("my-celeste-game-started", () => {
	if (rafa.on) apply(true);
});

window.addEventListener("keydown", (e) => {
	if (e.code === "F9" && gameState.playing && !e.repeat) {
		e.preventDefault();
		toggleRafa();
	}
});

if (/^test/.test(new URLSearchParams(location.search).get("mods") || ""))
	Object.assign(((globalThis as any).__myCeleste ||= {}), { rafa: (on: boolean) => setRafaControls(on), rafaInputs: () => (globalThis as any).__rafaInputs?.() });
