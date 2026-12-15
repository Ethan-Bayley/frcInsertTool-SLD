"""Turns FRCDesignApp parts exported by hand from Onshape's browser UI (no API keys) into library parts.

    python collect_browser_export.py            # collect the STEPs, write frcdesign_parts.yaml, update sources.yaml

FTC: ConfigLib (FRCDesignApp's FTC library) was exported the same way, in batches f01.zip, f02.zip ... logged in
<export>/ftc-batches.tsv, with ids like ft012-3 from specs/frcdesign-ftc-export-order.json (assemblies: a-ft<id>.step).
Those parts go on the FTC tab.

The export inserted each FRCDesignLib / ConfigLib version into an Onshape assembly and exported it as STEP, in
batches (b01.zip ... b20.zip in Downloads, logged in <export>/batches.tsv) and, for assemblies, one STEP each
(<export>/assemblies/a-<id>.step, logged in assemblies.tsv). Every version has an id like fd012-3: part 12 of
specs/frcdesign-export-order.json, its 4th version.

This copies each version's STEP to <export>/library/<id>.step, then writes tools/vendor_library/frcdesign_parts.yaml
(one part per FRCDesignApp part, with an Option dropdown for its versions; cad: local:<id>.step) and puts those parts
into sources.yaml. build_library.py reads local: files from sources.yaml's local_dir. The STEP files stay outside the
repo, like all vendor CAD.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import sys
import zipfile
from pathlib import Path

import yaml

HERE = Path(__file__).resolve().parent
VL = HERE.parent / "vendor_library"
sys.path.insert(0, str(VL))
from generate_sources import categorize, layout  # noqa: E402

VENDORS = {"REV": "REV", "WCP": "WCP", "VEX": "VEX", "AM": "AndyMark", "TTB": "ThriftyBot", "CTRE": "CTRE",
           "SDS": "SDS", "LAI": "Lucky Ape Industries", "MCM": "McMaster-Carr", "SWYFT": "Swyft", "Swyft": "Swyft",
           "GB": "goBILDA", "KOP": "KOP", "Redux": "Redux", "8020": "80/20", "Brainboxes": "Brainboxes",
           "Luma": "Luma", "Limelight": "Limelight", "PWF": "Playing With Fusion", "AXON": "Axon",
           "MB": "Melonbotics"}
# ConfigLib (FTC) parts whose name says too little: name -> (library name, folder)
FTC_RENAME = {"Hubs (REV)": ("Control Hub & Expansion Hub (REV)", "Control System/Hubs, Radios & CAN"),
              "Motors (GB)": ("Yellow Jacket Motors (GB)", "Motors & Servos/Brushed & Gear Motors"),
              "Motors (REV)": ("HD Hex Motors (REV)", "Motors & Servos/Brushed & Gear Motors"),
              "Motors (SWYFT)": ("Motors (SWYFT)", "Motors & Servos/Brushed & Gear Motors")}
# ConfigLib parts the name sorts into the wrong folder: library name -> folder
FTC_FOLDER = {"Shims (GB)": "Spacers & Standoffs", "Clamping Collars (GB)": "Shaft & Bearing Accessories/Collars",
              "4-Bar Odo Pod (GB)": "Sensors & Cameras/Sensors & Encoders",
              "Swingarm Odo Pod (GB)": "Sensors & Cameras/Sensors & Encoders",
              "Octoquad": "Sensors & Cameras/Sensors & Encoders", "Slip Ring (BSRKR)": "Control System",
              "Linear Rail": "Linear Mechanism Components", "Disks (GB)": "Structure/Plates",
              "Carbon Fiber Connectors (OS)": "Structure/Mounts & Blocks",
              "Hub-Mount Control Arms (GB)": "Mechanisms/Shooters, Intakes & Arms",
              "Clamping Control Arm (GB)": "Mechanisms/Shooters, Intakes & Arms"}
SKIP_PREFIX = ("S - ",)
# files the batch notes name but don't map: (batch, file in zip) -> id
NOTED = {("b02", "Assembly 1 - 4- Brass Flywheel (1-2- Triangle Bore).step"): "fd014-0",
         ("b03", "Assembly 1.step"): "fd015-0"}        # FRCDesignApp's "S - " items are goBILDA/FTC structure


def san(s: str) -> str:
    """Onshape's file-name form of a part name: quotes and slashes become dashes."""
    return s.replace('"', "-").replace("/", "-")


