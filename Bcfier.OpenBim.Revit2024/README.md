# Open BIM Suite connector for Revit 2024 — preview 0.1

First independent module in the BCFier fork. It deliberately does not alter the legacy Revit 2015–2022 projects, and it does not yet modernize BCFier's original BCF panel. GPL-3.0, as in the repository root.

## Implemented

- Revit Add-Ins ribbon panel, **Prepare package**, **Send preview**, **Settings**.
- Inventory direct Revit link instances, loaded state, source IFC references, instance UniqueId and full Revit transform (orientation basis vectors plus translation in millimetres). Nested and unloaded links are logged, not sent.
- Reuse the confirmed original local/UNC IFC files without exporting them again. Native RVT and unconfirmed cache paths are identified separately.
- Export the active host to a new local IFC4 Reference View file using a shared coordinate base, excluding attached links. The active view's phase is passed through when available. Export runs in a transaction that rolls back; no save/sync or persistent GUID writeback.
- Save a diagnostic JSON manifest under %LOCALAPPDATA%\BCFier\OpenBimSuite\Packages. It is not a Suite file format.
- Send one batch open_file call over the installed Open BIM Suite MCP adapter (JSON-RPC over stdio), after user confirmation of session replacement. Check capabilities via tools/list and confirm returned list_models basenames. Only the transfer runs in the background; Revit API operations remain on the command thread.
- Record transfer result; block ambiguous/unresolved loaded references, repeated source instances and duplicate basenames rather than silently dropping a model.

**Preview only. Do not rely on this federation for production clash detection yet.** The connector records Revit link transforms but does not apply them to the suite. Original IFC source coordinates may differ from Revit placements because of imported IFC georeferencing, unit conversions, link placement and origin modes. Verify at least three non-collinear control points, including elevation, against Revit before any clash run. Link transforms describe cached linked Revit internal coordinates, not necessarily original IFC coordinates. Repeated placements are blocked for this reason. Nested links, native RVT links, cloud references, unresolved IFC references and phase/export-profile parity are not supported for automated federation in this preview. A source IFC can also be newer than the version Revit loaded; the timestamp guard only catches changes *after* inventory.

## Build and install (Windows, Revit 2024)

Requires the .NET SDK, .NET Framework 4.8 Developer Pack and an installed licensed Revit 2024. The project references the local Autodesk DLLs and does not redistribute them. The .NET SDK project builds independently of the old solution.

Close Revit before installing:

    cd Bcfier.OpenBim.Revit2024
    .\build-install.ps1 -BuildOnly
    .\build-install.ps1

For a nonstandard installation pass -RevitInstallDir "D:\Autodesk\Revit 2024". Installation is per-user under LocalAppData and AppData; no administrator is required by this script. Remove the Bcfier.OpenBim.Revit2024.addin manifest to disable it. The original BCFier manifest is not touched. Select the trusted open-3d-viewer-mcp.exe from the Open BIM Suite installation on first use; no AI subscription or cloud service is needed. The adapter can start the viewer if adjacent to the official binaries, as documented upstream.

## Protocol smoke test (not yet executed)

From the repository root, run ` .\tests\Run-OpenBimProtocolSmoke.ps1 ` on Windows with the .NET SDK and .NET Framework 4.8 Developer Pack. It builds an isolated synthetic MCP server and tests batch requests, a Unicode filename, capability rejection, tool errors and partial-load rejection without requiring Revit or Open BIM Suite. It does not test actual geometry or API compatibility.

## Verification checklist (not yet run in Revit)

1. Build on Windows with actual Revit 2024 API references; verify the new ribbon panel appears.
2. On a disposable test model, link an IFC origin-to-origin and another with a translation/rotation; add an unloaded and an RVT link. Prepare the package. Verify source path, loaded status, correct instance transforms in mm and excluded links.
3. Check host IFC contains only host elements, correct phase, coordinate base and stable GUIDs across identical repeated exports. Check no model is saved or modified.
4. Save the viewer's open work; send preview. Confirm file count/names, UI response, failure log and no duplicate models. Verify missing sources, duplicate filenames, multiple instances and an older MCP build fail clearly.
5. Compare three 3D control points per discipline. Deliberately move a link and show that the preview does not apply this movement; do not trust clashes until placement correction is implemented.
6. Re-export a small host with modified geometry. Verify a fresh preview reflects the new geometry. Compare BCF GUIDs against Revit before implementing issue round-tripping.

## Next milestones

- Apply and validate source-to-host coordinate mapping, including IFC placements, global coordinate offsets, duplicate instances and link rotations. Use the Suite's place_model tool only after its coordinate conventions have been verified with fixtures.
- Persist federation identity; use place_model replace for changed files, not a destructive blind reload. Include checksums, source version detection and explicit stale/removed models.
- Port BCFier's existing BCF 2.1 navigation to Revit 2024. Map IFC GUID (and optional authoring-tool identity) to the host instance and linked elements, handle camera/section transform, preserve BCF topic GUIDs and comments.
- Expose import/export issues through the local adapter, review updates in source models, and add regression tests.

## Upstream contracts consulted

- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/remote/mcp.rs (open_file paths/add, list_models, place_model, BCF/issue/clash tools)
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/bin/open-3d-viewer-mcp.rs (stdio adapter / automatic local viewer startup)
- https://github.com/Autodesk/revit-ifc/tree/Release_24.x.x (IFC export option names and shared coordinate basis)
- https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Advanced_Topics/Revit_API_Revit_API_Developers_Guide_Advanced_Topics_Linked_Files_html.html

The baseline is source-only and has not been compiled or run with the actual Revit 2024 and Suite binaries.
