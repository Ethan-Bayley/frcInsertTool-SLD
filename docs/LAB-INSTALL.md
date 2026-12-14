# Installing Redbacks Design Lib on a school PC

One command per PC. Every account on that PC then gets the add-in, and the PC keeps itself up to date from GitHub.

## Before you start

- SOLIDWORKS 2025 or newer is installed on the PC.
- You can say **Yes** to a Windows admin prompt (your account is an administrator, or a teacher/IT person types theirs).
- About 20 GB free on C: (the library is 8.4 GB; the rest is room to unpack).
- **Close SOLIDWORKS** (in every account signed in on the PC).

## Install

1. Open **PowerShell** (Start, type `powershell`, Enter). It doesn't need to be "Run as administrator": it asks by itself.
2. Paste this and press Enter:

```powershell
[Net.ServicePointManager]::SecurityProtocol='Tls12'; iwr 'https://github.com/Ethan-Bayley/redbacks-design-lib-files/releases/download/lab-latest/lab-bootstrap.ps1' -OutFile $env:TEMP\rdl.ps1 -UseBasicParsing; powershell -NoProfile -ExecutionPolicy Bypass -File $env:TEMP\rdl.ps1
```

3. Say **Yes** to the admin prompt. A second (blue) window opens and does the install.

For an FTC PC, add ` -Program FTC` to the very end of that line (it only picks which tab students see first).

## What you should see

In the admin window, in this order:

1. `Downloading the add-in (…)`
2. `Registered for all users …` and `Registered Redbacks Part Lighten for all users`
3. `Started the first update now …`, then `Checking the background download gets going...` followed by lines like
   `part am-arducam-camera: 2 file(s)`
4. `The download is working; it carries on in the background (and after a restart).`
5. `Done. The parts library (8.4 GB) is downloading in the background…`

Then open SOLIDWORKS: the **Redbacks Design Lib** tab is in the Task Pane on the right, and the
**Part Lighten** tab is there too. Until the library download finishes, the tab says the vendor parts are still
downloading and the built-in parts (bearings, screws, nuts, shafts) work. The vendor parts appear by themselves
when it's done. You don't need to restart SOLIDWORKS.

How long the download takes depends on the network: about 35 minutes at 4 MB/s. You can close the window and use
the PC meanwhile. If the PC is shut down, it carries on after the next start-up.

## If something goes wrong

| What you see | What to do |
|---|---|
| `iwr : … could not be resolved` / can't connect | The PC can't reach github.com. Check the internet, or ask IT whether GitHub is blocked. |
| A red error about running scripts being disabled | School policy blocks PowerShell scripts on this PC: IT has to install it (send them this page). |
| `The background download couldn't start` | Usually a proxy. Run the command again with ` -Proxy http://<proxy>:<port>` added at the very end. |
| `SOLIDWORKS is open on this PC` | Close SOLIDWORKS (also in other accounts signed in on the PC), then press Enter. |
| `ERROR: Registry editing has been disabled by your administrator.` (up to 5 times) | Harmless: older installers also ran `reg.exe`, which school policy blocks; the add-ins were registered anyway. |
| No Redbacks tab in SOLIDWORKS | Tools › Add-Ins › tick **Redbacks Design Lib** (both boxes), OK. |
| The vendor parts never show up | Open `C:\ProgramData\RedbacksDesignLib\updater.log` and read the last lines. |

Logs: `C:\ProgramData\RedbacksDesignLib\install.log` and `updater.log`.

## Updates

Nothing to do. The PC checks GitHub a few minutes after start-up, at about 3 am and at about 12:30. It downloads only
parts that changed and installs a new add-in version the next time SOLIDWORKS is closed.

## Removing it

In an administrator PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File "C:\Program Files\Redbacks Design Lib\uninstall-lab.ps1" -RemoveLibrary
```
