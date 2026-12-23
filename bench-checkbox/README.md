# Checkbox bench harness (never PR this branch)

One commit on top of ya/DeferSelectionCheckbox. It holds the bench probes (BenchHook.cs, BenchProbe.cs, toggle hooks,
FilesBench package identity) and these scripts. The fix is the default; toggle `cbeager` loads the checkbox in
ContainerContentChanging phase 0 like main does.

## Setup (once per machine)
1. Clone to C:\source\repos\Files-bench and check out this branch (the scripts find the repo from their own folder;
   the bench package name/alias is files-bench).
2. `powershell -File bench-checkbox\setup-data.ps1`
3. Build: `powershell -File bench-checkbox\bench-build.ps1 -Log C:\bench-arke\build.log -Platform x64 -Restore`
   (drop -Restore on rebuilds; use -Platform arm64 on ARM).
4. Asset/identity rule: the manifest already renames the identity to FilesBench ("Files - Bench"). Before registering,
   copy the whole src\Files.App\Assets folder into the build output layout
   (src\Files.App\bin\<plat>\Release\net10.0-windows10.0.26100.0\win-<plat>\Assets), then register:
   `Add-AppxPackage -Register <layout>\AppxManifest.xml`. Launch once and check the sidebar Home icon shows.
   If loose registration fails (Insider 26200+), pack + sign + install instead.
5. Leave toggles.txt empty. Toggles are read once at startup; the scripts write them per variant.

## Timings
`powershell -NoProfile -Command "& 'C:\source\repos\Files-bench\bench-checkbox\time-all.ps1'"`
(call in-process like this; `-File` with array args collapses them).
- Runs on the hidden desktop BenchArke, nothing shows; no input or clipboard use.
- Plugged in only. Each round waits for system CPU < 40%.
- Variants alternate per round: `notrim` = fix, `notrim,cbeager` = main. 10 rounds per side;
  if the min-max ranges overlap, run 15 (`-Rounds 15`).
- t100: folder deep (100 items) in List, Details, Grid, Cards; each layout is set with `cmd Layout*` after navigating
  (saved per-folder layouts ignore the default). t1k: f1000 in List.
- Results: bench-checkbox\res-t100.txt, res-t1k.txt. Read the NAV lines: `first=` (first rows shown, ms),
  `full=` (all realized), `cpuf=` (UI CPU to first rows). Report median and min-max per layout per side.
- Behavior passes: cb-behave.ps1 -Tag b3 (all steps, both modes), cb-fill.ps1, cb-extra.ps1 (tags, cloud, HC, snapshots).
- cb-ext.ps1: extended-property loads per open (EXT lines: loads, init, img, ovl, sync) in deep, photos2000 and the OneDrive root, plus Select All on 1k then scroll (selCbBad/selCbAnim must stay 0). Needs C:\bench-arke\data\photos2000 (any 2000 images) or drop that folder from the list.
- cb-lean.ps1: lighter item container A/B (toggle leancont), with ROWSNAP pixel hashes per state.

## Drag check (real mouse, test window, about 2 min; main build vs fix build)
1. Make C:\bench-arke\data\dragtest with a subfolder `target` and drag_file_1..4.txt.
2. Open it in Details, then Grid. Select two files with their checkboxes (hover, click the box).
3. Drag one checked file onto the `target` row: both selected files move; checkboxes clear with the selection.
4. Undo (Ctrl+Z); files come back, no leftover checked boxes.
5. Start dragging another file, press Esc before dropping: nothing moves, selection and checkbox states unchanged.
6. Repeat with checkboxes hidden setting off/on. Compare with main (`cbeager` in toggles.txt, restart app).
7. Delete C:\bench-arke\data\dragtest afterwards.