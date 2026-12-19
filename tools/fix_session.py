"""Take the shared save ("all~") out of a map it resumes into.

19 Dec 2026: his save resumed straight into Strawberry Jam's "Vamp", where the
game froze while loading (see EMPTIED in upload_packs.py). This removes the
in-progress session for that map from the save files, so loading the save
opens the overworld (and from there the lobby) instead. Deaths, strawberries
and everything else stay. The old versions go into the backups table first.

Runs in GitHub Actions with the Cloudflare token (no save data leaves it):
    python tools/fix_session.py SID           # only shows what it would do
    python tools/fix_session.py SID --apply   # does it
"""
import base64
import gzip
import sys
import time

from lxml import etree as ET

sys.path.insert(0, __file__.rsplit("/", 1)[0])
from merge_saves import q  # noqa: E402

PREFIX = "all~"
DECL = b'<?xml version="1.0" encoding="utf-8"?>'
KEEP_BACKUPS = 3


def unpack(text):
    if text.startswith("gz:"):
        return gzip.decompress(base64.b64decode(text[3:])), True
    if text.startswith("parts:"):
        raise SystemExit("save stored in parts: not handled here")
    return base64.b64decode(text), False


def pack(data, gz):
    return "gz:" + base64.b64encode(gzip.compress(data)).decode() if gz else base64.b64encode(data).decode()


def session_sid(el):
    area = el.find("Area")
    return area.get("SID") if area is not None else None


def main():
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    sid = sys.argv[1]
    apply = "--apply" in sys.argv
    rows = q(f"SELECT name, data FROM saves WHERE name LIKE '{PREFIX}%' AND name LIKE '%.celeste'")
    changed = []
    for row in rows:
        name = row["name"]
        if "modsave-" in name or name.endswith("settings.celeste"):
            continue
        data, gz = unpack(row["data"])
        if b"CurrentSession" not in data:
            continue
        root = ET.fromstring(data)
        removed = []
        for tag in ("CurrentSession_Safe", "CurrentSession"):
            for el in root.iter(tag):
                s = session_sid(el)
                print(f"{name}: {tag} in {s} (room {el.get('Level')})")
                if s == sid:
                    el.getparent().remove(el)
                    removed.append(tag)
        if not removed:
            continue
        new = DECL + b"\n" + ET.tostring(root, xml_declaration=False, encoding="utf-8")
        changed.append((name, row["data"], pack(new, gz)))
        print(f"{name}: would remove {', '.join(removed)} ({len(data)} -> {len(new)} bytes)")
    if not changed:
        print(f"no session in {sid} found")
        return
    if not apply:
        print("dry run: nothing written")
        return
    now = int(time.time() * 1000)
    for name, old, new in changed:
        q("INSERT INTO backups (name, data, created) VALUES (?, ?, ?)", [name, old, now])
        q(
            "DELETE FROM backups WHERE name = ? AND id NOT IN (SELECT id FROM backups WHERE name = ? ORDER BY created DESC, id DESC LIMIT ?)",
            [name, name, KEEP_BACKUPS],
        )
        q("UPDATE saves SET data = ?, modified = ? WHERE name = ?", [new, now, name])
        print(f"{name}: written (old version kept in backups)")
    q(
        "INSERT INTO meta (key, value) VALUES ('fix-session', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
        [f"{now} {sid} " + ",".join(n for n, _, _ in changed)],
    )


if __name__ == "__main__":
    main()
