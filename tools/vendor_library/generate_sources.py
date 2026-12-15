"""Turns vendor crawl results into sources.yaml for build_library.py.

    python generate_sources.py --rev crawl/rev.json --gobilda crawl/gobilda.json \
        --andymark crawl/andymark.json --ctre crawl/ctre.json --sds crawl/sds.json --wcp crawl/wcp_csv

Inputs come from crawl_rev.py, crawl_gobilda.py, crawl_wcp.py and shopify_crawl.js (see README.md).

Categories come from product names; goBILDA products of the same series (same name before the
brackets) become one part whose bracketed text is the option, e.g. all "1611 Series Flanged Ball
Bearing (...)" sizes. REV REV-4x-xxxx (DUO / FTC) parts are tagged FTC, other REV parts FRC, goBILDA FTC.
"""

from __future__ import annotations

import argparse
import csv
import json
import re
from collections import OrderedDict
from pathlib import Path

import yaml

HERE = Path(__file__).resolve().parent

# (category, regex on the product name) - first match wins
RULES = [
    ("Field & Game Elements", r"biobuzz|decode|into the deep|reefscape|crescendo|centerstage|power play|scoring element|game element|\bfield\b|perimeter|\bhive\b|driver station"),
    # bare DC motors sold with a pinion or gear on the shaft ("5000 Series 12VDC Motor with 8mm REX Pinion Shaft")
    ("Motors", r"\b\d+ ?v ?dc motor\b"),
    ("Motors", r"(\bkraken\b|falcon 500|\bminion\b)(?!.*(gear|pinion|adapter|spacer|board|pulley|sprocket|hub|shaft|mount|plate))"),
    ("Electronics/Motor Controllers", r"\bspark (max|flex|mini|lite)\b|motor controller|talon|victor"),
    ("Motors/Servos", r"\bservos?\b(?!.*(hub|block|power|bracket|cable|horn|extension|programmer|tester|shaft|mount|plate))"),
    ("Motors", r"\bmotor\b(?!.*(controller|mount|bracket|cable|plate|adapter|shaft|spacer|gearbox|kit|gear|pinion))|\bneo\b(?!.*(cable|adapter))|vortex brushless|yellow jacket|kraken x|falcon 500|\bminion\b|neverest|\bcim\b(?!.*(gear|pinion|plate|mount))"),
    ("Gearboxes", r"planetary|gearbox|cartridge|gear motor|ultraplanetary|maxplanetary|gear reduction"),
    ("Electronics", r"\b(control|expansion|driver|pneumatic|usb|sensor|power distribution) hub\b|^servo hub$|encoder(?!.*(spacer|mount))|sensor|blinkin|radio|power (distribution|module|switch|injector)|battery|fuse|\bled\b|camera|odometry|pinpoint|breakout|limit switch|voltage|breaker|limelight|signal light|\bcan\b|roborio|\bpdh\b|\bpdp\b|canivore|cancoder|pigeon|candle|candi\b|canrange|\bimu\b|\bvrm\b|\bpcm\b|navx|photon|slip ring|meter\b|development board"),
    ("Wheels/Swerve", r"swerve"),
    ("Wheels/Tracks", r"tank.?track|grid-track|\btracks?\b"),
    ("Drivetrain & Chassis", r"chassis|drive ?base|drivetrain|frame only|am14u|kitbot|drive kit"),
    ("Wheels", r"\bwheel|tread|tire|mecanum|omni"),
    ("Motion/Gears", r"\bgear\b|gears\b|\bpinion|worm|miter|bevel|\bdp\b|\bracks?\b"),
    ("Motion/Sprockets & Chain", r"sprocket|chain"),
    ("Motion/Pulleys & Belts", r"pulley|belt"),
    ("Motion/Bearings", r"bearing|bushing|pillow block"),
    ("Structure/Beams", r"\bbeam\b"),
    ("Motion/Hubs & Couplers", r"\bhub\b|coupler|clamping|set-screw|hub mount|adapter|pivot|joint|universal"),
    ("Motion/Shafts & Spacers", r"shaft|spacer|collar|axle|standoff"),
    ("Structure/Brackets & Plates", r"bracket|plate|mount|gusset|corner|pattern|block"),
    ("Structure/Channel & Tube", r"channel|tube|maxtube|extrusion|gorail|rail|\bangle\b"),
    ("Hardware", r"screw|bolt|\bnut|washer|rivet|hardware|thread|zip tie|grommet|retaining ring"),
    ("Linear Motion", r"linear|slide|lead screw|actuator|elevator"),
    ("Pneumatics", r"pneumatic|cylinder|solenoid|compressor|air tank"),
    ("Motion/Springs, Hinges & Linkages", r"hinge|shock|spring|linkage|turnbuckle|rod end|caster|plunger|\bcam\b|spool|turntable|strut|"
                                          r"dowel|v-guide|magnet|shim|reducer|insert|rubber foot|servo horn|connecting link"),
    ("Structure/Sheet & Plastics", r"polycarbonate|\bsheets?\b|acrylic|hdpe|abs\b|carbon fiber"),
    ("Wheels", r"\brim\b|compliant star|\bcog\b"),
    ("Mechanisms", r"shooter|turret|claw|telescope|roller|flywheel|intake|climber|cascad|lift kit|conveyance|launcher|arm component|ratchet|brake|"
                   r"robot platform|mobility kit|structures kit|carrier"),
    ("Structure/Beams", r"\bbeams\b"),
    ("Motion/Hubs & Couplers", r"\bhubs\b|key stock"),
    ("Electronics", r"enclosure|switch|grounding|smart dock|receiver"),
]


