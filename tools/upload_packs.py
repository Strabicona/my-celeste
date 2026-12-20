#!/usr/bin/env python3
"""Puts the mod packs (and the Everest download) into the site's cloud storage.

Run by .github/workflows/upload-mods.yml after every deploy. For each pack it
works out the full list of mods (the chosen ones + everything they depend on,
from the community mod database at maddie480.ovh), and only uploads when that
list changed since the last upload. Each pack is one tar archive cut into
1.4 MB pieces, the same way the site stores the game; the browser unpacks it
into Celeste/Mods.

Needs SITE_PASSWORD in the environment; MY_CELESTE_URL is optional.
"""
import base64
import concurrent.futures as cf
import hashlib
import json
import os
import re
import sys
import tarfile
import tempfile
import time
import urllib.request

import xxhash
import yaml
import zipfile

BASE = os.environ.get("MY_CELESTE_URL", "https://my-celeste.pages.dev").rstrip("/")
PIECE = 1_400_000
UA = "my-celeste-pack-uploader"

# which mods each link gets (dependencies are added automatically)
PACKS = {
    # SpeedrunTool: exact save states while playing (asked 11 Nov 2026)
    # Cateline (cat-ear bangs) replaced foxhair (Bangs Only) on 12 Nov 2026 (asked)
    "mods-sj": ["StrawberryJam2021", "Cateline", "SpeedrunTool", "StaminaMeter"],
    "mods-ds": ["Monika's D-Sides", "Cateline", "SpeedrunTool", "StaminaMeter"],
}
NOT_MODS = {"Everest", "EverestCore", "Celeste"}

# music/sound mods: put LAST in each pack, after a tiny stand-in ("stub") of
# each. The no-sound links download only up to the real ones, so they get the
# stubs (which satisfy the other mods' dependency on them) and no music.
SOUND_MODS = {
    "StrawberryJam2021AudioA",
    "StrawberryJam2021AudioB",
    "StrawberryJam2021AudioC",
    "Monika's D-Sides Audio",
}
LAYOUT = 2  # bump when the pack's layout changes, so packs are rebuilt

# The Everest the browser game runs (the "everest" pack, built from the patched
# game). A mod whose newest version needs a newer Everest would not load, and
# neither would every mod that needs it: on 27 Nov 2026 MaxHelpingHand 1.40.12
# (needs Everest 1.6696) silently took Strawberry Jam down. Such mods now get
# their newest older version that fits (see fit_everest).
EVEREST_RUNNING = 6662

# mods held at a known-good version: newer ones break the browser game
PINNED = {
    # 1.2.33 (20 Nov 2026): with Strawberry Jam loaded the game froze or
    # crashed ("unaligned accesses") right before the title screen; 1.2.32 ran
    # fine until then
    "GravityHelper": "1.2.32",
}


# methods emptied in a mod's DLL before it goes into a pack (the method returns
# at once). 19 Dec 2026: GravityHelper's support for BounceHelper changes
# BounceHelper's code while a level loads; in the browser that change
# (WasmDetourFactory) froze the game every time his save resumed inside SJ's
# "Vamp". Only maps mixing both mods lose that gravity+bounce behaviour.
EMPTIED = {
    "GravityHelper": [("Celeste.Mod.GravityHelper.ThirdParty", "BounceHelperModSupport", "Load")],
}

# methods whose first argument is replaced by a fixed number (every ldarg.0
# becomes ldc.i4.N). 20 Dec 2026: emptying BounceHelper support was not enough;
# GravityHelper changes many mods' code each time a gravity map loads (and
# undoes it outside them), and any of those changes can freeze the browser
# game. updateHooks(level) always acting as level 2 (GravityHelperMap) means:
# load everything once, never undo. The loader calls it at the title screen
# (loader/Gravity.cs), so nothing is changed while a map loads.
ARG_FIXED = {
    "GravityHelper": [("Celeste.Mod.GravityHelper", "GravityHelperModule", "updateHooks", 2)],
}


def patches_key():
    return json.dumps({"emptied": EMPTIED, "arg_fixed": ARG_FIXED}, sort_keys=True)


