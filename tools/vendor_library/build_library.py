"""Builds a Redbacks Design Lib parts library from vendors' own CAD downloads.

    python build_library.py                     # download everything in sources.yaml (see output_dir there)
    python build_library.py --only rev-neo      # just some parts
    python build_library.py --include-samples   # also copy the sample library's parts in
    python build_library.py --force             # re-download files that already exist

Each part's CAD comes straight from the vendor's site (the URL in sources.yaml), so vendor files are
never stored in this repository. The output folder is a normal library: point the add-in's Settings at it.
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import re
import shutil
import threading
import sys
import time
import zipfile
from pathlib import Path
from urllib.error import HTTPError, URLError
from concurrent.futures import ThreadPoolExecutor
from urllib.parse import quote, urlsplit
from urllib.request import Request, urlopen

import yaml

HERE = Path(__file__).resolve().parent
REPO = HERE.parent.parent
# some vendor sites (WCP) refuse requests that don't look like a browser
UA = {"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
                    "Chrome/130.0 Safari/537.36 RedbacksDesignLib/1.0",
      "Accept": "*/*", "Accept-Language": "en-US,en;q=0.9"}
CAD_EXT = (".step", ".stp", ".x_t", ".x_b", ".sldprt", ".sldasm", ".igs", ".iges")
MAX_BYTES = 120 * 1024 * 1024  # skip giant downloads (whole robots etc.)


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def download(url: str) -> bytes:
    url = quote(url, safe=":/?&=%#+,;@~!$'()*")   # vendor links often contain raw spaces
    last = None
    for attempt in range(3):
        try:
            with urlopen(Request(url, headers=UA), timeout=120) as r:
                size = int(r.headers.get("Content-Length") or 0)
                if size > MAX_BYTES:
                    raise ValueError(f"too big ({size // 1048576} MB)")
                data = r.read(MAX_BYTES + 1)
                if len(data) > MAX_BYTES:
                    raise ValueError("too big")
                return data
        except HTTPError as e:
            if e.code in (403, 404, 410):
                raise ValueError(f"HTTP {e.code}")
            last = e
        except (URLError, TimeoutError) as e:
            last = e
        time.sleep(3 * (attempt + 1))
    raise ValueError(f"download failed: {last}")


def pick_cad(names: list[str]) -> str | None:
    """From a zip's file list, choose the main CAD file (prefer STEP, then the biggest/top-level)."""
    cad = [n for n in names if n.lower().endswith(CAD_EXT) and not n.startswith("__MACOSX")]
    if not cad:
        return None
    for ext in (".step", ".stp", ".x_t", ".sldasm", ".sldprt"):
        hits = [n for n in cad if n.lower().endswith(ext)]
        if hits:
            return sorted(hits, key=lambda n: (n.count("/"), len(n)))[0]
    return cad[0]


def cad_from_zip(data: bytes, depth: int = 0) -> tuple[str | None, bytes | None]:
    """The main CAD file in a zip as (name, bytes). Some vendors zip their zips (goBILDA's 5000-0002-0001.zip
    holds "... part.zip" and "... assembly.zip"): then look inside those, the single-part one first."""
    with zipfile.ZipFile(io.BytesIO(data)) as zf:
        names = zf.namelist()
        name = pick_cad(names)
        if name:
            return name, zf.read(name)
        if depth >= 2:
            return None, None
        inner = [n for n in names if n.lower().endswith(".zip") and not n.startswith("__MACOSX")]
        for n in sorted(inner, key=lambda n: (0 if "part" in Path(n).name.lower() else 1, n)):
            found = cad_from_zip(zf.read(n), depth + 1)
            if found[0]:
                return found
    return None, None


def safe(s: str) -> str:
    s = re.sub(r"-{2,}", "-", "".join(c if c.isalnum() or c in "-_." else "-" for c in s)).strip("-")
    if len(s) > 72:   # keep paths well under Windows' 260-character limit
        s = s[:63].rstrip("-") + "-" + hashlib.sha1(s.encode()).hexdigest()[:8]
    return s


def removed_ids() -> set[str]:
    """Ids listed in removed_parts.txt: parts we chose to leave out of the library."""
    f = HERE / "removed_parts.txt"
    if not f.exists():
        return set()
    return {line.split("#", 1)[0].strip() for line in f.read_text(encoding="utf-8").splitlines()} - {""}


