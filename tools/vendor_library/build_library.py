"""Builds a Redbacks Design Lib parts library from vendors' own CAD downloads.

    python build_library.py                     # download everything in sources.yaml into ../../vendor-library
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
import shutil
import sys
import time
import zipfile
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

import yaml

HERE = Path(__file__).resolve().parent
REPO = HERE.parent.parent
UA = {"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RedbacksDesignLib/1.0"}
CAD_EXT = (".step", ".stp", ".x_t", ".x_b", ".sldprt", ".sldasm", ".igs", ".iges")
MAX_BYTES = 120 * 1024 * 1024  # skip giant downloads (whole robots etc.)


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def download(url: str) -> bytes:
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


def safe(s: str) -> str:
    return "".join(c if c.isalnum() or c in "-_." else "-" for c in s).strip("-")


def build(args) -> int:
    spec = yaml.safe_load((HERE / args.sources).read_text(encoding="utf-8"))
    out = (HERE / spec.get("output_dir", "../../vendor-library")).resolve() if not args.out else Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    catalog_path = out / "catalog.json"
    old = {}
    if catalog_path.exists():
        old = {p["id"]: p for p in json.loads(catalog_path.read_text(encoding="utf-8")).get("parts", [])}

    parts = spec.get("parts") or []
    if args.only:
        parts = [p for p in parts if p["id"] in args.only]
    entries, ok, skipped, failed = dict(old), 0, 0, []

    def fetch(url: str, dest_dir: Path, stem: str) -> Path:
        """Downloads one CAD file (unzipping if needed) into dest_dir as <stem>.<ext>."""
        data = download(url)
        dest_dir.mkdir(parents=True, exist_ok=True)
        if data[:4] == b"PK\x03\x04":
            with zipfile.ZipFile(io.BytesIO(data)) as zf:
                name = pick_cad(zf.namelist())
                if not name:
                    raise ValueError("zip has no CAD file")
                f = dest_dir / (safe(stem) + Path(name).suffix.lower())
                f.write_bytes(zf.read(name))
                return f
        ext = Path(url.split("?")[0]).suffix.lower()
        if ext not in CAD_EXT and data[:200].lstrip().upper().startswith(b"ISO-10303"):
            ext = ".step"
        if ext not in CAD_EXT:
            raise ValueError("not a CAD file")
        f = dest_dir / (safe(stem) + ext)
        f.write_bytes(data)
        return f

    for i, p in enumerate(parts, 1):
        pid = p["id"]
        part_dir = out / "parts" / pid
        prefix = f"[{i}/{len(parts)}] {pid:34s}"
        # a part is either one file ("cad") or several option combinations ("variants": [{values, cad, partNo}])
        wanted = p.get("variants") or [{"values": {}, "cad": p["cad"], "partNo": p.get("partNo", "")}]
        prev = old.get(pid, {})
        prev_thumbs = {json.dumps(v.get("values", {}), sort_keys=True): v.get("thumbnail") for v in prev.get("variants", [])}
        records, part_failed = [], False
        for v in wanted:
            stem = "-".join(safe(str(x)) for x in v["values"].values()) or pid
            existing = [f for f in part_dir.glob(safe(stem) + ".*") if f.suffix.lower() in CAD_EXT] if part_dir.exists() else []
            try:
                if existing and not args.force:
                    cad_file = existing[0]
                    skipped += 1
                else:
                    for f in existing:
                        f.unlink()
                    cad_file = fetch(v["cad"], part_dir, stem)
                    ok += 1
                    time.sleep(args.delay)
            except Exception as e:
                failed.append((f"{pid} {v['values'] or ''}".strip(), str(e)))
                part_failed = True
                continue
            rec = {"values": v["values"], "file": cad_file.relative_to(out).as_posix(), "sha256": sha256(cad_file)}
            thumb = prev_thumbs.get(json.dumps(v["values"], sort_keys=True))
            if thumb and (out / thumb).exists():
                rec["thumbnail"] = thumb
            if v.get("partNo"):
                rec["partNo"] = v["partNo"]
            records.append(rec)
        print(f"{prefix} {len(records)}/{len(wanted)} file(s)" + (" (some FAILED)" if part_failed else ""))
        if not records:
            continue

        props = {"PartNo": p.get("partNo", "") if len(records) == 1 else "", "Url": p.get("page", "")}
        props.update(p.get("properties") or {})
        params = []
        for key in (records[0]["values"] or {}):
            opts = []
            for r in records:
                if r["values"][key] not in opts:
                    opts.append(r["values"][key])
            params.append({"key": key, "label": key, "type": "enum", "options": opts})
        entries[pid] = {
            "id": pid,
            "name": p["name"],
            "vendor": p.get("vendor", ""),
            "category": p.get("category", "Uncategorised"),
            "tags": p.get("tags", []),
            # FRC / FTC tab in the add-in; leave out for parts used by both
            **({"programs": p["programs"]} if p.get("programs") else {}),
            "format": Path(rel).suffix.lstrip(".").upper(),
            "mode": "variants",
            "source": {"cad": p["cad"], "page": p.get("page", "")},
            "properties": {k: v for k, v in props.items() if v},
            # every vendor part gets its part origin as a connector, so "Mate by" works out of the box
            "connectors": [{"name": "Origin", "origin": [0, 0, 0], "x": [1, 0, 0], "z": [0, 0, 1]}],
            "parameters": params,
            "variants": records,
        }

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

    catalog = {"schemaVersion": 1, "name": spec.get("name", "Redbacks Library"),
               "parts": sorted(entries.values(), key=lambda e: (e.get("category", ""), e["name"].lower()))}
    catalog_path.write_text(json.dumps(catalog, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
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
    ap.add_argument("--delay", type=float, default=1.0, help="seconds between downloads (be polite)")
    sys.exit(build(ap.parse_args(argv)))


if __name__ == "__main__":
    main()
