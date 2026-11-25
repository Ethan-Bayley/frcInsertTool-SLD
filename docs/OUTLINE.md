# Redbacks Design Lib for SOLIDWORKS: Project Outline

Goal: a SolidWorks add-in that gives FRC teams what the Onshape FRCDesign insert tool gives them:
a searchable library of COTS parts (tube, bearings, gears, pulleys, motors, electronics, hardware)
that you can **configure and drop straight into a part or assembly** in a couple of clicks.

---

## 1. How Onshape and SolidWorks differ (and why it matters)

| Onshape insert tool | SolidWorks equivalent you have to build |
|---|---|
| Parts live in the cloud, referenced by document ID | Parts are **files on disk**. Assemblies store *file paths*, so where you save generated parts matters for the whole team |
| Configurations are built into the Part Studio and are free to change | SolidWorks configurations (design tables) work for **discrete** options. **Continuous** options (tube length, belt tooth count) are better done by generating a new file per variant |
| Mate connectors | **Mate References** authored in each library part, so SmartMates snap the same way |
| Runs as a web app in an iframe | Runs as a **COM add-in** (.NET) in a **Task Pane** inside SolidWorks |
| Library is MKCAD (Onshape native) | You need **native SolidWorks parametric models**. STEP exports lose configurations, so parts have to be rebuilt or converted and then parameterised |

---

## 2. Tech stack

