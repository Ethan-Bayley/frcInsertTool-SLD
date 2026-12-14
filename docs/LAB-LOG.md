# Lab install log

Notes from installing Redbacks Design Lib on real school PCs: what happened, what it meant, what changed.
Newest first. Add an entry each time something new turns up on a lab PC.

## 2026-12-14: first install on a school PC (ROBO2QK5X63)

Installed with the one-line command from [LAB-INSTALL.md](LAB-INSTALL.md) (`lab-bootstrap.ps1` from the
`lab-latest` release, add-in build `ae91e34e369c`, version 0.1.0.0).

**Result: works.** Both add-ins load in SOLIDWORKS 33.5 (2025), and the vendor parts (1,177 parts) show in the
Redbacks Design Lib tab.

### What we saw

- The admin window printed `ERROR: Registry editing has been disabled by your administrator.` five times.
  - **Cause:** Barker's Group Policy blocks registry tools for students (`DisableRegistryTools = 2` under
    `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System`). That blocks `reg.exe` too.
    `install-lab.ps1` ran five `reg add` lines as a second copy of the SOLIDWORKS add-in keys.
  - **Effect:** none. `RegAsm` isn't blocked, and its `[ComRegisterFunction]` already writes
    `HKLM\SOFTWARE\SolidWorks\AddIns\{guid}` (on at start-up, Title, Description) for both add-ins. Checked on the PC:
    both keys exist, and the COM `CodeBase` points at `C:\Program Files\Redbacks Design Lib\`.
  - **Fix:** `install-lab.ps1` and `uninstall-lab.ps1` now use PowerShell's registry provider
    (`New-Item` / `Set-ItemProperty` / `Remove-Item` on `HKLM:\...`). The policy doesn't block that. Before this
    change, the uninstaller's `reg delete` lines also failed silently on school PCs.
- **The tab showed only the built-in parts at first.** This was expected. The library is 8.4 GB, 7,811 files, and the
  first download took about 30 minutes (13:43 to 14:13). SOLIDWORKS was opened at 14:12, just before `catalog.json`
  arrived (it's written last). The tab checks once a minute and picked the library up at 14:14 without a restart.
- `thumbnail bearings.json: Library file missing` in `%LOCALAPPDATA%\FrcInsert\frcinsert.log`: harmless. The
  library has no optional extra-bearings file.
- If you run the bootstrap command from a normal PowerShell window, it prints `Asking Windows for administrator
  rights...` and returns straight away. That's normal: the real output is in the admin window that opens.

### Part Lighten's ribbon button did nothing

- Clicking **Lighten** (or **Part Lighten help**) did nothing: no panel, no error, and `partlighten.log` never says
  `panel opened`. This was true since the first version; the smoke test opens the panel through the scripting API
  (`ShowPanel`), so it never caught it.
- **Cause:** SOLIDWORKS calls a button's handler by name through the add-in's IDispatch. `LightenAddin` is
  `ClassInterfaceType.None` with `IPartLightenApi` as its default interface, so IDispatch only knows that
  interface's members. Checked against the installed DLL: `Version` and `ShowPanel` are found, but `OnLighten`,
  `OnLightenEnable` and `OnHelp` come back `DISP_E_UNKNOWNNAME`.
- **Fix:** those three are now in `IPartLightenApi`, and the add-in logs a `BUG:` line at start-up if a button's
  handler ever goes missing from it again. Needs a rebuild on a PC with Visual Studio / Build Tools (the school PCs
  have no MSBuild) and a new release before the lab PCs get it.

### Part Lighten: couldn't pick a rib sketch drawn on the face being lightened

- In a part, with a sketch drawn on the face to lighten: once the face was in **Faces**, the sketch couldn't be added
  to **Rib sketch** (from the tree or the model), and the other way round. The panel also said "Nothing picked".
- **Cause:** the Faces box also accepted components (for assemblies). In a part, that made a click on the face select
  the part itself (`swSelCOMPONENTS` "Part1"), not the face, and SOLIDWORKS won't select a sketch inside a selected
  part as well. Seen live on ROBO2QK5X63.
- **Fix:** the Faces box only takes components in an assembly; in a part, a selected part counts as "lighten the
  part" (its biggest flat face). Installed on ROBO2QK5X63 and checked: clicking the face now selects the face.
- **Still broken (to do):** once Sketch2 is in **Rib sketch**, clicking the face is ignored. Nothing gets selected at
  all, even with "Show pockets in red" off, so it isn't the preview. Picking the face first in a fresh panel works.
  Through the API (`SelectData.Mark` 1 on the face plus `Feature.Select2(true, 2)` on the sketch), both stay selected
  in either order, and the panel plans the 4 pockets. So SOLIDWORKS allows it; it's the interactive pick that drops
  the face. Next things to try: log `OnSubmitSelection` (box id, type) to see whether the face click even reaches the
  page; and check the selection box's focus/filter switching when the Rib box was last active.
- **Likely cause (found later at home):** clicks in the model go to the *active* selection box, through its filter. After the sketch was picked, **Rib sketch** (sketches only) stayed active, so a face click was filtered out; the API test skips that filter, which is why it couldn't reproduce it. Fix: after a rib sketch is picked and no face is picked yet, focus goes back to **Faces**. Not yet tried by hand on a lab PC. Manual way meanwhile: click inside the Faces box, then click the face.
- Workaround meanwhile: pick the face first, then the sketch; or close and reopen the panel.

### Still to do

- Republish the `lab-latest` release so new installs get the fixed scripts. PCs that are already installed pick up
  the new `lab-updater.ps1` / add-in through the updater. They don't need the install scripts again.

### Useful places on a lab PC

| What | Where |
|---|---|
| Install log | `C:\ProgramData\RedbacksDesignLib\install.log` |
| Library download log | `C:\ProgramData\RedbacksDesignLib\updater.log` |
| Add-in log (per student) | `%LOCALAPPDATA%\FrcInsert\frcinsert.log` |
| Student settings | `%APPDATA%\FrcInsert\settings.json` (first run copies `C:\ProgramData\RedbacksDesignLib\lab-settings.json`) |
| Shared library | `C:\ProgramData\RedbacksDesignLib\vendor-library` |