# second level, so big folders split into sub-folders: {category: [(sub-folder, regex)]}, first match wins;
# a part that matches none stays in the category itself, next to the sub-folders
SUBFOLDERS = {
    "Electronics": [
        ("Cameras & Vision", r"camera|limelight|photon|vision|pixy"),
        ("Sensors & Encoders", r"encoder|sensor|limit switch|\bimu\b|pigeon|cancoder|canrange|navx|odometry|pinpoint|potentiometer|"
                               r"distance|colou?r|touch|magnetic|gyro|lamprey"),
        ("Lights & LEDs", r"\bled\b|light|blinkin|candle|indicator"),
        ("Power", r"battery|fuse|breaker|power|voltage|regulator|\bbec\b|\bpdh\b|\bpdp\b|\bvrm\b|xt30|powerpole|distribution|"
                  r"switch|grounding|meter\b"),
        ("Control System", r"\bhub\b|roborio|radio|canivore|candi\b|\bpcm\b|\bcan\b|development board|breakout|data port|receiver|dock|"
                           r"enclosure|slip ring|servo programmer"),
    ],
    "Motors": [
        ("Brushless", r"\bneo\b|kraken|falcon|vortex|minion|brushless"),
        ("Brushed & Gear Motors", r"\bcim\b|775|550|\bbag\b|neverest|core hex|hd hex|yellow jacket|gear motor|brushed|window|snow ?blower|motor"),
    ],
    "Gearboxes": [
        ("Planetary", r"planetary|cartridge"),
        ("Spur & Right-Angle", r"toughbox|evo|spur|right angle|90 degree|bevel|gearbox"),
    ],
    "Hardware": [
        ("Screws & Bolts", r"screw|bolt|shcs|bhcs|fhcs"),
        ("Nuts & Washers", r"\bnuts?\b|washer|nut strip"),
        ("Rivets, Rings & Pins", r"rivet|retaining ring|snap ?ring|\bpins?\b|clip|grommet|zip tie"),
    ],
    "Wheels": [
        ("Omni & Mecanum", r"omni|mecanum"),
        ("Compliant & Flex", r"compliant|flex|stealth|sushi|\bstar\b"),
        ("Traction & Colson", r"colson|traction|grip|tread|tire|pneumatic|rhino|grouser|performa"),
        ("Hubs, Rims & Parts", r"\bhubs?\b|\brims?\b|roller|cog|insert"),
    ],
    "Motion/Gears": [
        ("Bevel & Miter", r"bevel|miter"),
        ("Racks & Worms", r"\brack|worm"),
        ("Pinions", r"pinion"),
        ("Spur Gears", r"gear|\bdp\b"),
    ],
    "Motion/Shafts & Spacers": [
        ("Shafts", r"shaft|axle|\bstock\b"),
        ("Spacers & Standoffs", r"spacer|standoff"),
        ("Collars", r"collar"),
    ],
    "Motion/Bearings": [
        ("Bushings", r"bushing"),
        ("Bearing Blocks & Mounts", r"block|mount|pillow|plate|retention"),
        ("Flanged Bearings", r"flange"),
        ("Ball Bearings", r"bearing"),
    ],
    "Structure/Brackets & Plates": [
        ("Gussets & Brackets", r"gusset|bracket|corner|angle|\bl\b"),
        ("Mounts & Blocks", r"mount|block|pillow|clamp"),
        ("Plates", r"plate|pattern"),
    ],
    "Structure/Channel & Tube": [
        ("Channel", r"channel"),
        ("Extrusion & Rail", r"extrusion|\brail\b|gorail|slide|peanut"),
        ("Tube", r"tube|tubing"),
    ],
}


