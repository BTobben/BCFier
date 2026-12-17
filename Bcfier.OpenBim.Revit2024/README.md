# Open BIM Suite connector for Revit 2024 — preview 0.4.1

Independent local connector in the BCFier fork; the original Revit 2015–2022 projects and BCFier UI remain unchanged. The repository's existing GPL-3.0 licensing terms apply. No external service, AI model or cloud account is required.

## Commands

| Command | Behaviour |
| --- | --- |
| Model preflight | Inventory source links, cache paths, source revision metadata and GUID samples without exporting IFC or opening Suite. Select an original IFC or a separately exported native RVT IFC for unresolved sources. |
| Prepare RVT links | Explicitly export pending native RVT links independently (no host IFC, no Suite operation). |
| Prepare package | Open preflight, then explicitly export only the host to diagnose IFC exports; allows unresolved links because no federation is sent. Select full model or a 3D coordination view. |
| Send preview | Preflight and verify all direct loaded link sources before one host export; open host and original/separately exported IFCs as one federation, align and independently reread matched control points. |
| Update models | Export host again, replace it in the previously successful session, replace only IFC links whose source path or SHA-256 changed; recheck every placement. |
| Pull issues | Export the current Suite issue collection to a new local BCF 2.1 archive. |
| Open issues | Open BCF 2.1/3.x, pick a topic/viewpoint and navigate to exact IFC GUID matches in the host and loaded linked documents. |
| Settings | Select the trusted installed Suite MCP adapter. |

### Source preflight and export scope (v0.3)

- Prefer explicit IFC references from Revit (absolute, relative or resource hints). If only a generated `*.ifc.rvt` / `*.ifczip.rvt` path is exposed, try exactly its adjacent original file by stripping the final `.rvt`. Never re-export or modify the generated RVT cache, never recursively guess by filename, and reject competing source candidates.
- Before accepting a source, require at least four spatially distributed sampled control GUIDs, and at least two-thirds of distinct valid sampled GUIDs to be present in the selected IFC/IFCZIP (e.g. 12/14 and 11/14 accepted, 9/14 rejected). Generated cache identities may not exist in the source; absent GUIDs are logged and excluded from placement. The exact accepted identity set is checked again before the viewer is touched. The source plausibility threshold is deliberately tolerant of Revit-generated cache identities, not a proof of revision parity; the spatial spread and independent 10 mm placement post-check are unchanged. Prefer spatially distributed physical elements over generated/reference datums, with a datum-only fallback for models such as stramien/grid links. Record source size, UTC modification time and SHA-256. Plain IFC root identity scanning and SHA-256 now run on the same sequential file stream; IFCZIP still needs separate hash/decompression. A bounded ten-minute, same-process preliminary scan memo can reuse a previous result for identical path, size, last-write time and candidate GUID set; a fresh byte hash is still mandatory before host export and a fresh non-memoized scan+hash before viewer mutation. The memo is never revision certification. A source newer than its known IFC cache blocks transfer pending Revit reload or explicit selection of the actual archived revision. Missing/ambiguous/invalid files can be selected manually. A verified manual path is remembered per saved host and link instance as a local hint, rechecked each time; it does not override an accessible but rejected current candidate.
- A source with matching GUIDs and timestamps is not proof of exact loaded revision parity. The user must verify that the selected files match the currently loaded revisions before sending/updating. Reload updated IFC links in Revit. A content hash change after examination stops the transfer before changing Suite.
- Native RVT links are planned for automatic separate export using Revit 2024's public `IFCLinkDocumentExportScope` on the actual loaded link document. Export full model, last phase, internal coordinates, no nested links; apply and check placement in Suite afterwards. No open, detach, copy, reload, unload, save or sync of any RVT. A separate IFC supplied manually is still supported. Original IFC caches are never re-exported or assigned generated RVT export IDs.
- The generated native export uses at least four spatially distributed source-confirmed control GUIDs (rather than the two-thirds guessed-source threshold, since the connector itself produced that file from the loaded document). It still undergoes the 10 mm independent alignment post-check.
- Native export cache is **conservatively limited to the current Revit process**. Require matching loaded document identity, DocumentVersion GUID + number of saves, unmodified document, open workset state, native export profile/phase/location, Revit build and loaded IFC assembly fingerprints, and matching SHA-256 of the cached IFC. Missing/unknown revision state or invalidated bytes means a new export. After restarting Revit the native export is refreshed. Original imported IFCs are reused directly every time.
- The native link-only diagnostic command can populate the cache before the host export or test the linked-document export independently. Transfer cannot begin until all loaded direct link IFCs are available and verified. Repeated native link placements remain blocked; they cannot be silently merged into a single position.
- Select **Full model** or an existing orthographic **Coordination view**. In the latter case the host export passes `IFCExportOptions.FilterViewId` and `VisibleElementsOfCurrentView=true`; control candidates are sampled in that view. Permanently hidden elements are excluded according to Revit exporter visibility rules; temporary hide/isolate is not supported. The original linked IFCs are still complete, regardless of their visibility in the selected view. Filtered host results are not full-project clash coverage.
- Preflight is diagnostic; no `Document.Export()` call occurs until the user expressly proceeds. Unresolved transfer blockers and an incompatible previous update scope stop before host export. Prepare package can export the host alone for diagnosis even with unresolved links. A small/collinear view can be exported diagnostically, but cannot be sent without four well-spread host controls.
- Update retains unchanged linked IFCs by hash. Native host IFC is exported again: Revit unsaved edits cannot be proven absent using file timestamps. Switching scope/view/phase or upgrading from v0.2 requires **Send preview** once to create a fresh v0.3 session.

