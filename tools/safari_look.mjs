// Does the picture show in Safari? Starts the small test link on each address
// (MY_CELESTE_URL, comma-separated) and looks at the page and at the game's canvas.
import fs from "node:fs";
import { openSafari, sleep } from "./safari.mjs";
fs.mkdirSync("results", { recursive: true });
const log = (...a) => (console.log(...a), fs.appendFileSync("results/log.txt", a.join(" ") + "\n"));
const look = () => {
	const c = document.querySelector("canvas#canvas");
	const o = { hidden: document.hidden, scroll: [scrollX, scrollY], size: [innerWidth, innerHeight], body: getComputedStyle(document.body).backgroundColor };
	const at = document.elementsFromPoint(innerWidth / 2, innerHeight / 2);
	o.middle = at.slice(0, 5).map((e) => `${e.tagName}#${e.id}.${String(e.className).slice(0, 40)} ${getComputedStyle(e).backgroundColor} op ${getComputedStyle(e).opacity}`);
	if (c) {
		o.canvas = { ...JSON.parse(JSON.stringify(c.getBoundingClientRect())), w: c.width, h: c.height, vis: getComputedStyle(c).visibility };
		try {
			const t = document.createElement("canvas");
			t.width = 64;
			t.height = 36;
			const g = t.getContext("2d");
			g.drawImage(c, 0, 0, 64, 36);
			const d = g.getImageData(0, 0, 64, 36).data;
			const seen = new Set();
			let sum = 0;
			for (let i = 0; i < d.length; i += 4) seen.add(`${d[i]},${d[i + 1]},${d[i + 2]},${d[i + 3]}`), (sum += d[i] + d[i + 1] + d[i + 2]);
			o.canvasColours = seen.size;
			o.canvasBrightness = Math.round(sum / (d.length / 4) / 3);
			o.example = [...seen].slice(0, 6);
		} catch (e) {
			o.canvasColours = String(e);
		}
	}
	o.scene = globalThis.__myCeleste?.sceneInfo?.();
	o.fps = globalThis.__myCeleste?.frameInfo?.fps;
	o.text = document.body.innerText.slice(0, 120).replace(/\s+/g, " ");
	return o;
};
const s = await openSafari();
let n = 0;
for (const base of process.env.MY_CELESTE_URL.split(",")) {
	n++;
	log("=====", base);
	await s.go(base + "/");
	await s.run((p) => {
		const i = document.querySelector('input[name="password"]');
		if (!i) return;
		i.value = p;
		setTimeout(() => document.querySelector('button[type="submit"]').click(), 100);
	}, process.env.SITE_PASSWORD);
	await sleep(6000);
	await s.shot(`results/${n}-before.png`);
	await s.go(base + "/?mods=test&autoplay=1");
	const t0 = Date.now();
	let ready = 0;
	while (Date.now() - t0 < 1200_000) {
		await sleep(10000);
		try {
			await s.run((p) => {
				const b = document.querySelector("form.step input[type=password]");
				if (!b) return;
				Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set.call(b, p);
				b.dispatchEvent(new Event("input", { bubbles: true }));
				b.dispatchEvent(new Event("change", { bubbles: true }));
				b.form.requestSubmit();
			}, process.env.SITE_PASSWORD);
			const o = await s.run(look);
			// what the page holds, once: every visible part over the middle
			if (o.text.includes("Checking") && Date.now() - t0 > 120000) {
				log("cannot get past the password here");
				break;
			}
			if (ready % 4 === 1 || (Date.now() - t0) % 60000 < 11000) log(Math.round((Date.now() - t0) / 1000), "s", JSON.stringify(o));
			if (o.fps > 0 && o.scene?.managedMB > 0) ready++;
			if (ready === 1 || ready === 6 || ready === 12) await s.shot(`results/${n}-ready${ready}.png`);
			if (ready >= 12) break;
		} catch (e) {
			log("no answer:", String(e.message).slice(0, 200));
		}
	}
}
await s.close();
process.exit(0);