# Final folder layout: FRCDesign's groups (FRCDesignApp's FRCDesignLib), so it reads like the Onshape app; big groups
# keep sub-folders. The RULES above only decide what a part is.
# Longest prefix wins: "Motion/Gears/Pinions" -> "Gears/Pinions".
LAYOUT = [
    ("Hardware", "Fasteners"),
    ("Motion/Bearings", "Bearings & Bushings"),
    ("Motion/Bearings/Bearing Blocks & Mounts", "Shaft & Bearing Accessories/Bearing Blocks & Mounts"),
    ("Motion/Shafts & Spacers", "Spacers & Standoffs"),
    ("Motion/Shafts & Spacers/Spacers & Standoffs", "Spacers & Standoffs"),
    ("Motion/Shafts & Spacers/Shafts", "Extrusions & Shafts/Shafts"),
    ("Motion/Shafts & Spacers/Collars", "Shaft & Bearing Accessories/Collars"),
    ("Motion/Hubs & Couplers", "Shaft & Bearing Accessories/Hubs & Couplers"),
    ("Motion/Gears", "Gears"),
    ("Motion/Pulleys & Belts", "Pulleys & Belt Accessories"),
    ("Motion/Sprockets & Chain", "Sprockets & Chain Accessories"),
    ("Motion/Springs, Hinges & Linkages", "Mechanisms/Springs, Hinges & Linkages"),
    ("Gearboxes/Planetary", "Gearboxes/Planetary"),
    ("Gearboxes/Spur & Right-Angle", "Gearboxes/Spur & Right-Angle"),
    ("Gearboxes", "Gearboxes/Spur & Right-Angle"),
    ("Electronics", "Control System"),
    ("Electronics/Control System", "Control System/Hubs, Radios & CAN"),
    ("Electronics/Cameras & Vision", "Sensors & Cameras/Cameras & Vision"),
    ("Electronics/Sensors & Encoders", "Sensors & Cameras/Sensors & Encoders"),
    ("Motors/Brushless", "Motors & Servos/Brushless Motors"),
    ("Motors/Brushed & Gear Motors", "Motors & Servos/Brushed & Gear Motors"),
    ("Motors/Servos", "Motors & Servos/Servos"),
    ("Motors", "Motors & Servos/Brushless Motors"),
    ("Structure/Brackets & Plates", "Structure"),
    ("Structure/Channel & Tube", "Extrusions & Shafts"),
    ("Wheels/Swerve", "Swerve"),
    ("Linear Motion", "Linear Mechanism Components"),
    ("Drivetrain & Chassis", "Mechanisms/Drivetrains & Chassis"),
    ("Mechanisms", "Mechanisms/Shooters, Intakes & Arms"),
]


def layout(cat: str) -> str:
    """Moves a category into the final folder layout."""
    for old, new in sorted(LAYOUT, key=lambda x: -len(x[0])):
        if cat == old or cat.startswith(old + "/"):
            return new + cat[len(old):]
    return cat


