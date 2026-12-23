// Start-up timing (22 Dec 2026). Opens the hidden test link (?mods=testsj,
// throwaway saves), lets it download and prepare once, then closes Chrome
// completely and starts it again a few times, timing each stage until the
// title screen. If the build has the small map copies (loader/SlimCache.cs), it
// also checks that every map's totals match a start that reads all maps in full.
import puppeteer from "puppeteer-core";
import fs from "node:fs";
import path from "node:path";

const BASE = process.env.MY_CELESTE_URL || "https://my-celeste.pages.dev";
const PASSWORD = process.env.SITE_PASSWORD;
if (!PASSWORD) throw new Error("SITE_PASSWORD is missing");
const OUT = "results";
let PROFILE = "/tmp/chrome-profile";
fs.mkdirSync(OUT, { recursive: true });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const log = (...a) => {
	const line = `[${new Date().toISOString().slice(11, 19)}] ${a.join(" ")}`;
	console.log(line);
	fs.appendFileSync(`${OUT}/log.txt`, line + "\n");
};
const MAP = "StrawberryJam2021/2-Intermediate/thebreadstick1";
const STAGES = [
	["engine asked", /^\[gc\] settings/],
	["engine ready", /^CelesteWasm on|CustomCeleste/],
	["mods loaded", /Failed watching folder/],
	["graphics", /^GAME DISPLAYED/],
	["maps loaded", /LEVELS LOAD:/],
	["title", /^\[slim\] (on:|off|failed)/],
];

let browser, page, lines;
async function open() {
	browser = await puppeteer.launch({
		executablePath: process.env.CHROME || "/usr/bin/google-chrome",
		headless: false,
		userDataDir: PROFILE,
		protocolTimeout: 900000,
		args: ["--no-sandbox", "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--ignore-gpu-blocklist", "--autoplay-policy=no-user-gesture-required", "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--disable-backgrounding-occluded-windows", "--window-size=1280,800"],
		defaultViewport: { width: 1280, height: 800 },
	});
	page = await browser.newPage();
	page.on("pageerror", (e) => log("page error:", String(e).slice(0, 300)));
	page.on("console", (m) => {
		const t = m.text();
		lines.push([Date.now(), t]);
		fs.appendFileSync(`${OUT}/console.txt`, t + "\n");
		if (/^\[(slim|gc)\]|^\[saves\] \d|LOAD:|DISPLAYED|went wrong|failed to|TryStrategies/i.test(t)) log("  ", t.slice(0, 260));
	});
}
function cacheSize() {
	let n = 0;
	const walk = (d) => {
		for (const e of fs.readdirSync(d, { withFileTypes: true })) {
			const p = path.join(d, e.name);
			if (e.isDirectory()) walk(p);
			else if (p.includes("Code Cache") && p.includes("wasm")) n += fs.statSync(p).size;
		}
	};
	try { walk(PROFILE); } catch {}
	return Math.round(n / 1e6);
}
async function start(label, extra = "", timeoutS = 3600) {
	lines = [];
	const t0 = Date.now();
	await page.goto(`${base}/?mods=testsj&autoplay=1${extra}`, { waitUntil: "domcontentloaded" });
	if (await page.$('input[name="password"]')) {
		await page.type('input[name="password"]', PASSWORD);
		await Promise.all([page.waitForNavigation({ waitUntil: "domcontentloaded" }), page.click('button[type="submit"]')]);
		await page.goto(`${base}/?mods=testsj&autoplay=1${extra}`, { waitUntil: "domcontentloaded" });
	}
	while (Date.now() - t0 < timeoutS * 1000) {
		const box = await page.$("form.step input[type=password]").catch(() => null);
		if (box) {
			await box.type(PASSWORD).catch(() => {});
			await page.keyboard.press("Enter").catch(() => {});
			await sleep(3000);
		}
		if (lines.some(([, t]) => STAGES.at(-1)[1].test(t))) break;
		// a broken start reloads itself (startguard.ts); wait for that to work out
		if (lines.some(([, t]) => /\[stuck\] gave up/.test(t))) break;
		await sleep(1000);
	}
	const r = { label, crashed: lines.some(([, t]) => /RuntimeError|TryStrategies/.test(t)) };
	r.reloads = lines.filter(([, t]) => /\[stuck\] reload/.test(t)).map(([at, t]) => `${((at - t0) / 1000).toFixed(0)} s: ${t}`.slice(0, 250));
	if (r.crashed || r.reloads.length) log("CRASHED:", JSON.stringify(r.reloads));
	for (const [name, re] of STAGES) {
		const hit = lines.findLast(([, t]) => re.test(t));
		r[name] = hit ? +((hit[0] - t0) / 1000).toFixed(1) : null;
	}
	r.levels = lines.findLast(([, t]) => /LEVELS LOAD:/.test(t))?.[1];
	log("TIMES", JSON.stringify(r));
	await page.screenshot({ path: `${OUT}/${label.replace(" ", "-")}.png` }).catch(() => {});
	return r;
}
async function close() {
	await sleep(5000);
	await browser?.close().catch(() => {});
	await sleep(3000);
	log("compiled engine kept by Chrome:", cacheSize(), "MB");
}
const summary = () => page.evaluate(async () => await globalThis.__myCeleste.summary());