def fix_first_arg(dll, targets):
    """Return the DLL with every ldarg.0 in each method replaced by ldc.i4.N."""
    import dnfile
    from dncil.cil.body import CilMethodBody
    from dncil.cil.body.reader import CilMethodBodyReaderBase
    from dncil.cil.opcode import OpCodes

    class Reader(CilMethodBodyReaderBase):
        def __init__(self, data, offset):
            self.data, self.offset = data, offset

        def read(self, n):
            b = self.data[self.offset:self.offset + n]
            self.offset += n
            return b

        def tell(self):
            return self.offset

        def seek(self, offset):
            self.offset = offset
            return offset

    pe = dnfile.dnPE(data=dll)
    out = bytearray(dll)
    done = []
    for ns, tname, mname, value in targets:
        if not 0 <= value <= 8:
            raise SystemExit("ldc.i4.N only for 0..8")
        for t in pe.net.mdtables.TypeDef.rows:
            if str(t.TypeNamespace) != ns or str(t.TypeName) != tname:
                continue
            for mref in t.MethodList:
                m = mref.row
                if str(m.Name) != mname or not m.Rva:
                    continue
                body = CilMethodBody(Reader(bytes(out), pe.get_offset_from_rva(m.Rva)))
                n = 0
                for ins in body.instructions:
                    if ins.opcode == OpCodes.Ldarg_0:
                        out[ins.offset] = 0x16 + value  # ldc.i4.N
                        n += 1
                    elif "arg" in str(ins.opcode).lower():
                        raise SystemExit(f"{tname}.{mname}: other argument use ({ins.opcode}), not changed")
                done.append(f"{tname}.{mname} ({n} uses of its argument -> {value})")
    if len(done) != len(targets):
        raise SystemExit(f"could not find all methods to fix: found {done}")
    return bytes(out), done


def empty_methods(dll, targets):
    """Return the DLL with each (namespace, type, method) body replaced by ret."""
    import dnfile

    pe = dnfile.dnPE(data=dll)
    md = pe.net.mdtables
    types = list(md.TypeDef.rows)
    out = bytearray(dll)
    done = []
    for ns, tname, mname in targets:
        for i, t in enumerate(types):
            if str(t.TypeNamespace) != ns or str(t.TypeName) != tname:
                continue
            for mref in t.MethodList:
                m = mref.row
                if str(m.Name) != mname or not m.Rva:
                    continue
                off = pe.get_offset_from_rva(m.Rva)
                b0 = out[off]
                if b0 & 3 == 2:  # tiny header
                    start, size = off + 1, b0 >> 2
                elif b0 & 3 == 3:  # fat header
                    flags = int.from_bytes(out[off:off + 2], "little")
                    if flags & 0x8:
                        raise SystemExit(f"{tname}.{mname}: has exception handlers, not emptied")
                    start = off + (flags >> 12) * 4
                    size = int.from_bytes(out[off + 4:off + 8], "little")
                else:
                    raise SystemExit(f"{tname}.{mname}: unknown method header")
                out[start:start + size] = b"\x2a" + b"\x00" * (size - 1)  # ret, then nops
                done.append(f"{tname}.{mname} ({size} bytes)")
    if len(done) != len(targets):
        raise SystemExit(f"could not find all methods to empty: found {done}")
    return bytes(out), done


def patch_mod_zip(name, path):
    """Empty the methods listed in EMPTIED inside the mod's zip (in place)."""
    if name not in EMPTIED and name not in ARG_FIXED:
        return
    with zipfile.ZipFile(path) as z:
        entries = [(i, z.read(i.filename)) for i in z.infolist()]
    meta = yaml.safe_load(next(d for i, d in entries if i.filename.lower() in ("everest.yaml", "everest.yml")).decode("utf-8-sig"))
    dll_name = (meta[0] if isinstance(meta, list) else meta)["DLL"].replace("\\", "/")
    found = False
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        for info, data in entries:
            if info.filename.replace("\\", "/") == dll_name:
                if name in EMPTIED:
                    data, done = empty_methods(data, EMPTIED[name])
                    print(f"  {name}: emptied {', '.join(done)}")
                if name in ARG_FIXED:
                    data, done = fix_first_arg(data, ARG_FIXED[name])
                    print(f"  {name}: fixed {', '.join(done)}")
                found = True
            z.writestr(info, data)
    if not found:
        raise SystemExit(f"{name}: {dll_name} not in the zip")


def vtuple(v):
    return tuple(int(x) for x in re.findall(r"\d+", str(v))[:4])


def everest_needed(deps):
    for d in deps or []:
        if d.get("Name") in ("Everest", "EverestCore"):
            t = vtuple(d.get("Version"))
            return t[1] if len(t) > 1 else 0
    return 0


def zip_everest_yaml(data, name):
    import io
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        for n in z.namelist():
            if n.lower() in ("everest.yaml", "everest.yml"):
                for entry in yaml.safe_load(z.read(n).decode("utf-8-sig")) or []:
                    if entry.get("Name") == name:
                        return entry
    return None


