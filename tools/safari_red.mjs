// Can this Mac's Safari show a picture drawn by a background thread at all?
import fs from "node:fs";
import { openSafari, sleep } from "./safari.mjs";
fs.mkdirSync("results", { recursive: true });
const s = await openSafari();
await s.go("https://strabicona.github.io/my-celeste/?mods=test");
await sleep(9000);
for (const [name, kind, how, opts] of [
	["2d-raf", "2d", "raf", {}],
	["gl-raf", "webgl2", "raf", {}],
	["gl-timer", "webgl2", "timer", {}],
	["gl-game", "webgl2", "raf", { alpha: true, depth: true, stencil: true, antialias: false, premultipliedAlpha: true, preserveDrawingBuffer: false, powerPreference: "high-performance" }],
	["page-gl", "webgl2", "page", {}],
]) {
	await s.run(
		(kind, how, opts) => {
			window.__drawn = "-";
			document.body.innerHTML = '<canvas id="c" width="640" height="360" style="position:fixed;left:200px;top:200px;width:640px;height:360px"></canvas>';
			document.body.style.background = "white";
			const c = document.getElementById("c");
			const code = `(${(self, kind, how, opts) => {
				const go = (c) => {
					const g = c.getContext(kind, opts);
					let n = 0;
					if (how !== "page") setInterval(() => self.postMessage(n), 500);
					const draw = () => {
						n++;
						if (kind === "2d") (g.fillStyle = "red"), g.fillRect(0, 0, 640, 360);
						else g.clearColor(1, 0, 0, 1), g.clear(g.COLOR_BUFFER_BIT);
						if (how === "timer") setTimeout(draw, 16);
						else self.requestAnimationFrame(draw);
					};
					draw();
				};
				if (how === "page") go(self.__c);
				else self.onmessage = (e) => go(e.data);
			}})`;
			if (how === "page") {
				window.__c = c;
				(0, eval)(code)(window, kind, how, opts);
			} else {
				const w = new Worker(URL.createObjectURL(new Blob([`${code}(self, ${JSON.stringify(kind)}, ${JSON.stringify(how)}, ${JSON.stringify(opts)})`])));
				window.__drawn = -1;
				w.onmessage = (e) => (window.__drawn = e.data);
				w.onerror = (e) => (window.__drawn = "error " + e.message);
				const o = c.transferControlToOffscreen();
				w.postMessage(o, [o]);
			}
		},
		kind,
		how,
		opts
	);
	await sleep(4000);
	const px = await s.run(() => {
		const t = document.createElement("canvas");
		t.width = t.height = 8;
		const g = t.getContext("2d");
		g.drawImage(document.getElementById("c"), 0, 0, 8, 8);
		return [...g.getImageData(4, 4, 1, 1).data].join(",") + " drawn " + window.__drawn;
	});
	console.log(name, "page reads", px);
	await s.shot(`results/${name}.png`);
}
await s.close();
process.exit(0);