// several addresses (comma separated) are timed in turns on the same machine,
// each with its own Chrome profile
const SITES = BASE.split(",").map((url, i) => ({
	// "https://...#guardtest=crash1" adds that setting to the timed starts
	url: url.trim().split("#")[0],
	extra: url.includes("#") ? "&" + url.trim().split("#")[1] : "",
	id: "v" + i,
}));
let base = SITES[0].url;
const use = (site) => {
	base = site.url;
	PROFILE = "/tmp/chrome-profile-" + site.id;
};
const results = [];
const save = () => fs.writeFileSync(`${OUT}/results.json`, JSON.stringify(results, null, 1));
const STARTS = Number(process.env.STARTS || 3);
for (const site of SITES) {
	use(site);
	log("=====", site.id, site.url);
	try {
		await open();
		const r = await start(site.id + " prepare");
		results.push(r); save();
		await sleep(60000);
	} catch (e) { log("failed:", e.stack); }
	await close();
}
for (let i = 1; i <= STARTS; i++)
	for (const site of SITES) {
		use(site);
		try {
			await open();
			results.push(await start(`${site.id} start${i}`, site.extra, 1500)); save();
			await sleep(20000);
			if (i === STARTS && process.env.COMPARE === site.id) {
				const small = await summary();
				fs.writeFileSync(`${OUT}/summary-small.txt`, small);
				await page.evaluate(async (m) => await globalThis.__myCeleste.load(m), MAP);
				await sleep(60000);
				log("in a map:", JSON.stringify(await page.evaluate(() => globalThis.__myCeleste.sceneInfo())));
				log((await summary()).split("\n").find((l) => l.startsWith(MAP + "|0|")));
				await page.screenshot({ path: `${OUT}/in-map.png` }).catch(() => {});
				await close();
				await open();
				results.push(await start("full", "&slimcache=0", 900)); save();
				const full = await summary();
				fs.writeFileSync(`${OUT}/summary-full.txt`, full);
				const a = small.split("\n"), b = full.split("\n");
				const diff = [];
				for (let i = 0; i < Math.max(a.length, b.length); i++) if (a[i] !== b[i]) diff.push(`small: ${a[i]}\nfull:  ${b[i]}\n`);
				fs.writeFileSync(`${OUT}/differences.txt`, diff.join("\n"));
				log(`totals compared: ${a.length} lines, ${diff.length} different`);
			}
		} catch (e) { log("failed:", e.stack); }
		await close();
	}
