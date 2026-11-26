"""Export configured Onshape parts as individual files for the SolidWorks insert tool.

Usage:
    python export_onshape.py inspect <onshape element url>
    python export_onshape.py export specs/example.yaml [--only ID] [--dry-run] [--force]
                                                         [--no-thumbs] [--max-calls N]

For every part in the spec it works out the list of configuration combinations,
exports one file per combination (Parasolid by default), grabs an isometric
thumbnail, and writes/merges an entry into library/catalog.json.
"""

from __future__ import annotations

import argparse
import hashlib
import itertools
import json
import os
import re
import sys
from pathlib import Path

import yaml

from onshape_client import ElementRef, OnshapeClient, OnshapeError, is_zip, unzip

HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parent.parent

FORMAT_EXT = {"PARASOLID": "x_t", "STEP": "step", "SOLIDWORKS": "sldprt"}
UNIT_ABBREV = {"inch": "in", "millimeter": "mm", "centimeter": "cm", "meter": "m",
               "foot": "ft", "degree": "deg", "radian": "rad"}


# ============================================================ config handling
def classify(param: dict) -> str:
    bt = param.get("btType", "")
    for kind in ("Enum", "Boolean", "Quantity", "String"):
        if kind in bt:
            return kind.lower()
    return "unknown"


def index_params(config_params: list[dict]) -> dict[str, dict]:
    """Map lower-cased parameter name AND id -> normalised parameter info."""
    out: dict[str, dict] = {}
    for p in config_params:
        info = {
            "id": p["parameterId"],
            "name": p.get("parameterName", p["parameterId"]),
            "type": classify(p),
            "raw": p,
        }
        if info["type"] == "enum":
            # display name -> internal option value
            info["options"] = {o.get("optionName", o["option"]): o["option"] for o in p.get("options", [])}
        if info["type"] == "quantity":
            rad = p.get("rangeAndDefault", {})
            info["units"] = UNIT_ABBREV.get(rad.get("units", ""), rad.get("units", ""))
            info["range"] = (rad.get("minValue"), rad.get("maxValue"), rad.get("defaultValue"))
        out[info["name"].lower()] = info
        out[info["id"].lower()] = info
    return out


def lookup(params: dict[str, dict], key: str) -> dict:
    info = params.get(str(key).lower())
    if not info:
        names = sorted({p["name"] for p in params.values()})
        raise ValueError(f"Unknown configuration parameter '{key}'. Available: {names}")
    return info


def expand_values(info: dict, spec_value) -> list:
    """Turn a spec value ('all', a list, or a single value) into display values."""
    if spec_value == "all":
        if info["type"] == "enum":
            return list(info["options"].keys())
        if info["type"] == "boolean":
            return [True, False]
        raise ValueError(f"'all' isn't allowed for {info['type']} parameter '{info['name']}'; list the values.")
    return list(spec_value) if isinstance(spec_value, list) else [spec_value]


def encode_value(info: dict, value) -> str:
    t = info["type"]
    if t == "enum":
        for display, internal in info["options"].items():
            if str(value).lower() in (display.lower(), internal.lower()):
                return internal
        raise ValueError(f"'{value}' isn't an option of '{info['name']}'. Options: {list(info['options'])}")
    if t == "boolean":
        if isinstance(value, str):
            value = value.strip().lower() in ("true", "yes", "1", "on")
        return "true" if value else "false"
    if t == "quantity":
        if isinstance(value, (int, float)):
            return f"{value} {info['units']}".strip()
        return str(value).strip()
    return str(value)


def encode_configuration(values: dict, params: dict[str, dict]) -> str:
    """{'Length': '12 in', 'Type': 'Flanged'} -> 'Length_id=12 in;Type_id=Flanged_opt'."""
    parts = []
    for key, value in values.items():
        info = lookup(params, key)
        parts.append(f"{info['id']}={encode_value(info, value)}")
    return ";".join(parts)


def plan_variants(part: dict, params: dict[str, dict]) -> list[dict]:
    """Return a list of {param display name: value} dicts to export."""
    variants: list[dict] = []
    configs = part.get("configs") or {}
    if configs:
        names = [lookup(params, k)["name"] for k in configs]
        value_lists = [expand_values(lookup(params, k), v) for k, v in configs.items()]
        variants += [dict(zip(names, combo)) for combo in itertools.product(*value_lists)]
    for v in part.get("variants") or []:
        variants.append({lookup(params, k)["name"]: val for k, val in v.items()})
    if not variants:
        variants.append({})  # unconfigured part, or default configuration only
    # validate everything up front so we fail before spending API calls
    for v in variants:
        encode_configuration(v, params)
    return variants


