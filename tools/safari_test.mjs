// 27 Dec 2026: the Advanced lobby did not load in Safari after leaving Roborb.
// Plays exactly that on the hidden test link (throwaway saves "tsj~"), a few
// times over, and says how long every step took.
import fs from "node:fs";
import { autopsy, openSafari, sleep } from "./safari.mjs";

const BASE = process.env.MY_CELESTE_URL || "https://my-celeste.pages.dev";
const PASSWORD = process.env.SITE_PASSWORD;
const CYCLES = Number(process.env.CYCLES || 4);
const LOBBY = "StrawberryJam2021/0-Lobbies/3-Advanced";
const MAPS = ["StrawberryJam2021/3-Advanced/Roborb", "StrawberryJam2021/3-Advanced/Vamp"];
const OUT = "results";
fs.mkdirSync(OUT, { recursive: true });
const log = (...a) => {
	const line = `[${new Date().toISOString().slice(11, 19)}] ${a.join(" ")}`;
	console.log(line);
	fs.appendFileSync(`${OUT}/log.txt`, line + "\n");
};

const s = await openSafari();
log("Safari", s.version);
await s.go(BASE + "/");
if (await s.run(() => !!document.querySelector('input[name="password"]'))) {
	await s.run((p) => {
		document.querySelector('input[name="password"]').value = p;
		setTimeout(() => document.querySelector('button[type="submit"]').click(), 100);
	}, PASSWORD);
	await sleep(5000);
	log("logged in");
}
await s.go(`${BASE}/?mods=testsj&autoplay=1${process.env.EXTRA || ""}`);

let answered = Date.now();
let looked = 0;
async function look() {
	try {
		const r = await s.run(() => {
			const lines = (globalThis.__lines || []).splice(0);
			const m = globalThis.__myCeleste;
			const box = document.querySelector("form.step input[type=password]");
			return { lines, box: !!box, scene: m?.sceneInfo ? { ...m.sceneInfo() } : null, fps: m?.frameInfo?.fps, hidden: document.hidden, note: document.querySelector("#my-celeste-startguard")?.textContent, page: document.body?.innerText?.slice(0, 160).replace(/\s+/g, " ") };
		});
		answered = Date.now();
		for (const l of r.lines) {
			fs.appendFileSync(`${OUT}/console.txt`, l + "\n");
			if (/^\[(level|slim|test|stuck|gravity|gc\] (breaks|settings))|LOAD:|DISPLAYED|RuntimeError|thread handle|out of memory|error init|Exception:|WebGL|context/i.test(l)) log("  game:", l.slice(0, 330));
		}
		if (r.box) {
			await s.run((p) => {
				const b = document.querySelector("form.step input[type=password]");
				Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set.call(b, p);
				b.dispatchEvent(new Event("input", { bubbles: true }));
				b.dispatchEvent(new Event("change", { bubbles: true }));
				b.form.requestSubmit();
			}, PASSWORD);
			log("entered the game password");
		}
		return r;
	} catch (e) {
		if (Date.now() - answered > 20000) log("page does not answer:", String(e.message).slice(0, 160));
		if (Date.now() - answered > 60000 && looked < 2) log("what it is doing:\n" + autopsy(OUT, "stuck" + ++looked));
		if (Date.now() - answered > 300000) {
			log("GIVING UP: the whole page is stuck");
			await s.close();
			process.exit(0);
		}
		return null;
	}
}
async function until(what, test, seconds) {
	const t0 = Date.now();
	let note = 0;
	for (;;) {
		const r = await look();
		if (r && test(r)) return Math.round((Date.now() - t0) / 1000);
		if (Date.now() - t0 > seconds * 1000) {
			log("NEVER:", what, JSON.stringify(r && { ...r, lines: 0 }));
			return -1;
		}
		if (Date.now() - note > 60000) {
			note = Date.now();
			log("waiting for", what, JSON.stringify(r && { ...r, lines: 0 }));
		}
		await sleep(1500);
	}
}

let title = false;
const atTitle = (r) => (title ||= r.lines.some((l) => /^\[slim\] (on:|off|failed)/.test(l)));
const results = [];
const first = await until("title screen", atTitle, 7200);
log("title after", first, "s");
await sleep(10000);
await s.shot(`${OUT}/title.png`);
if (first >= 0)
	for (let i = 0; i < CYCLES; i++) {
		const map = MAPS[i % 2];
		await s.run((m) => globalThis.__myCeleste.load(m), map).catch((e) => log("load:", e.message));
		await sleep(1000);
		const a = await until(map, (r) => r.scene?.name === "Level" && r.scene.map === map, 240);
		for (let k = 0; k < 6; k++) {
			await s.key("s").catch(() => {});
			await sleep(3000);
			await look();
		}
		await s.shot(`${OUT}/${i}-map.png`);
		await s.run((l) => globalThis.__myCeleste.back(l), LOBBY).catch((e) => log("back:", e.message));
		await sleep(1000);
		const b = await until("lobby", (r) => r.scene?.name === "Level" && r.scene.map === LOBBY, 240);
		for (let k = 0; k < 4; k++) {
			await s.key("s").catch(() => {});
			await sleep(3000);
			await look();
		}
		await s.shot(`${OUT}/${i}-lobby.png`);
		const r = { map, enterS: a, lobbyS: b, state: (await look())?.scene };
		results.push(r);
		log("CYCLE", i + 1, JSON.stringify(r));
		fs.writeFileSync(`${OUT}/results.json`, JSON.stringify(results, null, 1));
		if (b < 0 || a < 0) break;
	}
// what a stuck level turns into (levelguard.ts)
if (results.some((r) => r.lobbyS < 0) || /levelfake/.test(process.env.EXTRA || "")) {
	title = false;
	log("after the reload, title again after", await until("title after the reload", atTitle, 900), "s");
	await s.shot(`${OUT}/after.png`);
}
await s.close();
process.exit(0);