def _main_level(cat: str) -> str:
    """"Motion/Gears/Pinions" -> "Motion/Gears": the category without its sub-folder."""
    for parent in SUBFOLDERS:
        if cat.startswith(parent + "/") and cat.count("/") == parent.count("/") + 1:
            return parent
    return cat


def categorize(name: str) -> str:
    low = name.lower()
    for cat, rx in RULES:
        if re.search(rx, low):
            for sub, srx in SUBFOLDERS.get(cat, []):
                if re.search(srx, low):
                    return f"{cat}/{sub}"
            return cat
    return "Other"


def slug(s: str) -> str:
    return re.sub(r"[^a-z0-9]+", "-", s.lower()).strip("-")[:60]


SKIP = re.compile(r"guidebook|t-shirt|shirt|hoodie|sticker|gift card|repair service|curriculum|book\b|bundle|starter kit|"
                  r"kit of parts|tool kit|license|subscription|cables?\b|wire\b|wiring|adapter cable|organizer|container|"
                  r"\btray\b|\btools?\b|wrench|allen key|hex key|screwdriver|drivers\b|pliers|repair|cart top|zipties|zip ties|"
                  r"resource guide|master .*kit|edu kit|replacement pack|competition table|superpit", re.I)


def rev_sources(path: Path) -> list[dict]:
    out = []
    for p in json.loads(path.read_text(encoding="utf-8")):
        if not p.get("cad") or SKIP.search(p["name"]):
            continue
        name = re.sub(r"[®™�]", "", re.sub(r"\s+", " ", p["name"])).replace("–", "-").strip()
        # REV-4x-xxxx: DUO build system (FTC); REV-31-xxxx: Control/Expansion Hub and sensors used by both;
        # REV-11 / REV-21: ION, SPARK, NEO, MAXSwerve (FRC)
        family = p["sku"].upper()[4:6]
        programs = ["FTC"] if family.startswith("4") else [] if family == "31" else ["FRC"]
        out.append({
            "id": "rev-" + p["sku"][4:].lower(),
            "name": name,
            "vendor": "REV Robotics",
            "category": categorize(name),
            "programs": programs,
            "partNo": p["sku"],
            "page": p["url"],
            "cad": p["cad"],
            "tags": ["rev", p["sku"].lower()],
        })
    return out


def gobilda_sources(path: Path) -> list[dict]:
    groups: "OrderedDict[str, list]" = OrderedDict()
    for p in json.loads(path.read_text(encoding="utf-8")):
        if not p.get("cad") or SKIP.search(p["title"]):
            continue
        title = re.sub(r"[®™�]", "", p["title"])          # ®, ™ and mangled versions
        title = re.sub(r"\s*-\s*goBILDA.*$", "", title, flags=re.I)       # " - goBILDA®" suffix
        title = re.sub(r"\s+", " ", title).strip()
        title = re.sub(r"\s*-\s*\d+\s*pack$", "", title, flags=re.I)
        m = re.match(r"^(.*?)\s*\((.+)\)\s*(.*)$", title)
        base, option = (m.group(1).strip(), (m.group(2) + (" " + m.group(3) if m.group(3) else "")).strip()) if m else (title, "")
        groups.setdefault(base, []).append((option, p))
    out = []
    for base, items in groups.items():
        entry = {
            "id": "gb-" + slug(base),
            "name": base,
            "vendor": "goBILDA",
            "category": categorize(base),
            "programs": ["FTC"],
            "page": items[0][1]["url"],
            "tags": ["gobilda"] + [i[1]["sku"].lower() for i in items if i[1].get("sku")][:20],
        }
        options = [o for o, _ in items]
        if len(items) == 1 or len(set(options)) != len(options) or not all(options):
            # one product, or options we can't tell apart: list each as its own part
            for o, p in items:
                e = dict(entry)
                e["id"] = "gb-" + (p.get("sku") or slug(o or base)).lower()
                e["name"] = base + (f" ({o})" if o else "")
                e["partNo"] = p.get("sku") or ""
                e["page"] = p["url"]
                e["cad"] = p["cad"]
                out.append(e)
            continue
        entry["variants"] = [{"values": {"Option": o}, "cad": p["cad"], "partNo": p.get("sku") or ""} for o, p in items]
        out.append(entry)
    return out