def slugify(values: dict) -> str:
    if not values:
        return "default"
    raw = "__".join(f"{k}-{v}" for k, v in values.items())
    slug = "__".join(re.sub(r"[^A-Za-z0-9.]+", "-", f"{k}-{v}").strip("-") for k, v in values.items())
    if len(slug) > 90:
        slug = slug[:70] + "-" + hashlib.sha1(raw.encode()).hexdigest()[:10]
    return slug


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


# ==================================================================== helpers
def load_env() -> None:
    env = HERE / ".env"
    if not env.exists():
        return
    for line in env.read_text().splitlines():
        line = line.strip()
        if line and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1)
            os.environ.setdefault(k.strip(), v.strip().strip('"').strip("'"))


def make_client(max_calls: int | None) -> OnshapeClient:
    load_env()
    ak, sk = os.environ.get("ONSHAPE_ACCESS_KEY"), os.environ.get("ONSHAPE_SECRET_KEY")
    if not ak or not sk:
        sys.exit("Missing ONSHAPE_ACCESS_KEY / ONSHAPE_SECRET_KEY. Copy .env.example to .env and fill it in.")
    return OnshapeClient(ak, sk, os.environ.get("ONSHAPE_BASE_URL", "https://cad.onshape.com"), max_calls)


def load_catalog(path: Path) -> dict:
    if path.exists():
        return json.loads(path.read_text(encoding="utf-8"))
    return {"schemaVersion": 1, "parts": []}