def fit_everest(mods, graph):
    """Swaps mods that need a newer Everest for their newest older file that fits."""
    needing = [n for n in mods if everest_needed((graph.get(n) or {}).get("Dependencies")) > EVEREST_RUNNING
               or (n in PINNED and str(mods[n].get("Version")) != PINNED[n])]
    if not needing:
        return mods
    search = yaml.safe_load(get("https://maddie480.ovh/celeste/mod_search_database.yaml"))
    for name in needing:
        info = mods[name]
        page = next((m for m in search if any(f.get("URL") == info["URL"] for f in m.get("Files") or [])), None)
        if not page:
            raise SystemExit(f"{name} {info.get('Version')} needs a newer Everest and its older files were not found")
        files = sorted((f for f in page["Files"] if f.get("URL") != info["URL"] and f.get("HasEverestYaml")), key=lambda f: -f.get("CreatedDate", 0))
        chosen = None
        for f in files:
            try:
                data = get(f["URL"])
            except Exception:  # noqa: BLE001
                continue
            entry = zip_everest_yaml(data, name)
            if name in PINNED and entry and str(entry.get("Version")) != PINNED[name]:
                continue
            if entry and everest_needed(entry.get("Dependencies")) <= EVEREST_RUNNING:
                chosen = (f, entry, data)
                break
        if not chosen:
            raise SystemExit(f"{name}: no version found that runs on Everest 1.{EVEREST_RUNNING}" + (f" (wanted {PINNED[name]})" if name in PINNED else ""))
        f, entry, data = chosen
        why = "is held back" if name in PINNED else f"needs a newer Everest than 1.{EVEREST_RUNNING}"
        print(f"  {name}: {info.get('Version')} {why}; using {entry.get('Version')} instead")
        mods[name] = {
            "Version": str(entry.get("Version")),
            "URL": f["URL"],
            "MirrorName": f.get("MirrorName"),
            "xxHash": [xxhash.xxh64(data).hexdigest()],
            "Size": len(data),
        }
        # mods that need a newer version of it than the one we can use
        for other in mods:
            for d in (graph.get(other) or {}).get("Dependencies") or []:
                if d.get("Name") == name and vtuple(d.get("Version")) > vtuple(entry.get("Version")):
                    raise SystemExit(f"{other} needs {name} {d.get('Version')}, but only {entry.get('Version')} runs on our Everest")
        for d in entry.get("Dependencies") or []:
            if d.get("Name") not in mods and d.get("Name") not in NOT_MODS:
                print(f"  warning: {name} {entry.get('Version')} needs {d.get('Name')}, which is not in the pack")
    return mods


def get(url, tries=5, timeout=300):
    for attempt in range(tries):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": UA})
            with urllib.request.urlopen(req, timeout=timeout) as r:
                return r.read()
        except Exception as e:  # noqa: BLE001
            if attempt == tries - 1:
                raise
            print(f"  retry {url}: {e}")
            time.sleep(5 * (attempt + 1))


def api(path, method="GET", body=None, token=None, content_type="application/json", tries=5):
    for attempt in range(tries):
        try:
            req = urllib.request.Request(BASE + "/api/" + path, method=method, data=body)
            req.add_header("User-Agent", UA)
            if token:
                req.add_header("Authorization", "Bearer " + token)
            if body is not None:
                req.add_header("Content-Type", content_type)
            with urllib.request.urlopen(req, timeout=120) as r:
                return r.read()
        except urllib.error.HTTPError as e:
            msg = e.read().decode(errors="replace")
            if e.code in (400, 401, 404, 413) or attempt == tries - 1:
                raise SystemExit(f"{method} {path} failed: {e.code} {msg}")
            print(f"  retry {method} {path}: {e.code} {msg}")
        except Exception as e:  # noqa: BLE001
            if attempt == tries - 1:
                raise
            print(f"  retry {method} {path}: {e}")
        time.sleep(3 * (attempt + 1))


def closure(roots, updates, graph):
    seen, stack = {}, list(roots)
    while stack:
        name = stack.pop()
        if name in seen or name in NOT_MODS:
            continue
        if name not in updates:
            raise SystemExit(f"mod not found in the mod database: {name}")
        seen[name] = updates[name]
        for dep in (graph.get(name) or {}).get("Dependencies") or []:
            stack.append(dep["Name"])
    return dict(sorted(seen.items()))


def safe(name):
    return re.sub(r"[^A-Za-z0-9_.-]", "_", name)[:80] + ".zip"