def batch_files(export: Path, downloads: Path, order: list[dict]) -> dict[str, tuple[Path, str]]:
    """id -> (zip or step, name inside the zip or '') from batches.tsv; b02/b03 were logged as notes only, so map
    their files by name to the ids their note lists."""
    found: dict[str, tuple[Path, str]] = {}
    notes: dict[str, str] = {}
    for line in (export / "batches.tsv").read_text(encoding="utf-8").splitlines():
        if line.startswith("#"):
            m = re.match(r"# (b\d\d):", line)
            if m:
                notes[m.group(1)] = notes.get(m.group(1), "") + line
            continue
        cols = line.split("\t")
        if len(cols) < 3 or cols[0] == "zip":
            continue
        src, inner, fid = cols[0], cols[1], cols[2].strip()
        found[fid] = (downloads / src, "" if inner == "-" else inner)
    for (b, name), fid in NOTED.items():
        found.setdefault(fid, (downloads / f"{b}.zip", name))
    by_id = {x["file"]: x for x in order}
    for b in ("b02", "b03"):
        z = downloads / f"{b}.zip"
        if not z.exists() or b not in notes:
            continue
        # ids named in the note: fd012-0..4, fd013-0/1, fd014-0
        ids = []
        for m in re.finditer(r"fd(\d{3})-(\d)(?:\.\.(\d)|((?:/\d)+))?", notes[b]):
            n, a = m.group(1), int(m.group(2))
            if m.group(3):
                ks = range(a, int(m.group(3)) + 1)
            elif m.group(4):
                ks = [a] + [int(k) for k in m.group(4).strip("/").split("/")]
            else:
                ks = [a]
            ids += [f"fd{n}-{k}" for k in ks]
        ids = [i for i in ids if i in by_id and i not in found]
        for name in zipfile.ZipFile(z).namelist():
            if not name.startswith("Assembly 1 - "):
                continue
            stem = name[len("Assembly 1 - "):-len(".step")]
            hit = next((i for i in ids if san(by_id[i]["pickName"]) == stem), None) or \
                next((i for i in ids if re.sub(r" \([^()]*\)$", "", san(by_id[i]["pickName"])) == stem), None)
            if hit:
                found[hit] = (z, name)
                ids.remove(hit)
    return found


def ftc_batch_files(export: Path, downloads: Path) -> dict[str, tuple[Path, str]]:
    """id -> (zip, name inside it) from ftc-batches.tsv."""
    found: dict[str, tuple[Path, str]] = {}
    tsv = export / "ftc-batches.tsv"
    if tsv.exists():
        for line in tsv.read_text(encoding="utf-8").splitlines():
            cols = line.split("\t")
            if len(cols) >= 3 and not line.startswith(("#", "zip\t")):
                found[cols[2].strip()] = (downloads / cols[0], cols[1])
    return found


def collect(export: Path, downloads: Path, order: list[dict], ftc: bool = False) -> dict[str, Path]:
    out = export / "library"
    out.mkdir(parents=True, exist_ok=True)
    files: dict[str, Path] = {}
    batches = ftc_batch_files(export, downloads) if ftc else batch_files(export, downloads, order)
    for fid, (src, inner) in batches.items():
        dest = out / f"{fid}.step"
        if not src.exists():
            print(f"  missing {src}")
            continue
        if not dest.exists():
            if inner:
                dest.write_bytes(zipfile.ZipFile(src).read(inner))
            else:
                shutil.copy2(src, dest)
        files[fid] = dest
    # whole assemblies, exported one STEP each, win over the parts export of the same version
    for a in sorted((export / "assemblies").glob("a-ft*.step" if ftc else "a-fd*.step")):
        fid = a.stem[2:]
        dest = out / f"{fid}.step"
        if not dest.exists() or dest.stat().st_size != a.stat().st_size:
            shutil.copy2(a, dest)
        files[fid] = dest
    return files


def vendor_of(name: str, vendors: list[str]) -> str:
    m = re.search(r"\(([^()]+)\)\s*$", name)
    if m and m.group(1) in VENDORS:
        return VENDORS[m.group(1)]
    if name.startswith("Limelight"):
        return "Limelight"
    if len(vendors) == 1:
        return VENDORS.get(vendors[0], vendors[0])
    return "FRCDesignLib"


# FRCDesignApp groups that aren't library folders
GROUPS = {"Bumper Mounting": "Structure/Mounts & Blocks", "Shafts & Collars & Bearings": "Shaft & Bearing Accessories",
          "Gears & Gearboxes": "Gearboxes", "Pulleys & Sprockets": "Pulleys & Belt Accessories",
          "Standoffs, Spacers, & Beams": "Spacers & Standoffs", "Electronics": "Control System"}


def category_of(name: str, group: str, loose: bool = False) -> str:
    """The library folder: the name's own category when it agrees with the FRCDesignApp group, else the group.
    loose (ConfigLib, whose groups are broad, e.g. bearings under "Shafts & Collars & Bearings"): any category the
    name finds wins."""
    group = GROUPS.get(group, group)
    c = layout(categorize(name))
    if loose and c != "Other":
        return c
    return c if c.split("/")[0] == group else group


def slug(s: str) -> str:
    return re.sub(r"-+", "-", re.sub(r"[^a-z0-9]+", "-", s.lower())).strip("-")


