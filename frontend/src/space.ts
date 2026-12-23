// Low storage warning on the start page (23 Dec 2026). Browsers delete a site's
// files when the computer runs out of room, and then everything downloads again.
// Two signs: the browser says there is little room left, or game files that
// were here last time are gone without this site having removed them.
import { wipedRecently } from "./wipe";
import { report } from "./report";

const KEY = "my-celeste-files-here";
const NEEDED = 4e9; // game, mods and their prepared copies
const SPARE = 1e9; // once everything is here

const gb = (n: number) => (n / 1e9).toFixed(1) + " GB";

export async function spaceWarning(filesHere: boolean): Promise<string> {
	let had = false;
	try {
		had = localStorage.getItem(KEY) === "1";
	} catch {}
	if (had && !filesHere && !wipedRecently()) {
		try {
			localStorage.removeItem(KEY);
		} catch {}
		report("space", "the game files were deleted by the browser");
		return "The browser deleted the game files from this computer, most likely because its storage is almost full. Free up some space, or it will happen again. Your saves are online.";
	}
	try {
		const { quota = 0, usage = 0 } = (await navigator.storage.estimate()) ?? {};
		const free = quota - usage;
		if (quota && free < (filesHere ? SPARE : NEEDED)) {
			report("space", `little room: ${gb(free)} free for this site, ${gb(usage)} used`);
			return `This computer is low on storage: ${gb(free)} left for the game${filesHere ? "" : ", which needs about " + gb(NEEDED)}. Free up some space, or the browser may delete the game files.`;
		}
	} catch {}
	return "";
}

// the game files are here and in use
export function filesAreHere() {
	try {
		localStorage.setItem(KEY, "1");
	} catch {}
}
