# Open BIM Suite connector for Revit 2024 — preview 0.2

Independent local connector in the BCFier fork; the original Revit 2015–2022 projects and BCFier UI remain unchanged. The repository's existing GPL-3.0 licensing terms apply. No external service, AI model or cloud account is required.

## Commands

| Command | Behaviour |
| --- | --- |
| Prepare package | Export the current host to a new IFC4 Reference View file; inventory direct IFC link source files, instance placements and candidate control GUIDs. Does not open Suite. |
| Send preview | Open host and original IFC links as one federation, fit/align each link to the host frame, and independently reread matched control points. |
| Update models | Export host again, replace it in the previously successful session, replace only IFC links whose source path or SHA-256 changed; recheck every placement. |
| Pull issues | Export the current Suite issue collection to a new local BCF 2.1 archive. |
| Open issues | Open BCF 2.1/3.x, pick a topic/viewpoint and navigate to exact IFC GUID matches in the host and loaded linked documents. |
| Settings | Select the trusted installed Suite MCP adapter. |

The host export uses a shared coordinate base and excludes links; Revit's export transaction is rolled back without saving/syncing the model. The link inventory records Revit transforms in millimetres. Original IFCs are reused, not edited or re-exported. File/MCP work runs off the Revit command thread; API access stays on it.

### Placement guard

Do not rely on the preview for production clash detection until validated in your real projects. Revit cached-link coordinates are not necessarily original IFC coordinates. The connector samples spatially distributed bounding-box centres, confirms their IFC GUIDs against the exact source STEP file, and then matches unique case-sensitive GlobalIds in Suite. It fits rigid yaw/translation (no scale, mirror or tilt) between host coordinates and scene, and between each link and the host frame. The fit requires at least four unique matches, 1 m span in plan, 0.3 m off-axis spread and max residual 10 mm. After applying Suite placement it rereads the controls; if any fail, the operation reports failure, not a trusted federation. A successful sampled fit is not a full-geometry proof.

If bounding-box centres differ between Revit and Suite, there are too few usable GUIDs, source geometry is stale, or the Suite adapter lacks a required capability, the preview may stop rather than guess. Small/collinear models may fail. Unloaded/nested links and native RVT links are not transferred; unresolved source paths, repeated IFC instances and duplicate basenames block sending. Reload the IFC links in Revit before transfer; the connector cannot prove that the loaded cache corresponds to the current file on disk. A failure during Suite mutations may leave a partially changed viewer session; save viewer work before sending/updating, and run a fresh preview after correcting the cause.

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

Packages are stored under %LOCALAPPDATA%\BCFier\OpenBimSuite\Packages. Inspect coordination-manifest.json (schema 2), alignment-report.txt, and transfer-result.txt in the newest package directory. The manifest contains local source paths, model IDs, controls and transforms; redact private paths if sharing outside your project. Exported BCF archives go under %LOCALAPPDATA%\BCFier\OpenBimSuite\Issues. Retain the last successful package while testing incremental updates.

## Automated checks

From the repository root run .\tests\Run-OpenBimProtocolSmoke.ps1 on Windows with .NET SDK and .NET Framework 4.8 Developer Pack. This builds a synthetic MCP server and tests batch requests, Unicode paths, old capability rejection, tool errors, partial model loads, GUID encoding, rigid mapping/rejection, BCF selection/visibility/DTD handling, IFC/IFCZIP identity scanning, full synthetic federation alignment, revision replacement, and an intentionally ignored placement that must fail a fresh residual check. The GitHub Actions Windows workflow runs the same smoke suite. It does not exercise Autodesk APIs or the real Suite process. CI also attempts a compile-only check using the community NuGet packages Nice3point.Revit.Api.RevitAPI/RevitAPIUI pinned to 2024.3.60. Those references are restored temporarily on the runner; they are not shipped or installed by the add-in. CI uploads only the connector's own DLL, its SHA-256 checksum, README and installer after successful compile. Actual installed-Revit build and integration tests remain required.

## First live test checklist

1. Build/install; confirm Add-Ins > Open BIM Suite, all six commands, and no startup error.
2. On a disposable project with several spatially distributed host elements and IFC objects, reload the IFC links. Include one IFC placed with deliberate XY translation, Z offset and yaw. Prepare package; inspect the original IFC paths and the link transforms.
3. Save Suite work; Send preview. Confirm the host and exactly the loaded direct IFC files appear. Check alignment-report.txt for source controls, fit results and fresh residual measurements. Independently compare several recognisable points in both applications, including elevation and orientation.
4. Only after manual placement verification: create a clash issue involving a host element and a linked IFC element. Pull issues, open the resulting BCF, choose the issue; check correct objects and section box in Revit. If no component GUIDs are exported, inspect the BCF viewpoint first.
5. Modify one host element, reload one revised IFC, and Update models. Verify changed files are replaced, unchanged IFCs remain, issue list persists, no duplicate models appear and position is still correct.
6. Try an unresolved source or deliberately unsupported placement on a disposable project; confirm the error is explicit, never a false alignment-success message.

## Upstream contracts consulted

- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/remote/mcp.rs (open_file paths/add, list_models, find_elements, place_model, collab_bcf)
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/remote/mod.rs
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/crates/suite-app/src/app/common/origin.rs
- https://github.com/OpenAEC-Foundation/open-bim-suite/blob/main/src/bin/open-3d-viewer-mcp.rs
- https://github.com/Autodesk/revit-ifc/tree/Release_24.x.x
- https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Advanced_Topics/Revit_API_Revit_API_Developers_Guide_Advanced_Topics_Linked_Files_html.html

Source preview; not yet compiled against the licensed Revit 2024 installation and not yet tested in the actual Suite UI. Next: live compatibility and control-centre validation, BCF camera/visibility/status round-trip, handling more link configurations and IFC export settings.