def _clean(name: str) -> str:
    name = re.sub(r"[®™�]", "", name).replace("–", "-").replace("\u00a0", " ")
    return re.sub(r"\s+", " ", name).strip(" -")


def _variants_or_single(entry: dict, files: list) -> list[dict]:
    """files: [(option, url, partNo)] -> one part with an Option parameter, or a plain part for one file."""
    seen, uniq = set(), []
    for o, u, pn in files:
        if u in seen:
            continue
        seen.add(u)
        uniq.append((o, u, pn))
    if not uniq:
        return []
    if len(uniq) == 1:
        e = dict(entry, cad=uniq[0][1], partNo=uniq[0][2])
        return [e]
    opts, out = {}, []
    for o, u, pn in uniq:
        o = o or pn or Path(u.split("?")[0]).stem
        n = opts.get(o.lower(), 0)
        opts[o.lower()] = n + 1
        out.append({"values": {"Option": o if not n else f"{o} ({n + 1})"}, "cad": u, "partNo": pn})
    return [dict(entry, variants=out)]


def _program_andymark(x: dict) -> list[str]:
    blob = " ".join([x.get("pt") or ""] + (x.get("tags") or []) + [x.get("t") or ""])
    return ["FTC"] if re.search(r"\bFTC\b|Tech Challenge|Robits|NeveRest|goBILDA", blob, re.I) else ["FRC"]


def andymark_sources(path: Path) -> list[dict]:
    """shopify_crawl.js output for andymark.com: each product's CAD Files list (documents.andymark.com)."""
    items = json.loads(path.read_text(encoding="utf-8"))["items"]
    claimed, out = set(), []
    for x in items:
        if not x.get("cad") or "Discontinued" in (x.get("tags") or []) or SKIP.search(x["t"]):
            continue
        if re.search(r"bundle|kit of parts", x["t"] + " " + (x.get("pt") or ""), re.I):
            continue
        files = []
        for u in x["cad"]:
            if u in claimed or not re.search(r"\.(step|stp|zip)$", u, re.I):
                continue
            claimed.add(u)
            stem = re.sub(r"%20", " ", Path(u).stem)
            m = re.match(r"^((?:am-[\w-]+\s+)+)(.*)$", stem, re.I)          # "am-4729_pin am-4729_mag ToughBox ..."
            pn, desc = (m.group(1).split()[0], m.group(2)) if m else ("", stem)
            files.append((_clean(desc), u, pn))
        if not files:
            continue
        name = _clean(re.sub(r"\s+-\s+\w[\w ]*:.*$", "", x["t"]))      # "SDS MK4 Swerve Modules - Motor Pinion Type:..." -> base
        cat = categorize(name)
        if cat == "Other":
            cat = categorize(x.get("pt") or "")
        entry = {"id": "am-" + slug(x["h"]), "name": name, "vendor": "AndyMark", "category": cat,
                 "programs": _program_andymark(x), "page": "https://andymark.com/products/" + x["h"],
                 "tags": ["andymark"] + [s[0].lower() for s in x.get("skus", []) if s[0]][:10]}
        out += _variants_or_single(entry, files)
    return out


ACRONYMS = {"htd", "gt2", "dp", "od", "id", "cnc", "x2", "x2i", "x2c", "x2t", "x2s", "x2st", "frc", "ftc", "led", "sls", "fim", "wcp", "ctre", "xl", "xs"}


SPECIAL = {"greyt": "GreyT", "splinexs": "SplineXS", "splinexl": "SplineXL", "talonfx": "TalonFX", "talonfxs": "TalonFXS",
           "kraken": "Kraken", "colson": "Colson", "cancoder": "CANcoder", "superpit": "SuperPit", "throughbore": "ThroughBore"}