def download_mod(name, info, folder):
    path = os.path.join(folder, safe(name))
    want = (info.get("xxHash") or [None])[0]
    urls = [info["URL"]]
    if info.get("MirrorName"):
        urls.append(f"https://celestemodupdater.0x0a.de/banana-mirror/{info['MirrorName']}.zip")
    for url in urls:
        try:
            data = get(url)
        except Exception as e:  # noqa: BLE001
            print(f"  {name}: {url} failed ({e})")
            continue
        got = xxhash.xxh64(data).hexdigest()
        if want and got != want:
            print(f"  {name}: checksum mismatch from {url}")
            continue
        with open(path, "wb") as f:
            f.write(data)
        return path, len(data)
    raise SystemExit(f"could not download {name}")


def make_tar(files, tar_path, sound_from_index=None):
    """Writes the tar; returns the byte where entry `sound_from_index` starts."""
    sound_from = None
    with tarfile.open(tar_path, "w", format=tarfile.USTAR_FORMAT) as t:
        for i, (arc, src) in enumerate(files):
            if i == sound_from_index:
                sound_from = t.offset
            t.add(src, arcname=arc, recursive=False)
    return sound_from


def make_stub(name, version, folder):
    """A mod that only says its name and version: enough for dependencies."""
    path = os.path.join(folder, "stub-" + safe(name))
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("everest.yaml", f"- Name: {json.dumps(name)}\n  Version: {version}\n")
    return path


def upload(pack, tar_path, version, extra, token):
    size = os.path.getsize(tar_path)
    pieces = (size + PIECE - 1) // PIECE
    print(f"  uploading {pack}: {size / 1e6:.0f} MB in {pieces} pieces")
    api(f"pack/{pack}/start", "POST", b"{}", token)

    def send(i):
        with open(tar_path, "rb") as f:
            f.seek(i * PIECE)
            chunk = f.read(PIECE)
        api(f"pack/{pack}/piece/{version}/{i}", "PUT", base64.b64encode(chunk), token, "text/plain")
        return i

    done = 0
    with cf.ThreadPoolExecutor(4) as ex:
        for _ in ex.map(send, range(pieces)):
            done += 1
            if done % 50 == 0 or done == pieces:
                print(f"    {done}/{pieces}")
    info = {"version": version, "pieces": pieces, "size": size, **extra}
    api(f"pack/{pack}/commit", "POST", json.dumps(info).encode(), token)


def repatch_online(pack, have, work, token):
    """Rebuilds the online pack with the EMPTIED patches, same mods otherwise."""
    want = patches_key()
    if have.get("emptied", "{}") == want:
        print(f"{pack}: online pack kept as it is ({have.get('version')})")
        return
    listed = {str(m[0]) for m in have.get("mods") or [] if isinstance(m, (list, tuple)) and m}
    if listed and not listed & (set(EMPTIED) | set(ARG_FIXED)):
        # nothing to patch in this pack: only note the patch list, no re-upload
        api(f"pack/{pack}/commit", "POST", json.dumps({**{k: v for k, v in have.items() if k != "uploaded"}, "emptied": want}).encode(), token)
        print(f"{pack}: nothing to patch, online pack kept ({have.get('version')})")
        return
    print(f"{pack}: re-patching the online pack {have.get('version')} ({have['pieces']} pieces)")
    old_tar = os.path.join(work, pack + "-old.tar")
    with open(old_tar, "wb") as f:
        for i in range(have["pieces"]):
            f.write(base64.b64decode(api(f"pack/{pack}/piece/{have['version']}/{i}", token=token)))
    if os.path.getsize(old_tar) != have["size"]:
        raise SystemExit(f"{pack}: downloaded {os.path.getsize(old_tar)} bytes, expected {have['size']}")
    folder = os.path.join(work, pack + "-files")
    os.makedirs(folder, exist_ok=True)
    ordered, sound_index = [], None
    by_file = {"Celeste/Mods/" + safe(n): n for n in set(EMPTIED) | set(ARG_FIXED)}
    with tarfile.open(old_tar) as t:
        for i, m in enumerate(t.getmembers()):
            if have.get("soundFrom") is not None and sound_index is None and m.offset >= have["soundFrom"]:
                sound_index = i
            path = os.path.join(folder, f"{i:04d}")
            with open(path, "wb") as f:
                f.write(t.extractfile(m).read())
            if m.name in by_file:
                patch_mod_zip(by_file[m.name], path)
            ordered.append((m.name, path))
    os.remove(old_tar)
    missing = set(by_file) - {a for a, _ in ordered}
    if missing:
        print(f"  (not in this pack: {', '.join(sorted(missing))})")
    tar_path = os.path.join(work, pack + ".tar")
    sound_from = make_tar(ordered, tar_path, sound_index)
    for _, p in ordered:
        os.remove(p)
    base = have["version"].split("-")[0]
    version = base + "-p" + hashlib.sha1(want.encode()).hexdigest()[:8]
    extra = {k: v for k, v in have.items() if k not in ("version", "pieces", "size", "uploaded", "soundFrom")}
    extra["emptied"] = want
    if sound_from is not None:
        extra["soundFrom"] = sound_from
    upload(pack, tar_path, version, extra, token)
    os.remove(tar_path)


