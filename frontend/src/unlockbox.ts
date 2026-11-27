// The password box over the game (27 Nov 2026). Only shown when no access key
// works (none stored in this browser and none after "#key=" in the address).
// The game keeps running underneath; once the password is right the saves that
// waited are sent straight away. Nothing needs reloading.
import { unlock } from "./cloud";
import { syncNow } from "./savesync";

const box = document.createElement("form");
box.style.cssText =
	"position:fixed;top:0.6rem;left:50%;transform:translateX(-50%);z-index:110;display:none;gap:0.5rem;align-items:center;padding:0.6rem 0.8rem;border-radius:0.6rem;background:#222;color:#fff;font:600 0.95rem system-ui,sans-serif;box-shadow:0 2px 10px rgba(0,0,0,0.6);";
const label = document.createElement("span");
label.textContent = "Password, to keep sending saves:";
const input = document.createElement("input");
input.type = "password";
input.autocomplete = "current-password";
input.style.cssText = "font:inherit;padding:0.3rem 0.5rem;border-radius:0.4rem;border:1px solid #666;background:#111;color:#fff;width:11rem;";
const button = document.createElement("button");
button.type = "submit";
button.textContent = "OK";
button.style.cssText = "font:inherit;padding:0.3rem 0.8rem;border-radius:0.4rem;border:none;background:#fff;color:#000;cursor:pointer;";
box.append(label, input, button);
document.body.append(box);

// typing here must not reach the game
for (const t of ["keydown", "keyup", "keypress"]) input.addEventListener(t, (e) => e.stopPropagation());

box.addEventListener("submit", async (e) => {
	e.preventDefault();
	button.disabled = true;
	label.textContent = "Checking...";
	try {
		if (await unlock(input.value)) {
			input.value = "";
			box.style.display = "none";
			console.log("[saves] unlocked again from the password box");
			await syncNow().catch(() => {});
			return;
		}
		label.textContent = "Wrong password, try again:";
	} catch {
		label.textContent = "Could not reach the cloud, try again:";
	} finally {
		button.disabled = false;
	}
});

window.addEventListener("my-celeste-locked", () => {
	label.textContent = "Password, to keep sending saves:";
	box.style.display = "flex";
});
window.addEventListener("my-celeste-unlocked", () => (box.style.display = "none"));