def save_catalog(path: Path, catalog: dict) -> None:
    catalog["parts"].sort(key=lambda p: (p.get("category", ""), p["id"]))
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(catalog, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


# =================================================================== commands
def cmd_inspect(args) -> None:
    client = make_client(None)
    ref = ElementRef.from_url(args.url)
    etype = client.element_type(ref)
    params = client.configuration(ref)
    print(f"Element type: {etype}")
    if not params:
        print("No configuration parameters.")
    for p in params:
        info = index_params([p])[p["parameterId"].lower()]
        print(f"\n- {info['name']}  (id: {info['id']}, {info['type']})")
        if info["type"] == "enum":
            for display in info["options"]:
                print(f"    • {display}")
        elif info["type"] == "quantity":
            lo, hi, default = info["range"]
            print(f"    range {lo} .. {hi} {info['units']}, default {default}")
        elif info["type"] == "boolean":
            print(f"    default {p.get('defaultValue')}")
    print(f"\nAPI calls used: {client.calls}")


def cmd_export(args) -> None:
    spec_path = Path(args.spec).resolve()
    spec = yaml.safe_load(spec_path.read_text(encoding="utf-8"))
    out_dir = (spec_path.parent / spec.get("output_dir", str(REPO_ROOT / "library"))).resolve()
    default_fmt = (args.format or spec.get("format", "PARASOLID")).upper()
    catalog_path = out_dir / "catalog.json"
    catalog = load_catalog(catalog_path)
    if spec.get("library_name"):
        catalog["name"] = spec["library_name"]
    by_id = {p["id"]: p for p in catalog["parts"]}

    parts = spec.get("parts") or []
    if args.only:
        parts = [p for p in parts if p["id"] in args.only]
        if not parts:
            sys.exit(f"No parts in spec match --only {args.only}")

    client = make_client(args.max_calls)
    exported = skipped = failed = 0

    try:
        for part in parts:
            pid = part["id"]
            fmt = part.get("format", default_fmt).upper()
            ext = FORMAT_EXT.get(fmt)
            if not ext:
                raise ValueError(f"{pid}: unsupported format {fmt}. Use one of {list(FORMAT_EXT)}")
            ref = ElementRef.from_url(part["url"])
            print(f"\n=== {pid}  ({part.get('name', '')})")
            if not ref.is_immutable:
                print("    note: URL points at a workspace (/w/). Export from a version (/v/) "
                      "so re-runs are reproducible.")

            etype = part.get("element_type") or client.element_type(ref)
            params = index_params(client.configuration(ref))
            variants = plan_variants(part, params)
            print(f"    {etype}, {len(variants)} variant(s), format {fmt}")

            if args.dry_run:
                for v in variants:
                    print(f"      {slugify(v):40s}  config='{encode_configuration(v, params)}'")
                continue

            old = by_id.get(pid, {})
            old_variants = {slugify(v["values"]): v for v in old.get("variants", [])}
            records = []

            for values in variants:
                slug = slugify(values)
                config = encode_configuration(values, params)
                rel_file = Path("parts") / pid / f"{slug}.{ext}"
                rel_thumb = Path("thumbs") / pid / f"{slug}.png"
                abs_file, abs_thumb = out_dir / rel_file, out_dir / rel_thumb

                if abs_file.exists() and not args.force:
                    print(f"    skip  {slug} (exists)")
                    rec = old_variants.get(slug) or {}
                    skipped += 1
                else:
                    try:
                        print(f"    export {slug} ...", end="", flush=True)
                        tid = client.start_translation(ref, etype, fmt, config, part.get("part_ids"))
                        file_ids = client.wait_translation(tid)
                        if not file_ids:
                            raise OnshapeError("translation returned no files")
                        blob = client.download_external(ref.did, file_ids[0])
                        if is_zip(blob):
                            files = unzip(blob)
                            if len(files) == 1:
                                blob = next(iter(files.values()))
                            else:
                                # multi-file result (e.g. SOLIDWORKS assembly): keep folder
                                folder = abs_file.with_suffix("")
                                folder.mkdir(parents=True, exist_ok=True)
                                for name, data in files.items():
                                    (folder / Path(name).name).write_bytes(data)
                                rel_file = rel_file.with_suffix("")
                                abs_file = folder
                                blob = None
                        if blob is not None:
                            abs_file.parent.mkdir(parents=True, exist_ok=True)
                            abs_file.write_bytes(blob)
                        print(" ok")
                        exported += 1
                        rec = {}
                    except OnshapeError as e:
                        print(f" FAILED: {e}")
                        failed += 1
                        continue

                if not args.no_thumbs and not abs_thumb.exists():
                    try:
                        png = client.shaded_view_png(ref, etype, config)
                        if png:
                            abs_thumb.parent.mkdir(parents=True, exist_ok=True)
                            abs_thumb.write_bytes(png)
                    except OnshapeError as e:
                        print(f"    thumbnail failed for {slug}: {e}")

                # mate connectors move with the configuration, so fetch them per variant
                connectors = rec.get("connectors") if not args.force else None
                if connectors is None and not args.no_connectors and etype == "PARTSTUDIO":
                    try:
                        connectors = client.mate_connectors(ref, config, part.get("part_ids"))
                        if connectors:
                            print(f"    {len(connectors)} mate connector(s): {', '.join(c['name'] for c in connectors)}")
                    except OnshapeError as e:
                        print(f"    mate connectors failed for {slug}: {e}")

                record = {
                    "values": values,
                    "file": rel_file.as_posix(),
                    "thumbnail": rel_thumb.as_posix() if abs_thumb.exists() else rec.get("thumbnail"),
                    "sha256": sha256(abs_file) if abs_file.is_file() else None,
                }
                if connectors:
                    record["connectors"] = connectors
                records.append(record)

            if not records:
                continue
            # parameters exposed in the add-in = only the values actually exported
            exposed: dict[str, list] = {}
            for r in records:
                for k, v in r["values"].items():
                    exposed.setdefault(k, [])
                    if v not in exposed[k]:
                        exposed[k].append(v)
            entry = {
                "id": pid,
                "name": part.get("name", pid),
                "vendor": part.get("vendor", ""),
                "category": part.get("category", "Uncategorised"),
                "tags": part.get("tags", []),
                "format": fmt,
                "mode": "variants",
                "source": {"url": part["url"], "elementType": etype},
                "properties": part.get("properties", {}),
                "parameters": [{"key": k, "label": k, "type": lookup(params, k)["type"], "options": v}
                               for k, v in exposed.items()],
                "variants": records,
            }
            by_id[pid] = entry
            catalog["parts"] = list(by_id.values())
            save_catalog(catalog_path, catalog)  # save after each part so progress isn't lost
    finally:
        print(f"\nDone. exported={exported} skipped={skipped} failed={failed}  API calls used: {client.calls}")
        if not args.dry_run and (exported or skipped):
            print(f"Catalog: {catalog_path}")


def main(argv=None) -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)

    p_inspect = sub.add_parser("inspect", help="List a part studio/assembly's configuration parameters")
    p_inspect.add_argument("url")
    p_inspect.add_argument("--part-ids", help="Only list connectors owned by these part ids (comma separated)")
    p_inspect.set_defaults(func=cmd_inspect)

    p_export = sub.add_parser("export", help="Export all variants described in a spec file")
    p_export.add_argument("spec")
    p_export.add_argument("--only", nargs="+", help="Only export these part ids")
    p_export.add_argument("--dry-run", action="store_true", help="Show what would be exported (2 API calls per part)")
    p_export.add_argument("--force", action="store_true", help="Re-export files that already exist")
    p_export.add_argument("--no-thumbs", action="store_true", help="Skip thumbnails (saves 1 API call per variant)")
    p_export.add_argument("--no-connectors", action="store_true", help="Skip mate connectors (saves 1 API call per variant)")
    p_export.add_argument("--max-calls", type=int, help="Stop after this many API calls")
    p_export.add_argument("--format", choices=list(FORMAT_EXT), help="Override the spec's format")
    p_export.set_defaults(func=cmd_export)

    args = ap.parse_args(argv)
    try:
        args.func(args)
    except (OnshapeError, ValueError) as e:
        sys.exit(f"Error: {e}")


if __name__ == "__main__":
    main()