def current(pack, token):
    raw = api(f"pack/{pack}/info", token=token)
    return json.loads(raw) if raw else None


def main():
    password = os.environ.get("SITE_PASSWORD")
    if not password:
        raise SystemExit("SITE_PASSWORD is missing")
    token = json.loads(api("login", "POST", json.dumps({"password": password}).encode()))["token"]
    work = tempfile.mkdtemp(prefix="packs-")

    # --- the Everest download (the browser patches it into the game once) ---
    updater = get("https://everestapi.github.io/everestupdater.txt").decode().strip()
    builds = json.loads(get(updater + "?supportsNativeBuilds=true"))
    build = [b for b in builds if b.get("branch") == "stable"][0]
    ev_version = "e" + hashlib.sha1(build["mainDownload"].encode()).hexdigest()[:12]
    have = current("everestzip", token)
    if have and have.get("version") == ev_version:
        print(f"everestzip: up to date ({build.get('version')})")
    else:
        print(f"everestzip: Everest {build.get('version')} from {build['mainDownload']}")
        z = os.path.join(work, "everest.zip")
        with open(z, "wb") as f:
            f.write(get(build["mainDownload"]))
        tar_path = os.path.join(work, "everestzip.tar")
        make_tar([("everest.zip", z)], tar_path)
        upload("everestzip", tar_path, ev_version, {"everest": build.get("version")}, token)

    # --- mod packs ---
    updates = yaml.safe_load(get("https://maddie480.ovh/celeste/everest_update.yaml"))
    graph = yaml.safe_load(get("https://maddie480.ovh/celeste/mod_dependency_graph.yaml"))
    for pack, roots in PACKS.items():
        # 19 Dec 2026: deploys no longer pull newer mod versions by themselves
        # (27 Nov and 19 Dec they broke or blocked Strawberry Jam). The online
        # pack is kept as it is, only re-patched when EMPTIED changes. To take
        # newer mods (or after changing PACKS), start this workflow by hand
        # with "update mods".
        have = current(pack, token)
        if have and os.environ.get("UPDATE_MODS") != "1":
            repatch_online(pack, have, work, token)
            continue
        mods = fit_everest(closure(roots, updates, graph), graph)
        manifest = [[n, m.get("Version"), (m.get("xxHash") or [""])[0]] for n, m in mods.items()]
        version = "m" + hashlib.sha1(json.dumps([LAYOUT, manifest] + ([patches_key()] if EMPTIED or ARG_FIXED else [])).encode()).hexdigest()[:12]
        total = sum(m.get("Size") or 0 for m in mods.values())
        print(f"{pack}: {len(mods)} mods, {total / 1e6:.0f} MB")
        have = current(pack, token)
        if have and have.get("version") == version:
            print("  up to date")
            continue
        folder = os.path.join(work, pack)
        os.makedirs(folder, exist_ok=True)
        files, sound = [], []
        for name, info in mods.items():
            path, n = download_mod(name, info, folder)
            patch_mod_zip(name, path)
            entry = (f"Celeste/Mods/{safe(name)}", path)
            (sound if name in SOUND_MODS else files).append(entry)
            print(f"  got {name} {info.get('Version')} ({n / 1e6:.1f} MB)")
        # stand-ins first, then the real sound mods (same file names: the full
        # links overwrite the stand-in with the real one)
        stubs = [
            (f"Celeste/Mods/{safe(name)}", make_stub(name, mods[name].get("Version"), folder))
            for name in sorted(mods) if name in SOUND_MODS
        ]
        ordered = files + stubs + sound
        tar_path = os.path.join(work, pack + ".tar")
        sound_from = make_tar(ordered, tar_path, len(files) + len(stubs) if sound else None)
        for _, p in ordered:
            os.remove(p)
        extra = {"mods": [[n, v] for n, v, _ in manifest]}
        if sound_from is not None:
            extra["soundFrom"] = sound_from
            print(f"  no-sound links stop at {sound_from / 1e6:.0f} MB")
        upload(pack, tar_path, version, extra, token)
        os.remove(tar_path)
    print("all packs online")


if __name__ == "__main__":
    sys.exit(main())