The host export uses a shared coordinate base and excludes links; Revit's export transaction is rolled back without saving/syncing the model. The link inventory records Revit transforms in millimetres. Original IFCs are reused, not edited or re-exported. File/MCP work runs off the Revit command thread; API access stays on it.

### Placement guard

Do not rely on the preview for production clash detection until validated in your real projects. Revit cached-link coordinates are not necessarily original IFC coordinates. The connector samples spatially distributed bounding-box centres, confirms their IFC GUIDs against the exact source STEP file, and then matches unique case-sensitive GlobalIds in Suite. It fits rigid yaw/translation (no scale, mirror or tilt) between host coordinates and scene, and between each link and the host frame. The fit requires at least four unique matches, 1 m span in plan, 0.3 m off-axis spread and max residual 10 mm. After applying Suite placement it rereads the controls; if any fail, the operation reports failure, not a trusted federation. A successful sampled fit is not a full-geometry proof.

If bounding-box centres differ between Revit and Suite, there are too few usable GUIDs, source geometry is stale, or the Suite adapter lacks a required capability, the preview may stop rather than guess. Small/collinear models may fail. Unloaded/nested links are not transferred; a native RVT whose export cannot be planned or verified, unresolved source paths, repeated IFC instances and duplicate basenames block sending before export. Reload the IFC links in Revit before transfer; the connector cannot prove that the loaded cache corresponds to the current file on disk. A failure during Suite mutations may leave a partially changed viewer session; save viewer work before sending/updating, and run a fresh preview after correcting the cause.

### BCF navigation

The issue picker reads selected BCF component GUIDs (or explicit visible exceptions only when default visibility is false). It searches exact retained IFC GUIDs in linked documents and IFC GUID/export IDs in the host. Missing/ambiguous objects are reported, never guessed. After approval, it creates/reuses an isometric **BCFier - Coordination Review** view with a section box padded by 500 mm, and attempts to select matching host and linked references. The dedicated view and selection are the only intended Revit changes. It does not import the BCF camera or change issue status/comments, modify geometry or save/sync. Issue status changes remain in Suite in this preview.

## Install the prebuilt Windows preview

Open the successful GitHub Actions run for this branch and download the **BCFier-OpenBim-Revit2024-preview** artifact. Extract all files into a local folder (not inside the ZIP). With Revit closed, open PowerShell in that folder:

    .\install-preview.ps1 -WhatIf
    .\install-preview.ps1

This does not require the .NET SDK or administrator privileges. The artifact contains the connector DLL, a checksum, this README and its installer; no Autodesk DLLs. The checksum checks file consistency, not publisher identity: obtain the artifact only from this project's trusted GitHub Actions run. The installer copies only this DLL and writes its distinct per-user .addin manifest. It unblocks only the copied DLL so Revit can load it. The preview DLL is unsigned. If your organisation restricts unsigned add-ins or scripts, follow its IT policy. Choose the installed Suite MCP adapter in the ribbon Settings after starting Revit.

## Build from source and install (Windows/Revit 2024)

Requires the .NET SDK, .NET Framework 4.8 Developer Pack and an installed licensed Revit 2024. The project references local Autodesk DLLs and does not redistribute them. Close Revit before installing:

    cd Bcfier.OpenBim.Revit2024
    .\build-install.ps1 -BuildOnly
    .\build-install.ps1

For a nonstandard installation pass -RevitInstallDir "D:\Autodesk\Revit 2024". Installation is per user; no administrator is required by the script. Remove the Bcfier.OpenBim.Revit2024.addin manifest under %APPDATA%\Autodesk\Revit\Addins\2024 to disable it. The original BCFier manifest is not touched. Select the official open-3d-viewer-mcp.exe from the Open BIM Suite installation on first use; the adapter can start the viewer when installed alongside its official binaries. Save any open Suite session before the first send.

## Diagnostics

