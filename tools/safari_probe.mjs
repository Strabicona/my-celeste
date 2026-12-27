import { openSafari, sleep } from "./safari.mjs";
import fs from "node:fs";
fs.mkdirSync("results", { recursive: true });
const s = await openSafari();
console.log("Safari", s.version);
await s.go("https://strabicona.github.io/my-celeste/?mods=testsj");
await sleep(15000);
console.log(
	JSON.stringify(
		await s.run(async () => {
			const o = { ua: navigator.userAgent, isolated: crossOriginIsolated, hidden: document.hidden, focus: document.hasFocus(), text: document.body.innerText.slice(0, 300) };
			try {
				const d = await navigator.storage.getDirectory();
				const f = await d.getFileHandle("probe", { create: true });
				const w = await f.createWritable();
				await w.write(new Uint8Array(5e6));
				await w.close();
				o.files = (await f.getFile()).size;
			} catch (e) {
				o.files = String(e);
			}
			try {
				o.room = await navigator.storage.estimate();
			} catch (e) {
				o.room = String(e);
			}
			const gl = new OffscreenCanvas(8, 8).getContext("webgl2");
			o.gl = gl ? gl.getParameter(gl.RENDERER) : "none";
			return o;
		}),
		null,
		1
	)
);
await s.shot("results/probe.png");
await s.close();
