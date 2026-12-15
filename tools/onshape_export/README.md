# Onshape → library export

Exports each configuration of an Onshape Part Studio/Assembly as its own file, takes an
isometric thumbnail of each, and writes `library/catalog.json` for the SolidWorks add-in.

## Setup (once)

```powershell
cd tools/onshape_export
pip install -r requirements.txt
copy .env.example .env      # then paste your API keys into .env
```

Get keys at <https://dev-portal.onshape.com/keys>. Read access is all this needs.

## Use

1. **See what a part's configs are called:**
   ```powershell
   python export_onshape.py inspect "https://cad.onshape.com/documents/<did>/v/<vid>/e/<eid>"
   ```
2. **Add it to a spec** (copy `specs/example.yaml`). Use `all` for dropdowns/booleans, and list
   the values you want for lengths and other numbers.
3. **Dry run** to check names and variant counts (2 API calls per part):
   ```powershell
   python export_onshape.py export specs/example.yaml --dry-run
   ```
4. **Export:**
   ```powershell
   python export_onshape.py export specs/example.yaml
   ```
   Re-running skips files that already exist, so add parts and run again. Use `--only <id>` for a single part,
   `--force` to re-export, `--no-thumbs` to save calls, and `--max-calls N` as a safety cap.

Output:
```
library/
  catalog.json
  parts/<id>/<variant>.x_t
  thumbs/<id>/<variant>.png
```

## FRCDesignApp parts, without API keys

`specs/frcdesign-shortlist.md` lists the FRCDesignApp parts teams insert most. They were exported by hand from Onshape's
browser UI (each version inserted into an assembly, then exported as STEP), so no API calls were used. To turn those
exports into library parts:

```powershell
python collect_browser_export.py     # STEPs -> %USERPROFILE%\OnshapeExport\library, parts -> sources.yaml
cd ..\vendor_library
python build_library.py --only <the frcdesign-... ids it lists>   # or a full build
..\..\scripts\make-thumbnails.ps1                                  # converts to SOLIDWORKS and makes thumbnails
```

It reads the export log (`%USERPROFILE%\OnshapeExport\batches.tsv`, `assemblies.tsv` and the batch zips in Downloads)
and `specs/frcdesign-export-order.json`, which gives every exported version an id like `fd012-3`. Each FRCDesignApp part
becomes one library part (`frcdesign-...`, tag `frcdesign`) with an **Option** dropdown for its versions, in the
folder matching its FRCDesignLib group. The part list goes in `tools/vendor_library/frcdesign_parts.yaml`; the STEP
files stay outside the repo (`cad: local:<id>.step`, read from `local_dir` in `sources.yaml`).

## Things to know

- **API quota.** Onshape limits API calls per year on non-Enterprise plans. Each variant costs about
  5–9 calls (start translation, a few polls, download, thumbnail, mate connectors). The script prints the total used.
  Check your plan's limit in the Dev Portal before exporting hundreds of variants.
- **Use version URLs (`/v/`)**, not workspace URLs (`/w/`), so an export always matches a fixed revision.
- **Format: Parasolid is recommended.** SolidWorks is built on the Parasolid kernel, so `.x_t` imports
  cleanly, and the file doesn't depend on a SolidWorks version. The add-in converts `.x_t` → `.sldprt` on
  first insert, in whatever SolidWorks version the user has. `SOLIDWORKS` format also works, but older
  SolidWorks versions may not be able to open the files.
- **Exports are dumb solids, so equations can't drive them.** For parts you can model yourself, prefer an
  equation-driven SOLIDWORKS master (see the main README): one file, one configuration per size.
- **Mate connectors are exported separately.** For each configuration the script evaluates the Part
  Studio's mate connectors (one extra API call) and stores them in the catalog. The add-in rebuilds them as
  coordinate systems. Use `--no-connectors` to skip this. When a spec sets `part_ids`, only connectors owned
  by those parts are kept. Connectors created inside another feature with no owner part are skipped in that case.
  `inspect <url>` also lists the connectors it finds.
- **Number parameters multiply fast.** Tube at every 0.25" from 1–72" × 2 walls × 3 hole patterns is
  1,700 files. For parts like tube, hex shaft and spacers, pick common sizes or build a native parametric
  SolidWorks part instead (the add-in's `parametric` mode).
- **Licensing.** Only export and redistribute CAD you have rights to share. Check each vendor's terms
  before you publish exported vendor parts.