def _title(slug_: str) -> str:
    """Page slug -> name: "greyt-shooter-9-5" -> "GreyT Shooter 9.5", "arm-components-1" -> "Arm Components"."""
    slug_ = re.sub(r"-1$", "", slug_)                       # Shopify's duplicate-handle suffix
    slug_ = re.sub(r"(?<!\d)(?<!\d-)(1-2|1-4|3-4|3-8|5-8|7-8|1-8|3-16|5-16|7-16)(?![\d])", lambda m: m.group(1).replace("-", "/"), slug_)
    slug_ = re.sub(r"(?<=\d)-(?=\d)", ".", slug_)           # 9-5 -> 9.5
    words = slug_.replace("-", " ").split()
    return " ".join(SPECIAL.get(w) or (w.upper() if w in ACRONYMS or re.match(r"^\d+(dp|t|mm)$", w) else w.capitalize())
                    for w in words)


def wcp_sources(folder: Path) -> list[dict]:
    """crawl_wcp.py output: one CSV per wcproducts.com product page (P/N, Description, ..., CAD URL)."""
    out = []
    for f in sorted(folder.glob("*.csv")):
        rows = [r for r in csv.reader(f.read_text(encoding="utf-8").splitlines(True))]
        files = [(_clean(r[1]), r[3].strip(), r[0].strip()) for r in rows
                 if len(r) > 3 and r[0].upper().startswith("WCP") and re.match(r"https?://\S+\.(step|stp|zip)$", r[3].strip(), re.I)]
        if not files:
            continue
        name = _title(f.stem)
        if SKIP.search(name):
            continue
        # a WCP page can mix things (the Kraken page lists motors, spacers, pulleys and gears): one part per
        # category, unless the page is a mechanism/system where everything belongs together
        page_full = categorize(name)
        page_cat = _main_level(page_full)
        row_full = [categorize(o) for o, _, _ in files]
        row_cats = [page_cat if page_cat in ("Wheels/Swerve", "Drivetrain & Chassis", "Mechanisms") else _main_level(c) for c in row_full]
        counts = {c: row_cats.count(c) for c in row_cats}
        main = page_cat if page_cat != "Other" else max(counts, key=lambda c: (c != "Other", counts[c]))
        by_cat: "OrderedDict[str, list]" = OrderedDict()
        for (o, u, pn), c in zip(files, row_cats):
            # only a real group (3+ items) gets its own part; stragglers stay with the page's main category
            by_cat.setdefault(c if c != "Other" and c != main and counts[c] >= 3 else main, []).append((o, u, pn))
        if len(by_cat) > 1 and len(by_cat.get(main, [])) >= 0.6 * len(files):
            by_cat = OrderedDict([(main, files)])               # mostly one thing: keep the page together
        sub_of = {}                                             # each group's sub-folder: the page's own, else its rows' most common
        for (o, u, pn), c, full in zip(files, row_cats, row_full):
            sub_of.setdefault(c, []).append(full)
        for cat, group in by_cat.items():
            split = len(by_cat) > 1
            leaf = cat.split("/")[-1]
            fulls = [full for (_, u, _), full in zip(files, row_full) if any(u == g[1] for g in group)]
            full_cat = page_full if _main_level(page_full) == cat else max(set(fulls), key=fulls.count) if fulls else cat
            if _main_level(full_cat) != cat:
                full_cat = cat
            entry = {"id": "wcp-" + slug(f.stem) + ("-" + slug(leaf) if split else ""),
                     "name": f"{name} - {leaf}" if split and leaf.lower() not in name.lower() else name,
                     "vendor": "WCP", "category": full_cat, "programs": ["FRC"],
                     "page": "https://wcproducts.com/products/" + f.stem, "tags": ["wcp"] + [pn.lower() for _, _, pn in group][:20]}
            out += _variants_or_single(entry, group)
    return out