def parts_yaml(order: list[dict], shortlist: list[dict], files: dict[str, Path], ftc: bool = False) -> list[dict]:
    meta = {x["insertableId"]: x for x in shortlist}
    if ftc:        # the FTC order carries its own document ids
        meta = {x["insertableId"]: x for x in order}
    groups: dict[str, list[dict]] = {}
    for x in order:
        if x["file"] in files and (ftc or not x["name"].startswith(SKIP_PREFIX)):
            groups.setdefault(x["file"].split("-")[0], []).append(x)
    parts = []
    for num, vs in sorted(groups.items()):
        first = vs[0]
        sl = meta.get(first["insertableId"], {})
        name = first["name"]
        folder = None
        if ftc:    # ConfigLib's "S - " (simple) and "C - " (configurable) prefixes
            name, folder = FTC_RENAME.get(name, (" ".join(re.sub(r"^[SC] -\s+", "", name).split()), None))
            folder = folder or FTC_FOLDER.get(name)
        page = (f"https://cad.onshape.com/documents/{sl['documentId']}/v/{sl['versionId']}/e/{sl['elementId']}"
                if sl.get("documentId") else "")
        p = {
            "id": f"frcdesign-{'ftc-' if ftc else ''}{slug(name)}",
            "name": name,
            "vendor": vendor_of(name, sl.get("vendors", [])),
            "category": folder or category_of(name, first["group"], loose=ftc),
            "programs": ["FTC" if ftc else "FRC"],
            "page": page,
            "tags": ["frcdesign", "frcdesignlib" if first["lib"] == "frc-design-lib" else "configlib", "onshape"],
        }
        vs = sorted(vs, key=lambda x: int(x["file"].split("-")[1]))
        if len(vs) == 1:
            p["cad"] = f"local:{vs[0]['file']}.step"
            if vs[0]["partNumber"]:
                p["partNo"] = vs[0]["partNumber"]
        else:
            seen, variants = set(), []
            for x in vs:
                opt = x["pickName"]
                if opt in seen:            # same name, another configuration
                    opt = f"{opt} [{x['file'].split('-')[1]}]"
                seen.add(opt)
                v = {"values": {"Option": opt}, "cad": f"local:{x['file']}.step"}
                if x["partNumber"]:
                    v["partNo"] = x["partNumber"]
                variants.append(v)
            p["variants"] = variants
        parts.append(p)
    # unique ids (FRCDesignLib and ConfigLib can share a name)
    seen_ids: dict[str, int] = {}
    for p in parts:
        n = seen_ids.get(p["id"], 0)
        seen_ids[p["id"]] = n + 1
        if n:
            p["id"] = f"{p['id']}-{n + 1}"
    return parts


def main():
    home = Path(os.environ["USERPROFILE"])
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--export", type=Path, default=home / "OnshapeExport")
    ap.add_argument("--downloads", type=Path, default=home / "Downloads")
    ap.add_argument("--no-sources", action="store_true", help="don't put the parts into sources.yaml")
    a = ap.parse_args()
    order = json.loads((HERE / "specs" / "frcdesign-export-order.json").read_text(encoding="utf-8"))
    shortlist = json.loads((HERE / "specs" / "frcdesign-shortlist.json").read_text(encoding="utf-8"))
    files = collect(a.export, a.downloads, order)
    parts = parts_yaml(order, shortlist, files)
    ftc_spec = HERE / "specs" / "frcdesign-ftc-export-order.json"
    ftc_order = json.loads(ftc_spec.read_text(encoding="utf-8")) if ftc_spec.exists() else []
    ftc_files = collect(a.export, a.downloads, ftc_order, ftc=True)
    ftc_parts = parts_yaml(ftc_order, [], ftc_files, ftc=True)
    print(f"FTC: {len(ftc_files)} STEP files, {len(ftc_parts)} parts")
    parts += ftc_parts
    files.update(ftc_files)
    nfiles = sum(len(p.get("variants", [])) or 1 for p in parts)
    head = ("# Generated by tools/onshape_export/collect_browser_export.py: FRCDesignApp parts exported from Onshape's\n"
            "# browser UI. 'local:' files are read from sources.yaml's local_dir (never committed).\n")
    (VL / "frcdesign_parts.yaml").write_text(
        head + yaml.safe_dump({"parts": parts}, sort_keys=False, allow_unicode=True, width=200), encoding="utf-8")
    print(f"{len(files)} STEP files in {a.export / 'library'}; {len(parts)} parts ({nfiles} files) -> frcdesign_parts.yaml")
    missing = [x["file"] for x in order + ftc_order if x["file"] not in files]
    print(f"not exported ({len(missing)}): {' '.join(missing)}")
    if not a.no_sources:
        src = VL / "sources.yaml"
        text = src.read_text(encoding="utf-8")
        header = "".join(l for l in text.splitlines(True) if l.startswith("#"))
        doc = yaml.safe_load(text)
        doc.setdefault("local_dir", "%USERPROFILE%/OnshapeExport/library")
        doc["parts"] = [p for p in doc["parts"] if not p["id"].startswith("frcdesign-")] + parts
        src.write_text(header + yaml.safe_dump(doc, sort_keys=False, allow_unicode=True, width=200), encoding="utf-8")
        print(f"sources.yaml: {len(doc['parts'])} parts")


if __name__ == "__main__":
    main()
