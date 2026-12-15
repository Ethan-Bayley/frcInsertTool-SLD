# Vendor library builder

Builds a Redbacks Design Lib library from the vendors' own CAD downloads. Nothing downloaded here is committed:
vendor CAD isn't ours to redistribute, so `sources.yaml` holds only names, categories and the vendors' URLs.

```
crawl (once in a while)        generate                    build                      thumbnails
crawl_rev.py      ┐
crawl_gobilda.py  ├─> crawl/*.json ─> generate_sources.py ─> sources.yaml ─> build_library.py ─> DevTools thumbnails
crawl_wcp.py      │                                                          (%USERPROFILE%\RedbacksDesignLib\vendor-library)
shopify_crawl.js  ┘
```

Requires Python 3.9+ and `pip install pyyaml`.

## Just build the library

`sources.yaml` is committed, so usually you only need:

```powershell
python build_library.py --include-samples     # ~1,300 parts, ~4,300 files, a few GB, resumable
..\..\build\devtools\FrcInsert.DevTools.exe thumbnails "$env:USERPROFILE\RedbacksDesignLib\vendor-library"
```

| Option | |
|---|---|
| `--only gb-1611-series-flanged-ball-bearing rev-21-1650` | just these part ids |
| `--force` | re-download files that already exist |
| `--jobs 6` / `--delay 0.5` | parallel downloads, and the pause after each one (be polite) |
| `--out <folder>` | somewhere other than `output_dir` in `sources.yaml` |

Each part is `mode: variants` with an `Option` dropdown when a vendor page has several files (sizes, lengths,
left/right…). Every part gets an `Origin` connector so **Mate by** works.

## Refresh from the vendors

| Vendor | How | Output |
|---|---|---|
| REV | `python crawl_rev.py crawl/rev.json` (sitemap, then `content/cad/<SKU>.STEP`) | `crawl/rev.json` |
| goBILDA | `python crawl_gobilda.py crawl/gobilda.json` (sitemap, ~1,900 pages, cached) | `crawl/gobilda.json` |
| WCP | see the docstring in `crawl_wcp.py` (page list from a browser), then `python crawl_wcp.py crawl/wcp_pages.json crawl/wcp_csv` | `crawl/wcp_csv/*.csv` |
| AndyMark, CTRE, SDS | these stores block scripts, so paste `shopify_crawl.js` into the browser console on andymark.com / store.ctr-electronics.com / swervedrivespecialties.com, wait for `window._fin`, then `copy(JSON.stringify({vendor: "andymark", items: window._cad}))` into `crawl/andymark.json` (etc.) | `crawl/<vendor>.json` |

Then:

```powershell
python generate_sources.py --rev crawl/rev.json --gobilda crawl/gobilda.json --andymark crawl/andymark.json `
    --wcp crawl/wcp_csv --ctre crawl/ctre.json --sds crawl/sds.json
```

`generate_sources.py` sorts parts into categories by name (the `RULES` list), tags them FRC or FTC
(goBILDA, REV DUO `REV-4x-xxxx`, AndyMark Robits/FTC: FTC; the rest: FRC), drops merch, tools and cables, and
groups related files (goBILDA series, WCP tables split by category, AndyMark CAD lists) into one part with options.

ThriftyBot only publishes Onshape links, so it isn't included (use `tools/onshape_export` for those).

`generate_sources.py` also adds `extra_parts.yaml` (parts added by hand) and `frcdesign_parts.yaml` (FRCDesignApp parts
exported from Onshape, written by `tools/onshape_export/collect_browser_export.py`). A `cad:` of `local:<file>` is
copied from `local_dir` (default `%USERPROFILE%\OnshapeExport\library`) instead of downloaded.
