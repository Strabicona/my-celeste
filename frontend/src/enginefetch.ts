// Engine files, fetched so that one damaged copy in the browser's cache cannot
// block every start (23 Dec 2026: on the Chromebook one file, asked for from
// the cache each time, failed on every try while the site's copy was fine).
// First the normal way (cache allowed); if that fails, past the cache; then
// once more after a short wait, under an address no cache has seen.
import { report } from "./report";

const wait = (ms: number) => new Promise((r) => setTimeout(r, ms));

export async function fetchEngineFile(
	fetcher: typeof fetch,
	uri: string,
	integrity?: string,
	// piece files end with a "not found", which is not a failure
	missingOk = false
): Promise<Response> {
	const sri = integrity ? { integrity } : {};
	const fresh = uri + (uri.includes("?") ? "&" : "?") + "again=" + Date.now();
	const tries: [string, RequestInit, number][] = [
		[uri, { cache: "force-cache", ...sri }, 0],
		[uri, { cache: "reload", ...sri }, 0],
		[fresh, { cache: "no-store", ...sri }, 1500],
	];
	const file = uri.split("/").pop();
	let last: unknown;
	for (let i = 0; i < tries.length; i++) {
		const [url, init, delay] = tries[i];
		if (delay) await wait(delay);
		try {
			const res = await fetcher(url, init);
			if (!res.ok && !(missingOk && res.status === 404)) throw new Error(`${file}: answer ${res.status}`);
			// read it completely here: a copy cut short fails now, not later
			const body = await res.arrayBuffer();
			if (i > 0) report("engine", `${file} failed at first (${last}), a fresh copy worked (try ${i + 1})`);
			return new Response(res.status === 404 ? null : body, { status: res.status, headers: res.headers });
		} catch (e) {
			last = e;
		}
	}
	throw new Error(`The engine file ${file} could not be downloaded (${last}). Check the internet connection, then reload.`);
}