def _shopify_simple(path: Path, vendor: str, prefix: str, host_ok, page_root: str, programs=("FRC",)) -> list[dict]:
    out = []
    for x in json.loads(path.read_text(encoding="utf-8"))["items"]:
        cads = [u for u in (x.get("cad") or []) if host_ok(u)]
        if not cads or SKIP.search(x["t"]) or re.search(r"discontinued", x["t"], re.I):
            continue
        # prefer STEP over Parasolid when a page offers both of the same model
        steps = [u for u in cads if re.search(r"\.(step|stp)(\?|$)", u, re.I)] or cads
        name = _clean(re.sub(r"\s*[-:]\s.*$", "", x["t"]))              # "CANivore- CAN FD Bus Expansion" -> "CANivore"
        sku = next((s[0] for s in x.get("skus", []) if s[0]), "")
        files = [(_clean(re.sub(r"%20|%2C", " ", Path(u.split("?")[0]).stem)), u, sku if len(steps) == 1 else "") for u in steps]
        entry = {"id": prefix + slug(x["h"]), "name": name, "vendor": vendor, "category": categorize(name + " " + (x.get("pt") or "")),
                 "programs": list(programs), "page": page_root + x["h"], "tags": [vendor.lower()] + [s[0].lower() for s in x.get("skus", []) if s[0]][:10]}
        out += _variants_or_single(entry, files)
    return out


def ctre_sources(path: Path) -> list[dict]:
    """CTRE's own devices (WCP mechanical parts come from the WCP sheets instead)."""
    return _shopify_simple(path, "CTRE", "ctre-", lambda u: "/wcp/" not in u and "wcproducts" not in u,
                           "https://store.ctr-electronics.com/products/")


def sds_sources(path: Path) -> list[dict]:
    return _shopify_simple(path, "SDS", "sds-", lambda u: "dropbox.com" in u or u.lower().endswith((".step", ".stp", ".zip")),
                           "https://www.swervedrivespecialties.com/products/")


# goBILDA's Yellow Jacket motors as ONE part with Speed and Shaft dropdowns, like ConfigLib's "Motors (GB)" in
# FRCDesignApp, instead of one part per series. Shafts by part number prefix, in dropdown order.
YJ_SHAFTS = [
    ("5203-2402", "8mm REX, 24mm (5203)"),
    ("5204-8002", "8mm REX, 80mm (5204)"),
    ("5202-2402", "6mm D, 24mm, 36mm gearbox (5202)"),
    ("5202-0002", "6mm D, 24mm (5202, older)"),
    ("5000-0002-4008", "8mm REX pinion shaft (5000)"),
    ("5000-0002-0001", "Plain motor shaft (5000)"),
]
YJ_ID = "gb-yellow-jacket-motor"
BARE = "6000 RPM, bare motor (no gearbox)"
YJ_DEFAULT = "5203-2402-0019"                          # 312 RPM, 8mm REX: the usual pick