- **Language:** C# on **.NET Framework 4.8** (SolidWorks in-process add-ins still load into the .NET Framework CLR)
- **IDE:** Visual Studio 2022 (Community is fine)
- **SolidWorks API:** `SolidWorks.Interop.sldworks`, `swconst`, `swpublished` (from the SW install folder or the API SDK)
- **Framework (recommended):** [xCAD.NET](https://xcad.xarial.com/). It wraps add-in registration, task panes, commands and property pages, and saves a lot of COM boilerplate. Raw `ISwAddin` works too if you want to learn the low-level API
- **UI:** WPF user control hosted in a Task Pane (`ITaskpaneView`, via an `ElementHost` if you use raw API)
- **Catalog/data:** JSON manifest + thumbnails + part files, hosted on GitHub (repo or Releases) or any static host
- **Installer:** WiX Toolset or Inno Setup (registers the COM DLL and writes the `HKLM\SOFTWARE\SolidWorks\Addins\{GUID}` keys)
- **Licence for dev:** FRC teams get free SolidWorks EDU licences through the FIRST sponsorship

---

## 3. Architecture

```
┌──────────────────────── SolidWorks process ────────────────────────┐
│  FrcInsert.AddIn (COM, ISwAddin / xCAD)                            │
│   ├─ Task Pane (WPF)                                               │
│   │    ├─ Search box, category tree, vendor filter                 │
│   │    ├─ Thumbnail grid, favourites, recents                      │
│   │    └─ Config panel (generated from the part's JSON schema)     │
│   ├─ CatalogService    → downloads/caches catalog.json + thumbs    │
│   ├─ PartCacheService  → downloads master parts, checks sha256     │
│   ├─ VariantGenerator  → opens master silently, applies params,    │
│   │                      rebuilds, saves variant file              │
│   └─ InsertService     → inserts into assembly / part, mates,      │
│                          custom properties                         │
└────────────────────────────────────────────────────────────────────┘
            │ HTTPS
            ▼
   GitHub-hosted library:  catalog.json, /thumbs, /parts/*.sldprt
```

### Suggested repo layout
```
/src
  /FrcInsert.AddIn        add-in entry point, task pane, commands
  /FrcInsert.Core         catalog model, caching, variant logic (no SW UI)
  /FrcInsert.UI           WPF views + view models
  /FrcInsert.Tests        unit tests for Core (catalog parsing, hashing, naming)
/library                  the parts library (or a separate repo)
  catalog.json
  /parts  /thumbs
/installer                WiX / Inno Setup scripts
/docs
```

---

## 4. The parts library and config schema

Each catalog entry describes one master part and what is configurable on it:

```json
{
  "id": "wcp-2x1-tube",
  "name": "2x1 Aluminium Box Tube",
  "vendor": "WCP",
  "category": "Structure/Tube",
  "tags": ["tube", "2x1", "aluminium"],
  "thumbnail": "thumbs/wcp-2x1-tube.png",
  "file": "parts/wcp-2x1-tube.sldprt",
  "sha256": "…",
  "version": 3,
  "minSwVersion": 2022,
  "mode": "parametric",
  "parameters": [
    { "key": "length",  "label": "Length", "type": "number", "unit": "in",
      "default": 12, "min": 0.5, "max": 72, "step": 0.25,
      "drives": "Length@GlobalVariables" },
    { "key": "wall",    "label": "Wall",   "type": "enum",
      "options": ["0.0625", "0.125"], "default": "0.0625",
      "drives": "Wall@GlobalVariables" },
    { "key": "pattern", "label": "Hole pattern", "type": "enum",
      "options": ["None", "0.5in Grid", "1in Grid"], "default": "0.5in Grid",
      "drives": "config" }
  ],
  "properties": { "PartNo": "WCP-0045", "Url": "https://…", "Material": "6061-T6" }
}
```

- `drives: "config"` means pick an existing SolidWorks configuration (design table): good for discrete options
- `drives: "<Name>@GlobalVariables"` or `"D1@Sketch1"` means set a dimension: good for continuous options
- Enforce authoring rules: every master uses **Global Variables** for driven values, has **Mate References**, has **custom properties** filled, and is saved in the **oldest SW version teams use**. Newer SW can open older files, but not the other way round

### Where the parts come from
- **Main route: export each configuration from Onshape** with the Python pipeline in
  [`tools/onshape_export`](../tools/onshape_export/README.md). It exports one Parasolid file per config
  combination, takes a thumbnail of each, and writes `library/catalog.json` entries with `"mode": "variants"`
  (each variant = parameter values → file). The add-in then just picks the matching file, so no generation step is needed
- Parasolid (`.x_t`) is the shipped format because it doesn't depend on a SolidWorks version. The add-in imports
  it and saves `.sldprt` into the cache on first use, in the user's own SW version
- Exported files are dumb solids, so Mate References (or geometry-based auto-mating) come from the SolidWorks side
- For parts whose number parameters would explode into thousands of files (tube, hex shaft, spacers), either export
  common sizes only or build a native parametric SW master (`"mode": "parametric"`, section 5)
- **Check redistribution licences** before you publish exported vendor parts

---

## 5. Configurations: the core design decision

Use a **hybrid** approach:

0. **Exported variants (most parts) → pick the file.** The catalog lists every exported combination. The config
   panel only offers values that exist, and Insert uses that variant's file (converted from `.x_t` and cached).
1. **Discrete options → SolidWorks configurations.** Insert the master with `ReferencedConfiguration` set. Nothing is generated.
2. **Continuous options → generated variant files.**
   - Build a **deterministic file name** from the params, e.g. `wcp-2x1-tube__L12.5_W0.0625_P0.5grid.sldprt` (or id + short hash)
   - If that file already exists, reuse it
   - Otherwise: copy the master, then `OpenDoc6` with `swOpenDocOptions_Silent` (and `DocumentVisible(false)`), set values via `IEquationMgr` / `IDimension.SetSystemValue3`, `ForceRebuild3`, save, close
3. **Never modify the master library file**, since it may be read-only or shared.

### Where generated files go (important for teams)
- Default: a **`COTS/` folder next to the active assembly**, so the files travel with the project in Git/GrabCAD/PDM/OneDrive and teammates don't get missing references
- Fallback for unsaved assemblies: `%LOCALAPPDATA%\FrcInsert\variants\`, with a "Move COTS into project" command later (Pack and Go style)
- Master downloads are cached in `%LOCALAPPDATA%\FrcInsert\cache\<id>\<version>\`

---

## 6. Inserting into the model

- **Assembly:** `IAssemblyDoc.AddComponent5(path, configOption, configName, …, x, y, z)`
  - v1: insert at the origin or at a selected point, then let the user drag/mate
  - v2: **drag-and-drop** from the task pane using `DataFormats.FileDrop`. SolidWorks already inserts files dropped into an assembly and attaches them to the cursor, so you get Onshape-like placement almost for free (generate the file *before* the drag starts)
  - v3: auto-mate using Mate References to the current selection (e.g. select a hex shaft, insert a bearing and it's concentric)
- **Part document (Part Studio equivalent):** insert as a derived part with `IPartDoc.InsertPart3`
- **BOM:** write custom properties (vendor, part number, URL, price, config summary) onto the component/variant so SolidWorks BOM tables just work

---

## 7. UI features (parity checklist)

- [ ] Search (name, tags, part number), fuzzy match
- [ ] Category tree + vendor filter
- [ ] Thumbnail grid with lazy loading
- [ ] Favourites and recently inserted
- [ ] Config panel built from schema (number box w/ units, dropdowns, checkboxes) with validation
- [ ] "Insert" button + drag-and-drop
- [ ] Edit an existing inserted part's config (right-click component → "Reconfigure", which regenerates and replaces the component with `IComponent2.ReplaceComponents`)
- [ ] Offline mode (everything cached works without internet)
- [ ] Library update notification
- [ ] Settings: library URL, cache location, COTS folder name, units

---

## 8. Milestones

| Phase | Deliverable | Est. |
|---|---|---|
| **0. Setup** | ✅ Done: raw `ISwAddin` (no xCAD), WinForms task pane, per-user install via start macro | done |
| **1. Static insert** | ✅ Done: insert into assembly (at selected point) and part (as body) | done |
| **2. Catalog** | ✅ Done: URL or folder library, sha256-verified cache, offline fallback, search, categories, vendor filter | done |
| **3. Configs** | ✅ Done: variants (Parasolid import + cache) and parametric masters (global vars / dims / configs), COTS folder | done |
| **4. UX polish** | ✅ Done: dark/light themed pane, drag-and-drop, favourites/recents, replace/load-from-selection, BOM properties | done |
| **5a. Export pipeline** | ✅ `tools/onshape_export` set up and tested offline. Next: API keys, specs for core parts, first real export | started |
| **5. Library build-out** | Author ~50 core parts (tube, hex shaft, bearings, spacers, gears, pulleys, belts, motors, gearboxes, electronics) to the authoring rules | ongoing |
| **6. Ship** | ✅ Zip package + install/uninstall scripts + README. Left: GitHub release, auto-update check, optional signing | partly |
| **7. Stretch** | Auto-mating, part-studio derived insert, team/private libraries, belt/chain centre-distance calculator | — |

---

## 9. Risks and gotchas

- **File references:** the biggest difference from Onshape. Decide the COTS folder strategy early (section 5)
- **SW version compatibility:** author the library in the oldest version you support; record `minSwVersion` in the catalog
- **Silent open performance:** opening and rebuilding a master takes 0.5–3 s. Cache aggressively and show progress
- **COM registration:** needs admin to install (HKLM). School IT may block it; consider a per-user HKCU registration option
- **Threading:** all SW API calls must run on SolidWorks' main thread. Do downloads async, then marshal back before touching the API
- **Licensing:** vendor CAD redistribution terms; pick your own project name/branding rather than reusing FRCDesign's

---

## 10. First concrete steps

1. Install Visual Studio 2022 (".NET desktop development" workload) and the SolidWorks API SDK
2. Create a Class Library (.NET Framework 4.8), add xCAD.NET via NuGet (`Xarial.XCad.SolidWorks`)
3. Get an empty add-in loading and showing a WPF task pane
4. Model or convert 3 test parts (a tube with a length variable, a bearing with configs, a gear) following the authoring rules
5. Implement insert for those 3, then build up the catalog from there

---

## 11. What was learned building it (Nov 2026)

- **SOLIDWORKS ignores per-user add-in registrations.** Only HKLM add-ins are listed. Without admin, the add-in is
  COM-registered under HKCU and started by a one-line `.swb` macro (`SLDWORKS.exe /m …` shortcut).
- **A SOLIDWORKS started over COM by a script can't see HKCU COM classes** (DCOM launch), so start it normally.
- **Embedded interop turns `object` returns into `dynamic`**, which calls through IDispatch type info. That's broken on
  some installs (TYPE_E_ELEMENTNOTFOUND). The add-in doesn't reference `Microsoft.CSharp`, so the compiler flags any dynamic call.
- **Equation edits fail on hidden documents and inside cross-process calls.** Parametric masters driven by global
  variables are opened visibly for a moment, and the automation API has `InsertDeferred` for external scripts.
- **SOLIDWORKS can't open two different files with the same name**, so every generated file is named `<partId>__<variant>`.

### Configurations, not files (Nov 2026)

Equation-driven parts now insert as **configurations of one file per part** (`COTS/<part>.SLDPRT`) instead of a
generated file per size. Each configuration sets its global variables with "this configuration" equations
(`IEquationMgr.SetEquationAndConfigurationOption(..., swThisConfiguration, ...)`). Two gotchas:
- Re-fetch `GetEquationMgr()` after switching configuration, or the edit lands in the previous one.
- The value only becomes configuration-specific once the file has two or more configurations.

### Mate connectors (Nov 2026)

Onshape has no export option that keeps mate connectors, so the exporter evaluates them per configuration via the
FeatureScript endpoint (`evMateConnector` on every body, since `BodyType.MATE_CONNECTOR` filtering is unreliable) and
stores the frames in the catalog. The add-in rebuilds them as coordinate systems:
- It draws a hidden 3D sketch (a point plus X and Z lines), calls `InsertCoordinateSystem`, and checks the result against
  `GetCoordinateSystemTransformByName` (rows = axes), flipping if an axis came out reversed.
- It mates with `swMateCOORDINATE`, which aligns both origins and axes. `swMateCOINCIDENT` on coordinate systems only joins the origins.

### Bearing builder (Nov 2026)

- **Pure logic in `Core/Bearings.cs`:** the database, the code parser (`F`/`MF` flange prefixes, seal suffixes, `-HEX`,
  vendor SKUs) and the reverse matcher (sizes to code, else nearest), so it's unit tested without SOLIDWORKS.
- **`SolidWorks/BearingMaster.cs`** builds the equation master once per SOLIDWORKS version.
- **Gotcha:** a hex bore whose flats are tangent to the round bore can't be cut while the round cut exists. The hex cut
  is created with the round bore suppressed; equations then keep exactly one active per configuration.