def build(args) -> int:
    spec = yaml.safe_load((HERE / args.sources).read_text(encoding="utf-8"))
    out_dir = args.out or os.path.expandvars(spec.get("output_dir", "../../vendor-library"))
    out = (HERE / out_dir).resolve()
    out.mkdir(parents=True, exist_ok=True)
    catalog_path = out / "catalog.json"
    old = {}
    if catalog_path.exists():
        old = {p["id"]: p for p in json.loads(catalog_path.read_text(encoding="utf-8")).get("parts", [])}

    removed = removed_ids()
    parts = [p for p in spec.get("parts") or [] if p["id"] not in removed]
    if args.only:
        parts = [p for p in parts if p["id"] in args.only]
        entries = {k: v for k, v in old.items() if k not in removed}
    else:   # a full build drops parts that are no longer in sources.yaml
        wanted_ids = {p["id"] for p in parts}
        entries = {k: v for k, v in old.items() if k in wanted_ids}
    ok, skipped, failed = 0, 0, []

    local_dir = Path(os.path.expandvars(spec.get("local_dir", "%USERPROFILE%/OnshapeExport/library")))

    def fetch(url: str, dest_dir: Path, stem: str) -> Path:
        """Downloads one CAD file (unzipping if needed) into dest_dir as <stem>.<ext>. "local:<file>" copies
        <file> from local_dir instead (parts exported from Onshape by hand, see tools/onshape_export)."""
        if url.startswith("local:"):
            f = local_dir / url[len("local:"):]
            if not f.exists():
                raise ValueError(f"not found: {f}")
            dest_dir.mkdir(parents=True, exist_ok=True)
            dest = dest_dir / (safe(stem) + f.suffix.lower())
            shutil.copy2(f, dest)
            return dest
        data = download(url)
        dest_dir.mkdir(parents=True, exist_ok=True)
        if data[:4] == b"PK\x03\x04":
            name, content = cad_from_zip(data)
            if not name:
                raise ValueError("zip has no CAD file")
            f = dest_dir / (safe(stem) + Path(name).suffix.lower())
            f.write_bytes(content)
            return f
        ext = Path(url.split("?")[0]).suffix.lower()
        if ext not in CAD_EXT and data[:200].lstrip().upper().startswith(b"ISO-10303"):
            ext = ".step"
        elif ext not in CAD_EXT and b"PARASOLID" in data[:300].upper():   # e.g. Google Drive links, which have no file name
            ext = ".x_t"
        if ext not in CAD_EXT:
            raise ValueError("not a CAD file")
        f = dest_dir / (safe(stem) + ext)
        f.write_bytes(data)
        return f

    lock = threading.Lock()
    counts = {"ok": 0, "skipped": 0}

    def process(i, p):
        pid = p["id"]
        part_dir = out / "parts" / pid
        prefix = f"[{i}/{len(parts)}] {pid:34s}"
        # a part is either one file ("cad") or several option combinations ("variants": [{values, cad, partNo}])
        wanted = p.get("variants") or [{"values": {}, "cad": p["cad"], "partNo": p.get("partNo", "")}]
        prev = old.get(pid, {})
        prev_vars = {json.dumps(v.get("values", {}), sort_keys=True): v for v in prev.get("variants", [])}
        records, part_failed = [], False
        for v in wanted:
            stem = "-".join(safe(str(x)) for x in v["values"].values()) or pid
            existing = [f for f in part_dir.glob(safe(stem) + ".*") if f.suffix.lower() in CAD_EXT] if part_dir.exists() else []
            try:
                if existing and not args.force:
                    cad_file = existing[0]
                    with lock:
                        counts["skipped"] += 1
                else:
                    for f in existing:
                        f.unlink()
                    cad_file = fetch(v["cad"], part_dir, stem)
                    with lock:
                        counts["ok"] += 1
                    if not v["cad"].startswith("local:"):
                        time.sleep(args.delay)
            except Exception as e:
                with lock:
                    failed.append((f"{pid} {v['values'] or ''}".strip(), str(e)))
                part_failed = True
                continue
            rec = {"values": v["values"], "file": cad_file.relative_to(out).as_posix(), "sha256": sha256(cad_file)}
            pv = prev_vars.get(json.dumps(v["values"], sort_keys=True), {})
            if pv.get("thumbnail") and (out / pv["thumbnail"]).exists():
                rec["thumbnail"] = pv["thumbnail"]
                if pv.get("thumbStyle"):
                    rec["thumbStyle"] = pv["thumbStyle"]
            if pv.get("importError") and pv.get("sha256") == rec["sha256"]:
                rec["importError"] = pv["importError"]      # same file SOLIDWORKS couldn't import last time
            if v.get("partNo"):
                rec["partNo"] = v["partNo"]
            records.append(rec)
        print(f"{prefix} {len(records)}/{len(wanted)} file(s)" + (" (some FAILED)" if part_failed else ""))
        if not records:
            return

        props = {"PartNo": p.get("partNo", "") if len(records) == 1 else "", "Url": p.get("page", "")}
        props.update(p.get("properties") or {})
        params = []
        for key in (records[0]["values"] or {}):
            opts = []
            for r in records:
                if r["values"][key] not in opts:
                    opts.append(r["values"][key])
            order = (p.get("options") or {}).get(key) or []         # sources.yaml can set the dropdown's order
            opts.sort(key=lambda o: order.index(o) if o in order else len(order))
            params.append({"key": key, "label": key, "type": "enum", "options": opts})
        entry = {
            "id": pid,
            "name": p["name"],
            "vendor": p.get("vendor", ""),
            "category": p.get("category", "Uncategorised"),
            "tags": p.get("tags", []),
            # FRC / FTC tab in the add-in; leave out for parts used by both
            **({"programs": p["programs"]} if p.get("programs") else {}),
            "format": Path(records[0]["file"]).suffix.lstrip(".").upper(),
            "mode": "variants",
            "source": {"page": p.get("page", "")},
            "properties": {k: v for k, v in props.items() if v},
            # every vendor part gets its part origin as a connector, so "Mate by" works out of the box
            "connectors": [{"name": "Origin", "origin": [0, 0, 0], "x": [1, 0, 0], "z": [0, 0, 1]}],
            "parameters": params,
            "variants": records,
        }

        with lock:
            entries[pid] = entry
            counts["parts"] = counts.get("parts", 0) + 1
            if counts["parts"] % 50 == 0:
                save_catalog()      # a long run that gets interrupted still leaves a usable library

    def save_catalog():
        catalog = {"schemaVersion": 1, "name": spec.get("name", "Redbacks Library"),
                   "parts": sorted(entries.values(), key=lambda e: (e.get("category", ""), e["name"].lower()))}
        tmp = catalog_path.with_suffix(".json.tmp")
        tmp.write_text(json.dumps(catalog, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        os.replace(tmp, catalog_path)

    with ThreadPoolExecutor(max_workers=max(1, args.jobs)) as pool:
        for f in [pool.submit(process, i, p) for i, p in enumerate(parts, 1)]:
            f.result()
    ok, skipped = counts["ok"], counts["skipped"]

    if args.include_samples:
        samples = REPO / "samples" / "library"
        cat = json.loads((samples / "catalog.json").read_text(encoding="utf-8"))
        for sp in cat["parts"]:
            for rel in [v.get(k) for v in sp.get("variants", []) for k in ("file", "thumbnail")] + [sp.get("file"), sp.get("thumbnail")]:
                if rel and (samples / rel).exists():
                    (out / rel).parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(samples / rel, out / rel)
            entries[sp["id"]] = sp
        print(f"included {len(cat['parts'])} sample parts")

    save_catalog()
    print(f"\n{ok} downloaded, {skipped} already there, {len(failed)} failed -> {catalog_path}")
    for pid, err in failed:
        print(f"  failed: {pid}: {err}")
    return 0 if not failed else 1


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--sources", default="sources.yaml")
    ap.add_argument("--out", help="output library folder (default from sources.yaml)")
    ap.add_argument("--only", nargs="+")
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--include-samples", action="store_true")
    ap.add_argument("--delay", type=float, default=1.0, help="seconds between downloads per worker (be polite)")
    ap.add_argument("--jobs", type=int, default=6, help="parts downloaded in parallel")
    sys.exit(build(ap.parse_args(argv)))


if __name__ == "__main__":
    main()
