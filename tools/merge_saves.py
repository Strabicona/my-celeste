"""One-time merge of the three save sets into one (asked 29 Nov 2026).

Until now each link kept its own saves online: plain Celeste (no prefix),
Strawberry Jam ("sj~") and D-Sides ("ds~"). The Strawberry Jam and D-Sides
saves both started as copies of the plain save, so the three share the same
history up to that copy and each went on from there. This builds one save
("all~") that keeps everything:

- the vanilla chapters: for each chapter side, the copy with the most play
  (it holds the other copies' history too)
- the totals (deaths, play time, jumps, wall jumps, dashes): the Strawberry
  Jam save plus what was played in D-Sides and in plain Celeste after the
  copy, so every death is counted once
- the level sets: Strawberry Jam's and D-Sides' (and the test maps)
- the other files (mod saves, mod settings, game settings): the Strawberry
  Jam copy where both have one (it is the newest), else the D-Sides one

The old saves stay untouched online (and keep their backups). Refuses to run
when "all~" saves already exist. Run by .github/workflows/merge-saves.yml.
"""
import base64
import copy
import json
import os
import sys
import time
import urllib.request

from lxml import etree as ET

TARGET = "all~"
DB = "41e611d4-55b3-40c4-abd3-78fd15272a8c"
DECL = b'<?xml version="1.0" encoding="utf-8"?>'


def q(sql, params=None):
    acct = os.environ["CLOUDFLARE_ACCOUNT_ID"]
    req = urllib.request.Request(
        f"https://api.cloudflare.com/client/v4/accounts/{acct}/d1/database/{DB}/query",
        data=json.dumps({"sql": sql, "params": params or []}).encode(),
        headers={"Authorization": "Bearer " + os.environ["CLOUDFLARE_API_TOKEN"], "Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=120) as r:
        out = json.load(r)
    if not out.get("success"):
        raise SystemExit(f"D1 error: {out.get('errors')}")
    return out["result"][0]["results"]


def xml(b):
    return ET.fromstring(b, ET.XMLParser(remove_blank_text=False))


def out(root):
    b = ET.tostring(root, xml_declaration=False, encoding="utf-8")
    return DECL + b"\n" + b


def modes(root):
    res = {}
    for a in root.find("Areas"):
        for i, m in enumerate(a.find("Modes")):
            res[(a.get("ID"), i)] = m
    return res


def add_sets(dst, src):
    have = {ls.get("Name") for ls in dst.find("LevelSets")}
    added = []
    for ls in src.find("LevelSets"):
        if ls.get("Name") not in have:
            dst.find("LevelSets").append(copy.deepcopy(ls))
            added.append(ls.get("Name"))
    return added


def merge(plain_b, ds_b, sj_b, ds_mod_b, sj_mod_b, log=print):
    P, D, S = xml(plain_b), xml(ds_b), xml(sj_b)
    pm, dm, sm = modes(P), modes(D), modes(S)
    plain_extra = {"TotalDeaths": 0, "Time": 0, "TotalJumps": 0, "TotalWallJumps": 0, "TotalDashes": 0}
    for k, m in sm.items():
        best = m
        for other in (pm.get(k), dm.get(k)):
            if other is not None and int(other.get("TimePlayed")) > int(best.get("TimePlayed")):
                best = other
        if best is not m:
            src = "plain" if best is pm.get(k) else "D-Sides"
            log(f"chapter {k[0]} side {k[1]}: taken from {src} ({m.get('Deaths')} -> {best.get('Deaths')} deaths)")
            if src == "plain":
                plain_extra["TotalDeaths"] += int(best.get("Deaths")) - int(m.get("Deaths"))
                plain_extra["Time"] += int(best.get("TimePlayed")) - int(m.get("TimePlayed"))
            m.getparent().replace(m, copy.deepcopy(best))
    # D - P = (D-Sides' own play) - (plain's own play); plain's own play is
    # known from the chapter it was played in, so it is added back twice
    for t in plain_extra:
        v = lambda r: int(r.find(t).text)
        merged = v(S) + (v(D) - v(P)) + 2 * plain_extra[t]
        if v(D) < v(P) - plain_extra[t]:
            raise SystemExit(f"{t}: the D-Sides save is behind the plain one, the copies are not what this expects")
        log(f"{t}: plain {v(P)}, D-Sides {v(D)}, Strawberry Jam {v(S)} -> {merged}")
        S.find(t).text = str(merged)
    log("level sets added: " + ", ".join(add_sets(S, D)))
    DM, SM = xml(ds_mod_b), xml(sj_mod_b)
    add_sets(SM, DM)
    return out(S), out(SM)


def main():
    if "--local" in sys.argv:  # test on downloaded copies: merge_saves.py --local DIR
        d = sys.argv[-1]
        r = lambda n: open(os.path.join(d, n), "rb").read()
        a, b = merge(r("0.celeste"), r("ds_0.celeste"), r("sj_0.celeste"), r("ds_0-modsavedata.celeste"), r("sj_0-modsavedata.celeste"))
        open(os.path.join(d, "merged-0.celeste"), "wb").write(a)
        open(os.path.join(d, "merged-0-modsavedata.celeste"), "wb").write(b)
        return
    if q("SELECT count(*) AS n FROM saves WHERE name LIKE ?", [TARGET + "%"])[0]["n"]:
        raise SystemExit(f"{TARGET} saves already exist; not merging again")
    rows = q("SELECT name, data, modified FROM saves WHERE name LIKE 'sj~%' OR name LIKE 'ds~%' OR (name NOT LIKE '%~%')")
    sets = {"": {}, "sj~": {}, "ds~": {}}
    for row in rows:
        for p in ("sj~", "ds~"):
            if row["name"].startswith(p):
                sets[p][row["name"][len(p):]] = row
                break
        else:
            sets[""][row["name"]] = row
    raw = lambda p, n: base64.b64decode(sets[p][n]["data"])
    main_b, mod_b = merge(raw("", "0.celeste"), raw("ds~", "0.celeste"), raw("sj~", "0.celeste"),
                          raw("ds~", "0-modsavedata.celeste"), raw("sj~", "0-modsavedata.celeste"))
    now = int(time.time() * 1000)
    files = {}
    for p in ("ds~", "sj~"):  # Strawberry Jam last: it wins where both have a file
        for n, row in sets[p].items():
            files[n] = (row["data"], row["modified"], p)
    files["0.celeste"] = (base64.b64encode(main_b).decode(), now, "merged")
    files["0-modsavedata.celeste"] = (base64.b64encode(mod_b).decode(), now, "merged")
    for n, (data, modified, src) in sorted(files.items()):
        q("INSERT INTO saves (name, data, modified) VALUES (?, ?, ?)", [TARGET + n, data, modified])
    print(f"wrote {len(files)} files as {TARGET}*: " + ", ".join(f"{n} ({s})" for n, (_, _, s) in sorted(files.items())))
    q("INSERT INTO meta (key, value) VALUES ('merge-saves', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
      [json.dumps({"time": now, "files": len(files)})])


if __name__ == "__main__":
    main()
