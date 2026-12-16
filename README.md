# Redbacks Design Lib for SOLIDWORKS

A SOLIDWORKS task-pane add-in for FRC teams: browse a shared library of COTS parts (tube, spacers,
bearings, gears, motors…), pick options, and insert the right variant into a part or assembly in one click.
It's inspired by the Onshape insert workflow teams already know.

<img src="docs/taskpane.jpg" width="270" alt="Redbacks Design Lib task pane">

- **Favourites, recently used and a category browser**, plus search, a vendor filter and a ⌂ Home button
- **Part page** with a large preview and one row per option (dropdowns, numbers with units, checkboxes)
- **Equation-driven configurations**: each size you insert becomes a configuration of one part file, not a new file
- **Insert** into the active assembly (at the selected point) or part (as a body), or **drag** a row into the assembly
- **Mate connectors**: Onshape mate connectors come across as coordinate systems. Select one in the assembly, pick
  **Mate by**, and the new part snaps on fully constrained, like an Onshape fasten
- **Replace selected component** / **Load options from selected component** to change a part later
- Inserted parts are copied into a **`COTS/` folder next to the assembly**, so teammates never get missing references
- BOM-ready **custom properties** (vendor, part number, description, category)
- **Bearing builder**: type a code (`6205ZZ`, `F608-2RS`, `FR8ZZ-HEX`, `1611-0514-0008`) or enter sizes, and get any ball bearing
- **Screw builder**: socket head, button head or countersunk (flat head), metric (M2–M8) or inch (#4-40 to 3/8-16), any length
- **Shaft builder**: hex or round, any diameter, any length
- **Cut to length**: goBILDA shafts, REX, D-shaft, tube and goRAIL (and WCP / AndyMark stock) at any length you type
- **Nut & washer builder**: hex nuts and flat washers in the screw builder's sizes
- **FRC / FTC tabs** at the top: goBILDA, REV DUO and other FTC parts only show under FTC, FRC parts under FRC, and
  common parts (bearings, screws) under both
- **Vendor library**: about 1,250 parts / 4,200 CAD files from REV, goBILDA, AndyMark, WCP, CTRE and SDS, pulled
  straight from each vendor's own CAD downloads (see [Vendor parts](#vendor-parts-rev-gobilda-andymark-wcp-ctre-sds))
- Dark and light themes

## Install (no admin rights needed)

1. Download `RedbacksDesignLib-<version>.zip` from Releases, or build it yourself (below).
2. Close SOLIDWORKS, unzip, and run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```
3. Open SOLIDWORKS **however you normally do**: Start menu, taskbar, or double-clicking a part. About 20 seconds after
   it opens, the Redbacks Design Lib tab appears in the Task Pane on the right.

**How it starts without admin:** SOLIDWORKS only auto-loads add-ins registered for the whole computer (needs admin).
The per-user install adds a small background helper, `RedbacksDesignLib.Launcher`, that starts when you log in.
When it sees SOLIDWORKS open, it switches the add-in on. It does nothing if the add-in is already running.
Its log is `%LOCALAPPDATA%\FrcInsert\launcher.log`.
- Don't want the helper? Use `install.ps1 -NoLauncher` and start SOLIDWORKS with the
  **SOLIDWORKS + Redbacks Design Lib** shortcut instead.
- Already in SOLIDWORKS without it? Use **Tools › Macro › Run** and pick
  `%LOCALAPPDATA%\Programs\FrcInsert\FrcInsertStart.swb`.
- If you *do* have admin rights, `install.ps1 -AllUsers` registers a normal add-in that loads automatically,
  with no helper needed.

The bearing builder's model ships with the add-in (`Resources\`), so nothing gets modelled on your screen. If your
SOLIDWORKS is older than the version it was saved in (2025), it builds its own copy the first time instead.

Remove everything with `uninstall.ps1` (add `-Purge` to also delete settings and cache).

## Installing on school PCs, with automatic updates

Every PC downloads the add-in and the parts library from GitHub, then keeps both up to date by itself:
you publish, and every PC catches up at its next check (a few minutes after start-up, about 3 am and about
12:30).

**Publishing** (on your PC, from the library you build there):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\publish-library.ps1 -Repo <owner>/<files-repo>
```

It builds the add-in, then uploads only what changed since last time, as one zip per part, to releases of a
**public** GitHub repo (the code repo can stay private; `-CreateRepo` makes the repo). Lab PCs get each part's
converted SOLIDWORKS files, not the STEP files they were made from; a part that isn't converted yet goes up as
its STEP file. The first upload is about 25 GB; after that, adding or fixing a part is a small upload. It
logs in to GitHub the way git does (or with `$env:GITHUB_TOKEN`). `-DryRun` shows what it would upload;
`-Prune` deletes zips no longer used.

**Installing on each PC** (an administrator PowerShell, once per PC; `publish-library.ps1` prints this line
with your repo in it):

```powershell
[Net.ServicePointManager]::SecurityProtocol='Tls12'; iwr 'https://github.com/<owner>/<files-repo>/releases/download/lab-latest/lab-bootstrap.ps1' -OutFile $env:TEMP\rdl.ps1 -UseBasicParsing; powershell -NoProfile -ExecutionPolicy Bypass -File $env:TEMP\rdl.ps1
```

That installs the add-in for every account (as below) and the **Redbacks Design Lib updater** scheduled task,
which runs as SYSTEM and starts the first library download straight away (about 25 GB, in the background).
From then on it downloads new and changed parts, puts `catalog.json` in place last (so nobody sees a part
whose files haven't arrived), removes parts you deleted (never ones students converted themselves), and
installs new versions of the add-in while SOLIDWORKS is closed. Options: `-Program FTC`, `-Units in`,
`-Proxy http://proxy:port` if the school network needs one. Log: `C:\ProgramData\RedbacksDesignLib\updater.log`.
PCs need SOLIDWORKS 2025 or newer (the parts are saved in 2025 format).

## Installing on lab PCs from a USB stick or share (no automatic updates)

For the robotics lab, install once per PC as an administrator and every student who signs in gets the
task pane, with the full parts library, pictures and pre-converted parts (instant inserts):

1. On your own PC (with the library built): `powershell -ExecutionPolicy Bypass -File scripts\make-lab-package.ps1`
   makes `dist\RedbacksDesignLib-Lab\` (add `-Zip` for a zip, `-NoLibrary` to leave the library out).
2. Copy that folder to a USB stick or network share.
3. On each lab PC: close SOLIDWORKS, double-click **Install on this PC.cmd**, say Yes to the admin prompt.

It installs the add-in to `C:\Program Files\Redbacks Design Lib` (registered for all users, loads at
start-up), the library to `C:\ProgramData\RedbacksDesignLib\vendor-library` (shared; parts a student
converts are saved there for the next student), and default settings to
`C:\ProgramData\RedbacksDesignLib\lab-settings.json`. Re-running it updates only what changed.
Options: `-LibraryShare \server\share\vendor-library` (one library on the network instead of a copy per
PC; parts not yet converted go to each student's own cache if the share is read-only), `-Program FTC`,
`-Units in`. `README-LAB.txt` in the package explains installing on many PCs at once with
`Invoke-Command`. Remove with **Uninstall from this PC.cmd**.

## Using it

| Action | How |
|---|---|
| Insert with default options | Hover a part row › **+ Insert** |
| Choose options | Click a part row › set options › **+ Insert** |
| Drag into an assembly | Drag a part row onto the graphics area (a vendor part's first drag gets it ready; drag again) |
| Snap onto another part | Select a coordinate system in the assembly › open the part › **Mate by** › **+ Insert** |
| Favourite | ♥ on the row or part page |
| Change an inserted part | Select it in the assembly › ✎ in the header › change options › **Replace** |
| Pre-filled builder | Search a bearing code (`6205ZZ`) or metric screw (`M5x12`), then open or insert the builder |
| Point at another library | ⚙ › Library: a URL to `catalog.json` or a folder containing it |

Save the assembly (or part) before inserting so parts get copied into its `COTS` folder; the first insert into an
unsaved document asks first. A part page goes back with ← or Esc; Enter in a number box inserts. Right-click a part
row for its menu. A fresh install with no vendor library uses the repo's sample library
(`samples/library` on GitHub); choose another in ⚙ › Library.

**One copy per project.** SOLIDWORKS can't open two files with the same name, so assemblies in the same Git repository
share parts: if any subsystem's `COTS` folder already has the part, that copy is used (the status line says
`shared from CAD\Intake\COTS`). If a different project has the same part open, this project's copy is named `<part> (2)`.

## The parts library

A library is a folder (or URL) with `catalog.json`, the part files, and thumbnails. There are two kinds of part.

### Equation-driven parts (recommended)

One native SOLIDWORKS **master** per part, with **global variables** driving the geometry through equations
(e.g. `"Length" = 12in` and `"D1@Boss-Extrude1" = "Length"`).

When you insert one:
- The project gets **one file per part**, `COTS/<part>.SLDPRT`.
- Each size/option combination becomes a **configuration** in that file
  (e.g. `Size=2x1 Wall=0.125in Length=20in`), with the global variables set *for that configuration only*.
- Inserting a combination that already exists reuses its configuration.
- **Replace selected component** on the same part just switches the configuration.
- Each configuration gets its own BOM description.

How options map to equations in `catalog.json`:

```json
"parameters": [
  { "key": "Size", "type": "enum", "options": ["2x1", "1x1"],
    "values": { "2x1": { "Width": "2 in", "Height": "1 in" },
                "1x1": { "Width": "1 in", "Height": "1 in" } } },
  { "key": "Wall", "type": "quantity", "options": ["0.0625 in", "0.125 in"], "drives": "Wall@GlobalVariables" },
  { "key": "Holes", "type": "boolean", "drives": "Holes@GlobalVariables" },
  { "key": "Length", "type": "number", "unit": "in", "min": 0.5, "max": 72, "drives": "Length@GlobalVariables" }
]
```

| Option kind | What it sets |
|---|---|
| number (`"unit"`) | the driven variable to the typed value, e.g. `"Length" = 20in` |
| dropdown of quantities | the driven variable to the chosen quantity, e.g. `"Wall" = 0.125in` |
| dropdown with `"values"` | every variable listed for the chosen option (several at once) |
| checkbox (`boolean`) | the driven variable to `1` / `0`, so equations can do `IIF("Holes" = 1, "unsuppressed", "suppressed")` |
| `"drives": "D1@Sketch1"` | that dimension directly, in this configuration |
| `"drives": "config"` | which existing master configuration the new one is based on |

**Authoring a master:** model the part once, add the global variables (Tools › Equations), link dimensions
to them, and save. [`samples/library`](samples/library) has two working examples, a box tube (Size / Wall / Length)
and a spacer (ID / Length). `FrcInsert.DevTools make-samples` shows how they're built.

### Exported variants

One file per option combination, e.g. exported from Onshape with [`tools/onshape_export`](tools/onshape_export/README.md).
The add-in imports Parasolid/STEP once, saves it as `.sldprt` in your SOLIDWORKS version, and caches it.
Use this for vendor parts you can't remodel. Exported geometry has no features, so equations can't drive it.

## Mate connectors

Onshape exports don't include mate connectors, so the exporter fetches them separately:
- For every configuration it evaluates the Part Studio's connectors with a little FeatureScript (one extra API call).
- It stores each connector's name, origin and X/Z axes on that variant in `catalog.json`. Connectors that move with
  the configuration therefore stay right.

```json
"connectors": [ { "name": "Top", "origin": [0, 0, 0.0079375], "x": [1, 0, 0], "z": [0, 0, 1] } ]
```

When the add-in converts the Parasolid file, it rebuilds each connector as a **named coordinate system** in the
part. Inserting with **Mate by** adds a SOLIDWORKS *Coordinate* mate between that coordinate system and the one
selected in the assembly: origins coincident and axes aligned, fully constrained in one mate.

For equation-driven masters, add the coordinate systems in the master yourself (they follow the geometry in
every configuration) and list their names: `"connectors": ["Start"]`.

## Bearing builder

**Bearing builder (any size)** is always in the list (Bearings & Bushings), even without a library.

- **Code ↔ sizes, both ways.** Type a code and the bore, OD, width, flange and seal fill in. Change a size and the
  code updates, or shows "Custom size" with the nearest standard bearing.
- **Understands codes like:** `6205ZZ`, `F6205-2RS`, `608RS`, `MF105ZZ` (flanged MR), `R8`/`FR8ZZ` (inch), `FR8ZZ-HEX` /
  `FR6ZZ-HEX` (FRC ½″ / ⅜″ hex bore) and goBILDA SKUs (`1611-0514-0006`, `1611-0514-0008`).
- **Options:** round or hex bore, flanged (flange diameter and width), seal (open, Z, ZZ, RS, 2RS), mm or inches.
- **Standard bearings:** the library button lists FRC/inch, goBILDA, miniature (6xx, 68x, 69x, MR), and 60xx, 62xx,
  63xx, 68xx and 69xx. Sizes are nominal catalogue values. Flanges marked "estimated" (e.g. flanged 62xx, goBILDA
  flange thickness) should be checked against the datasheet.
- **How it's built:** the add-in builds one equation-driven bearing master the first time you use it. Every bearing
  you insert is a **configuration** of `COTS/frc-bearing.SLDPRT`, named like `F608ZZ 8x22x7 F25x1.5`, with the code
  as its part number. Equations switch the flange and the round/hex bore on and off. It has a **Face** coordinate system
  for **Mate by**.

**Team bearings:** put a `bearings.json` next to `catalog.json` (or in `%APPDATA%\FrcInsert`):

```json
[
  { "code": "TB-1", "name": "Team thunderhex bearing", "bore": 0.5, "od": 1.125, "width": 0.3125,
    "flangeOD": 1.25, "flangeWidth": 0.0625, "hex": true, "inch": true, "sku": true, "alwaysFlanged": true }
]
```

`sku: true` means the code is used as-is (no F prefix or ZZ suffix). Sizes are mm unless `"inch": true`.

## Screw builder

**Screws: socket, button, countersunk (metric)** and **(inch)** are always in the list (Fasteners ›
Screws & Bolts). Pick the head
(socket/SHCS, button/BHCS, flat/FHCS), the size and the length. Like the bearing, each screw is a configuration of
one shipped, equation-driven master (`COTS/frc-screw-metric.SLDPRT` / `frc-screw-inch.SLDPRT`), named and part-numbered
like `M3x10 SHCS` or `#10-32 x 0.5 BHCS`. Head sizes follow ISO 4762 / 7380 / 10642 and ASME B18.3. Its **Seat**
coordinate system sits under the head, so **Mate by** puts the screw into a hole.

**Nut & washer builder (metric / inch)**, in Fasteners › Nuts & Washers, covers the same sizes: hex nuts
(ISO 4032 / ASME B18.6.3 and B18.2.2) and flat washers (ISO 7089 / SAE). Configurations are named `M3 hex nut`,
`#10 flat washer` and so on. Threads aren't modelled.

## Shaft builder

**Shaft builder (hex / round, any size)** is in Extrusions & Shafts › Shafts. Pick **Hex** or **Round**, then type any diameter
(across flats for a hex) and any length, in any unit; the arrows beside the size list the common ones. Each shaft is a
configuration of `COTS/frc-shaft.SLDPRT`, named and part-numbered like `1/2 hex x 6 in` or `8mm round x 123.4 mm`. Each end can
be **Plain**, a **Tapped hole**, or **Bolt + washer** (the tapped hole with a button-head retaining bolt and flat washer),
always metric and picked from the shaft's size: M6 on ½″ and up, M5 on ⅜″, M4 on 8 mm, M3 on ¼″ and 6 mm, M2.5 on 5 mm, M2 below.
Ends show in the name, e.g. `1/2 hex x 6 in T-B` (end 1 tapped, end 2 bolted). The part page draws the shaft to scale
as you type (long shafts with a break), and the screw and nut / washer pages do the same, so you see exactly what will
be inserted. The **End** coordinate system is on the axis at end 1, Z along the shaft.

### Vendor shafts, tubes and rails cut to length

Vendor stock that comes in a list of lengths (goBILDA shafts, REX, D-shaft, tube, goRAIL, goTUBE; WCP and AndyMark shaft and
tube stock) has a **Length** box instead of that list. Type any length up to the longest one sold. A length that is sold
uses that part as it is; any other is a copy of the next longer one with one end cut off square (`CutToLength`), and the page
says which part number to buy, e.g. `cut from 2104-0012-0144 (144 mm)`. The cut end loses its tapped hole, like the real one, and
an E-clip shaft keeps its clip end. Which parts this applies to is worked out from their option names (`Core/CutStock.cs`),
so the library needs no changes.

## Vendor parts (REV, goBILDA, AndyMark, WCP, CTRE, SDS)

[`tools/vendor_library`](tools/vendor_library/README.md) builds a library from the vendors' own official CAD downloads:

| Vendor | Parts | Where the CAD comes from | Tab |
|---|---|---|---|
| goBILDA | ~500 (grouped by series, e.g. every 1611 bearing size is one part) | `gobilda.com/content/step_files/<SKU>.zip` | FTC |
| AndyMark | ~410 | each product page's CAD Files list | FRC, or FTC for Robits / FTC parts |
| REV Robotics | ~150 | `revrobotics.com/content/cad/<SKU>.STEP` | FRC (ION), FTC (REV-4x DUO) |
| WCP | ~150 (gears, pulleys, sprockets, Kraken, swerve X2, Colsons…) | the CAD table on each wcproducts.com page | FRC |
| CTRE | ~20 (Talon FX/FXS, CANcoder, Pigeon, CANivore, CANdle, PDP…) | store.ctr-electronics.com / CTRE's GitHub | FRC |
| SDS | a few (billet wheel, bevel gears, flywheel) | swervedrivespecialties.com | FRC |
| FRCDesignApp | ~140 of the most-inserted FRCDesignLib parts (REV, TTB, VEX, WCP, LAI…), in colour | exported from Onshape ([how](tools/onshape_export/README.md#frcdesignapp-parts-without-api-keys)) | FRC |

Bearings and hardware from AndyMark, WCP, CTRE and SDS, and REV's control-system parts (Control Hub, sensors), show
under both tabs. goBILDA and REV DUO parts stay FTC-only.

Vendor CAD isn't ours to redistribute, so none of it is in this repository. Each person builds their own copy
(a few GB) into `%USERPROFILE%\RedbacksDesignLib\vendor-library`, outside OneDrive and AppData:

```powershell
cd tools\vendor_library
python build_library.py --include-samples                                   # download (resumable; about an hour)
..\..\build\devtools\FrcInsert.DevTools.exe thumbnails "$env:USERPROFILE\RedbacksDesignLib\vendor-library"
```

The add-in uses that folder automatically once it exists, unless ⚙ › Library points somewhere else. For
colour thumbnails of everything, run `scripts\make-thumbnails.ps1`. It starts its own separate, minimised SOLIDWORKS
and never touches the one you're working in (leave the minimised one alone while it runs). That SOLIDWORKS loads the
add-in headless (no task pane) and every file is converted through it, on SOLIDWORKS' own message loop, into the
library's `converted\` folder, so later inserts don't wait for a STEP import. (A fresh SOLIDWORKS driven from another
process tends to hang on its first STEP import; going through the add-in avoids that.) It does every part's first option
first so the grid gets pictures quickly, keeps one SOLIDWORKS going for the whole run (`-Batch`, default 5000), and
closes and replaces a SOLIDWORKS that hangs on a file, marking only that file. While it runs,
`FrcInsert.DevTools.exe thumbnails-merge <library> --live` adds the pictures made so far to the library. It can be
stopped and resumed. Files SOLIDWORKS can't import get
`"importError"` in `catalog.json`. Big libraries load thumbnails only as you scroll, and search also matches
option names and part numbers: searching `x60` or `WCP-1444` finds the right part and opens it on that option.

Inserting a vendor part works like any exported variant: the STEP is imported once (assemblies become one multibody
part), saved as `.sldprt`, cached, and copied into `COTS/` with its vendor, part number and URL as properties.

## Units

⚙ › **Default units** sets what length boxes show: **Metric (mm)**, the default, or **Inch**. Any unit can be typed in
any length box: `25.4`, `25.4mm`, `1in`, `1"`, `1/2in`, `1 1/2"`, `2.5cm`, `0.1m`, `1ft`, even `1in + 5mm`. Sums work in every
number box, with `+ - * /` and brackets: `19*2`, `(100 - 2*3.5)/2`, `3*1/2in`. A bare number
is in the box's unit, and leaving the box tidies it into that unit (`1in` becomes `25.4 mm`). The value goes into
SOLIDWORKS exactly as typed, so `152.4 mm` and `6 in` are both exact, and configurations are named in the option's own
unit, so they are also the same configuration whichever unit the boxes show. Screw lengths stay in the screw's own unit
(M3x10 in mm, #10-32 x 0.5 in inches), and the bearing builder follows the bearing's code (FR8 is inch, 608 is metric).

## Folders

The library uses the same groups as FRCDesignApp's FRCDesignLib in Onshape, in the same order: **Fasteners**,
**Bearings & Bushings**, **Gears**, **Pulleys & Belt Accessories**, **Sprockets & Chain Accessories**, **Wheels**,
**Gearboxes**, **Spacers & Standoffs**, **Shaft & Bearing Accessories**, **Control System**, **Sensors & Cameras**,
**Motors & Servos**, **Pneumatics**, **Structure**, **Extrusions & Shafts**, **Swerve**, **Linear Mechanism Components**,
then **Mechanisms** and **Field & Game Elements**, which FRCDesignLib doesn't have. Big groups have sub-folders (e.g. Gears ›
Pinions), and big folders group their parts under collapsible vendor headings. The folders are set by `LAYOUT` in
`tools/vendor_library/generate_sources.py`.

## Pack and Go

Configurable parts (box tube, bearings, screws, shafts, nuts) keep every configuration in one file, so Pack and Go
copies them like any part. `FrcInsert.DevTools packandgo-test <assembly> <outDir> --own-instance` checks it: it Pack
and Go's an assembly (flattened), reopens the copy and confirms every component keeps its configuration and size, and
that every configuration of every configurable part rebuilds the same. After a Pack and Go (flattened, or with a
prefix/suffix), inserting more sizes adds them to the packed part file instead of starting a second one.

## Part Lighten (separate add-in)

**Redbacks Part Lighten** cuts lightening pockets into flat faces. It leaves an outer wall, a boss round each
small hole, and ribs. It is its own add-in (`PartLighten.dll`), so you can install either one alone.

Install it for yourself (no admin):

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-lighten.ps1
```

The lab install (`scripts\install-lab.ps1` and the lab package) includes it automatically.

Open a part or an assembly and choose the **Part Lighten** tab › **Lighten**:

1. **Faces.** Pick one or more flat faces, a whole body, or (in an assembly) whole components. In a part with
   nothing picked, the biggest flat face is used. Every part is planned from its **own** outline and holes, so
   plates with slightly different holes each get pockets that fit them.
2. **Rib sketch (optional).** Every line, arc and spline in the sketch becomes a rib. Draw it parallel to the
   face; it's projected onto each face. In an assembly, one sketch can lay out ribs across several plates.
3. **Rib pattern (optional).** Triangles, squares, diamonds or hexagons (cell size, angle from the face's
   longest edge, slide along/across), or **Truss**, which joins the holes to each other and to the corners.
   Pattern ribs can have their own thickness.
4. **Keep solid (optional).** Click inside sketch regions, or pick closed shapes in a sketch. They stay solid:
   no pocket, and no wall needed around them. Use them for motor mounts, bearing seats and sensor pads.
5. **Sizes.** Outer wall; boss around holes, optionally growing with the hole size; the largest hole that gets
   a boss (bigger cut-outs get the outer wall); rib thickness; end mill diameter (inside corners get its
   radius, and pockets too narrow for it stay solid); smallest pocket worth cutting.
6. **Depth.** Through the plate (stops at the next face), both walls of a tube (each planned from its own holes), through everything, a
   set depth, or leave a floor of a set thickness (with an optional floor fillet). On through cuts, a hole no
   rib reaches gets a short tie rib to the frame, so no loose rings fall out.

The pockets show in red while you change settings, with the weight saved (in the document's units). Presets
cover FRC aluminium, polycarbonate, FTC plate, box-tube sides, 3D-print honeycomb and an FRC truss. "Last used"
remembers your previous settings.

OK makes an ordinary sketch and cut in each part, in a folder called `Lighten N`. Each part's changes are one
Undo step. The settings, ribs and keep areas are saved in the part (custom property `Lighten N settings
(Part Lighten)`). **To change a Lighten, run Part Lighten on the same face again.** It starts from the saved
settings, reuses the ribs and keep areas unless you pick new ones, and replaces the old cut. To remove it,
delete the folder.

Scripting:

```vb
Set pl = swApp.GetAddInObject("{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}")
' select faces first; options are JSON in metres (missing fields keep their defaults)
MsgBox pl.Lighten("{""Wall"":0.005,""Rib"":0.003,""Pattern"":1,""PatternSize"":0.04}", "Ribs", "Keep")
```

`Plan(...)` takes the same arguments and only reports the pockets, without cutting anything.

The geometry engine (`src/PartLighten.AddIn/Geometry`, using Clipper2) doesn't need SOLIDWORKS and has its own
tests (`build\lighten-tests\PartLighten.Tests.exe`; `... render out.png` draws a sample). `PartLighten.Smoke.exe
<dll> <folder>` runs end-to-end checks in a separate background SOLIDWORKS.

## Building

Requirements: Windows, SOLIDWORKS (for the interop DLLs), and Visual Studio 2022+ or the VS Build Tools.

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1            # build + run Core tests
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Package   # also make dist\FrcInsert-<ver>.zip
powershell -ExecutionPolicy Bypass -File scripts\install.ps1 -Dev     # register build\Release in place
```

Open `FrcInsert.sln` in Visual Studio to debug: the add-in project's Debug config starts `SLDWORKS.exe`.

### Testing inside SOLIDWORKS

`src/FrcInsert.DevTools` drives a running SOLIDWORKS from outside:

```powershell
build\devtools\FrcInsert.DevTools.exe make-samples samples\library            # regenerate the sample library
build\devtools\FrcInsert.DevTools.exe smoke-test $env:TEMP\frc-smoke samples\library
```

The smoke test inserts several tube sizes and checks they all land in **one** `COTS/sample-tube.SLDPRT` as separate
configurations with the right geometry. It also imports the exported sample bearing, checks its connectors became
coordinate systems, and snaps it onto the tube by its "Top" and rotated "Side" connectors (position and axes). It also checks that re-inserting reuses a configuration, that each
configuration has its own BOM description, that out-of-range input is rejected, and that parts can be inserted
into a part document. Start SOLIDWORKS with the
shortcut first. A SOLIDWORKS started over COM can't see per-user COM registrations.

## Layout

```
src/FrcInsert.AddIn/
  Core/         catalog model, variant resolution, library download/cache, settings (no SOLIDWORKS)
  SolidWorks/   add-in entry + automation API, part preparation (import / parametric), insert service
  UI/           task pane, browser list, part page, themed controls
src/FrcInsert.Tests/      dependency-free tests for Core (incl. a catalog produced by the Python exporter)
src/FrcInsert.DevTools/   sample-library generator + in-SOLIDWORKS smoke test
tools/onshape_export/     Python: export Onshape configurations -> library
tools/vendor_library/     Python: crawl vendor sites -> sources.yaml -> downloaded vendor library
src/PartLighten.AddIn/    Part Lighten: Geometry/ (pocket planner, no SOLIDWORKS), SolidWorks/ (add-in, page, cuts)
src/PartLighten.Tests/    geometry tests;  src/PartLighten.Smoke/  end-to-end test in a background SOLIDWORKS
scripts/                  build / install / uninstall
docs/OUTLINE.md           design notes and roadmap
```

## Scripting

### Command line

`RedbacksParts.exe` (next to the add-in) is the panel's search and Insert button for scripts. It prints JSON, and works on
the SOLIDWORKS that's already open without the mouse, the panel or bringing the window to the front.

```powershell
RedbacksParts search 1204 gusseted --library FTC
RedbacksParts options gb-12mm-rex-shaft
RedbacksParts insert frc-shaft --into C:\robot\CAD\Turret\Turret.SLDASM --set "Size=7 mm" --set "Length=319 mm"
RedbacksParts get gb-1204-series-gusseted-angle-mount --folder C:\robot\CAD\Turret\COTS --set "Option=1-2"
RedbacksParts status
```

- `insert` gives the new component's name, its file and configuration. Files are named and shared between subsystems exactly
  as the panel does it. The part goes in at the origin, and the assembly isn't saved.
- `get` only saves the file. If the project already has that part, it gives that copy's path instead of making a second one
  (SOLIDWORKS can't open two files with the same name).
- Options you don't `--set` keep their defaults. A number without a unit is in the option's own unit (see `options`).
- On a problem it prints `{"ok":false,"error":"..."}` and the exit code is 1.

The panel itself also answers UI Automation (screen readers, background clicks): every button, tab, row and box has a name
and can be pressed or filled in without the mouse.

### From a macro or another language

The running add-in is reachable from VBA, PowerShell or Python:

```vb
Set frc = GetObject(, "FrcInsert.SwAddin")
frc.Insert "sample-tube", "{""Size"":""2x1"",""Wall"":""0.125 in"",""Length"":""12""}"
```

From another process, use `InsertDeferred` and poll `LastResult` (or just run `RedbacksParts.exe`). SOLIDWORKS refuses equation edits inside a
cross-process call.