def merge_yellow_jackets(parts: list[dict]) -> list[dict]:
    def shaft(pn):
        return next((label for prefix, label in YJ_SHAFTS if pn.startswith(prefix)), None)

    rows, members = [], []
    for p in parts:
        own = []
        for v in p.get("variants") or [{"values": {"Option": p["name"]}, "cad": p.get("cad"), "partNo": p.get("partNo", "")}]:
            pn, text = v.get("partNo") or "", next(iter(v["values"].values()), p["name"])
            s = shaft(pn)
            if not s or not v.get("cad"):
                continue
            if pn.startswith("5000-"):
                rpm, speed = 6000, BARE
            else:
                ratio = re.search(r"([\d.]+):1 Ratio", text)
                rpm = re.search(r"(\d+) RPM", text)
                if not (ratio and rpm):
                    continue
                rpm = int(rpm.group(1))
                speed = f"{rpm} RPM ({ratio.group(1)}:1)"
            own.append((rpm, speed == BARE, [l for _, l in YJ_SHAFTS].index(s), {"values": {"Speed": speed, "Shaft": s}, "cad": v["cad"], "partNo": pn}))
        if own and len(own) == len(p.get("variants") or [0]):     # only parts whose every file fits the dropdowns
            rows += own
            members.append(p["id"])
    if not rows:
        return parts
    members = set(members)
    first = next(p for p in parts if p["id"] in members)
    rows.sort(key=lambda r: (-r[0], r[1], r[2]))            # fastest first, the 1:1 gearbox before the bare motor
    pns = [r[3]["partNo"] for r in rows]
    merged = {"id": YJ_ID, "name": "Yellow Jacket Motor (goBILDA)", "vendor": "goBILDA", "category": first["category"],
              "programs": first.get("programs", []), "page": "https://www.gobilda.com/yellow-jacket-planetary-gear-motors/",
              "tags": ["gobilda", "yellow jacket", "5202", "5203", "5204", "5000", "12vdc", "motor"] + pns,
              # the dropdowns' order (build_library otherwise lists options in file order); the first file is the default
              "options": {"Speed": list(dict.fromkeys(r[3]["values"]["Speed"] for r in rows)), "Shaft": [l for _, l in YJ_SHAFTS]},
              "variants": sorted((r[3] for r in rows), key=lambda v: v["partNo"] != YJ_DEFAULT)}
    return [merged] + [p for p in parts if p["id"] not in members]


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--rev", type=Path)
    ap.add_argument("--gobilda", type=Path)
    ap.add_argument("--andymark", type=Path)
    ap.add_argument("--ctre", type=Path)
    ap.add_argument("--sds", type=Path)
    ap.add_argument("--wcp", type=Path, help="folder of WCP CAD-table CSVs")
    ap.add_argument("--out", type=Path, default=HERE / "sources.yaml")
    a = ap.parse_args()
    parts = []
    if a.rev:
        parts += rev_sources(a.rev)
    if a.gobilda:
        parts += merge_yellow_jackets(gobilda_sources(a.gobilda))
    if a.andymark:
        parts += andymark_sources(a.andymark)
    if a.wcp:
        parts += wcp_sources(a.wcp)
    if a.ctre:
        parts += ctre_sources(a.ctre)
    if a.sds:
        parts += sds_sources(a.sds)
    # bearings, screws, nuts etc. are common to FRC and FTC: show them on both tabs, except goBILDA and REV DUO
    # parts, which stay FTC-only like the rest of those systems
    for p in parts:
        if p["vendor"] not in ("goBILDA",) and not p.get("partNo", "").upper().startswith("REV-4") and \
                (p["category"].startswith("Hardware") or p["category"].startswith("Motion/Bearings")):
            p["programs"] = []
    for p in parts:
        p["category"] = layout(p["category"])
    # hand-added parts (already in the final category layout)
    # and FRCDesignApp parts exported from Onshape (tools/onshape_export/collect_browser_export.py)
    for extra in (HERE / "extra_parts.yaml", HERE / "frcdesign_parts.yaml"):
        if extra.exists():
            parts += yaml.safe_load(extra.read_text(encoding="utf-8")).get("parts") or []
    # unique ids
    seen = {}
    for p in parts:
        n = seen.get(p["id"], 0)
        seen[p["id"]] = n + 1
        if n:
            p["id"] = f"{p['id']}-{n + 1}"
    from build_library import removed_ids
    removed = removed_ids()
    parts = [p for p in parts if p["id"] not in removed]
    # outside the repo, OneDrive/Dropbox sync and AppData (which sandboxed apps virtualise): several GB of vendor CAD
    doc = {"name": "Redbacks Library", "output_dir": "%USERPROFILE%/RedbacksDesignLib/vendor-library",
           "local_dir": "%USERPROFILE%/OnshapeExport/library", "parts": parts}
    header = ("# Generated by generate_sources.py from the vendors' own catalogues. Each 'cad' link is the vendor's\n"
              "# official download; build_library.py fetches them into output_dir (never committed).\n")
    a.out.write_text(header + yaml.safe_dump(doc, sort_keys=False, allow_unicode=True, width=200), encoding="utf-8")
    cats = {}
    for p in parts:
        cats[p["category"]] = cats.get(p["category"], 0) + 1
    print(f"{len(parts)} parts ({sum(len(p.get('variants', [])) or 1 for p in parts)} files) -> {a.out}")
    for c, n in sorted(cats.items()):
        print(f"  {n:4d}  {c}")


if __name__ == "__main__":
    main()
