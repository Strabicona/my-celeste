// Drives the real Safari on a GitHub Mac (27 Dec 2026), through safaridriver's
// plain web protocol (no packages needed). Used by safari_test.mjs.
import { spawn, execSync } from "node:child_process";
import fs from "node:fs";

export const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

export async function openSafari() {
	const driver = spawn("safaridriver", ["-p", "4555"], { stdio: "inherit" });
	await sleep(3000);
	const call = async (method, path, body) => {
		const r = await fetch("http://localhost:4555" + path, {
			method,
			headers: { "Content-Type": "application/json" },
			body: body === undefined ? undefined : JSON.stringify(body),
			signal: AbortSignal.timeout(120000),
		});
		const j = await r.json();
		if (j.value?.error) throw new Error(`${j.value.error}: ${j.value.message}`);
		return j.value;
	};
	const s = await call("POST", "/session", { capabilities: { alwaysMatch: { browserName: "safari" } } });
	const base = "/session/" + s.sessionId;
	await call("POST", base + "/timeouts", { script: 60000, pageLoad: 90000 });
	await call("POST", base + "/window/rect", { x: 0, y: 30, width: 1280, height: 800 }).catch(() => {});
	return {
		version: s.capabilities.browserVersion,
		go: (url) => call("POST", base + "/url", { url }),
		// fn runs in the page and may be async
		run: async (fn, ...args) => {
			const r = await call("POST", base + "/execute/async", {
				script: `const done = arguments[arguments.length - 1], a = Array.from(arguments).slice(0, -1);
				Promise.resolve().then(() => (${fn})(...a)).then((v) => done({ v }), (e) => done({ e: String(e && e.stack || e) }));`,
				args,
			});
			if (r?.e) throw new Error(r.e);
			return r?.v;
		},
		key: (k) => call("POST", base + "/actions", { actions: [{ type: "key", id: "k", actions: [{ type: "keyDown", value: k }, { type: "pause", duration: 80 }, { type: "keyUp", value: k }] }] }),
		shot: async (file) => {
			try {
				fs.writeFileSync(file, Buffer.from(await call("GET", base + "/screenshot"), "base64"));
			} catch (e) {
				console.log("no page picture:", e.message);
			}
			try {
				execSync(`screencapture -x ${file.replace(".png", "-screen.png")}`);
			} catch {}
		},
		close: async () => {
			await call("DELETE", base).catch(() => {});
			driver.kill();
		},
	};
}