Packages are stored under %LOCALAPPDATA%\BCFier\OpenBimSuite\Packages. Inspect coordination-manifest.json (schema 3), alignment-report.txt, and transfer-result.txt in the newest package directory. The manifest is written before export and records source/cache paths, sampled controls and categories, per-link Revit sampling/source-check/total timings, total preflight timing, scope/view, export status and loaded IFC assembly identities. The manifest contains local source paths, model IDs, controls and transforms; redact private paths if sharing outside your project. Exported BCF archives go under %LOCALAPPDATA%\BCFier\OpenBimSuite\Issues. Retain the last successful package while testing incremental updates.

## Automated checks

From the repository root run .\tests\Run-OpenBimProtocolSmoke.ps1 on Windows with .NET SDK and .NET Framework 4.8 Developer Pack. This builds a synthetic MCP server and tests batch requests, Unicode paths, old capability rejection, tool errors, partial model loads, GUID encoding, rigid mapping/rejection, BCF selection/visibility/DTD handling, IFC/IFCZIP identity scanning, source stream hash/buffer boundary/memo invalidation and deterministic physical-first sampling, native revision-cache key and tamper checks, pending-link blockers, generated source identity guards, source resolution, cache sibling and relative path checks, stale and incorrect source rejection, native RVT/manual source handling, pre-export blockers, timestamp-preserving content changes, full synthetic federation alignment, revision replacement, scope-change rejection, and an intentionally ignored placement that must fail a fresh residual check. The GitHub Actions Windows workflow runs the same smoke suite. It does not exercise Autodesk APIs or the real Suite process. CI also attempts a compile-only check using the community NuGet packages Nice3point.Revit.Api.RevitAPI/RevitAPIUI/RevitAPIIFC pinned to 2024.3.60. Those references are restored temporarily on the runner; they are not shipped or installed by the add-in. CI uploads only the connector's own DLL, its SHA-256 checksum, README and installer after successful compile. Actual installed-Revit build and integration tests remain required.

## First live test checklist

Native RVT test: in a disposable host with a direct native RVT link, run Model preflight and check **Export loaded RVT**, then **Prepare RVT links** to test only that link export. Inspect the generated IFC and manifest. Run preflight again (same Revit session) and check **Reuse native RVT IFC** if the loaded revision and export state allow caching. Change/save and reload the linked native model; it should be planned for export again. If the scope fails, the original RVT must remain unchanged, no transfer should start, and the separately exported IFC selection remains available. Do not rely on placement until independently verified in Suite.


1. Build/install; confirm Add-Ins > Open BIM Suite, all eight commands, and no startup error.
2. On a disposable project with several spatially distributed host elements and IFC objects, reload the IFC links. Include one IFC placed with deliberate XY translation, Z offset and yaw. Model preflight: inspect the original IFC paths and cache paths. Confirm no IFC export or viewer operation occurred. Resolve missing sources; close and run Model preflight again to check remembered hints.
3. Powerhouse diagnosis: duplicate an orthographic 3D view, hide only element 22249974 permanently, choose Prepare package > Coordination view > Export host for diagnosis. Inspect the exported IFC. Compare with a full model export separately only if appropriate. Review the manifest's ExportStatus and loaded IFC assembly versions; the connector does not repair IFC exporter version conflicts or guarantee a responsive Revit export.
4. Save Suite work; Send preview. Confirm the host and exactly the loaded direct IFC files appear. Check alignment-report.txt for source controls, fit results and fresh residual measurements. Independently compare several recognisable points in both applications, including elevation and orientation.
5. Only after manual placement verification: create a clash issue involving a host element and a linked IFC element. Pull issues, open the resulting BCF, choose the issue; check correct objects and section box in Revit. If no component GUIDs are exported, inspect the BCF viewpoint first.
6. Modify one host element, reload one revised IFC, and Update models. Verify changed files are replaced, unchanged IFCs remain, issue list persists, no duplicate models appear and position is still correct.
7. Try an unresolved source or deliberately unsupported placement on a disposable project; confirm the error is explicit, never a false alignment-success message.

## Upstream contracts consulted

- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/remote/mcp.rs (open_file paths/add, list_models, find_elements, place_model, collab_bcf)
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/remote/mod.rs
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/crates/suite-app/src/app/common/origin.rs
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/bin/open-3d-viewer-mcp.rs
- https://www.revitapidocs.com/2024/60ae5791-59a1-79c6-b2e6-e3e235b936b5.htm (public linked-document export scope)
- https://github.com/Autodesk/revit-ifc/tree/Release_24.x.x
- https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Advanced_Topics/Revit_API_Revit_API_Developers_Guide_Advanced_Topics_Linked_Files_html.html

Source preview; not yet compiled against the licensed Revit 2024 installation and not yet tested in the actual Suite UI. Next: live compatibility and control-centre validation, BCF camera/visibility/status round-trip, native RVT runtime validation, repeated/nested link configurations.
