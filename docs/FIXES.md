# QA round 4: fixes

Source: `MyUserApp-QA\round4\QA-report-round4.md` (round 4, tip ba698da) and, for the earlier issues, `MyUserApp-QA\FULL-QA-REPORT.md`.
Branch `fod-integration` only. Each row: issue → status → commit(s). Status words: **fixed**, **partly** (what is left is said), **won't fix** (reason), **was fixed** (already fixed before this round, confirmed by QA), **pending**.

Product decisions taken while fixing are listed at the end.

## Go-live blockers (in the order fixed)

| ID | Issue | Status | Commit | Notes |
|---|---|---|---|---|
| C2 | Delete image deletes the user's original file | fixed | C2, 7c4c4c3 | Always removed from the report; only files inside the app's `ReportImages` go to the Recycle Bin; any other file stays, with the note "Removed from the report; original file left in place: <path>" in the editor's status line (no extra box). Tests: `DeleteImageTests`. |
| R3-C1 | A crash or full disk during save can make the database unreadable | fixed | ce22530 | One writer for users, reports and options (`Services/JsonStore.cs`): temp file in the same folder, flushed to disk, swapped in with `File.Replace` keeping `.bak`; a dated copy per day in `backup\` (14 kept); refused with a message when the disk has no room; retried when the file is locked for a moment. Loading moved out of the static constructors. Tests: `DataFileTests` (no real kill/power-cut test in the suite: a half-written temp file next to the data file is simulated). |
| R4-H1 | "No, don't save" keeps moved and resized circles | fixed | fb155af | The editor works on a deep copy of the report (circles, adjustments, image list, metadata) and copies it back only on Save; "No" reloads the last saved state. Tests: `EditorStateTests`. |
| H3 | "No, don't save" doesn't discard (brightness, added images) | fixed | fb155af | Same fix as R4-H1: brightness/contrast of saved adjustments and images added with Add Images no longer leak; an unsaved Add Images copy goes to the Recycle Bin on "No". |
| H6 | Undo clears the "unsaved changes" flag | fixed | fb155af | "Unsaved changes" is computed by comparing the editor's content with the last save, after every change, undo and redo: undoing back to the saved state is clean, undoing one of several changes stays dirty. |
| R4-H3 | DICOM pictures left out of every JPG export | fixed | 4d2a0c1 | One loader for every export (`PictureRenderer.Load`, the same fo-dicom → SKBitmap path as the editor), so DICOM pictures are exported as JPEG by Save, Export Selected and single export. Tests: `ExportTests` (on sample DICOMs). |
| D2 | Render + draw + write JPG block copied three times | fixed | 4d2a0c1 | `PictureRenderer` (load, colour filter, compose + JPEG) and `ReportExporter` (names, per-picture export, report folder) replace the three copies. |
| R4-L4 | Export file names collide; writer doesn't truncate | fixed | 4d2a0c1 | Unique names per export (`L7_dcm.jpg`/`L7_jpg.jpg` when two pictures share a name); every file written to a temp name and moved over the target (no tail of an older, longer file). |
| R4-H4 / H4 | Switching pictures quickly shows the wrong picture | fixed | a2d829b | Load token + captured path: a stale load is dropped and its bitmap freed; the screen is blank (never the previous picture) while a picture decodes; the detector gets the selected picture's file. A picture that can't be shown is named in the status line (no box), its circles kept. Tests: `ImageLoadTests`. |
| R4-H2 | Detector warnings and the CPU-fallback note don't reach the inspector | fixed | c970ff7 | `FodDetector.Detect` returns `FodDetection` (still an `IReadOnlyList<FodCircle>`) with Warnings, Device, ProviderNote, SwitchedToCpu, Seconds; `FodCircle.Score`. The editor shows warnings (⚠) under the result line, says once in plain words when the GPU is given up, keeps the notes with the report (`AiNotesByImage`) so a reviewer sees them, and shows a selected AI circle's score. Tests: `DetectionTests.R4H2_*`, `RobustnessTests.R4H2_*`. |
| R4-M9 | One odd picture moves the detector to the CPU for the session | fixed | c970ff7 | Pictures under 384 px a side get `FodInputException` ("too small for FOD detection") before inference. A GPU failure is retried on separate CPU sessions; the GPU is given up only if the CPU succeeds, otherwise the GPU stays and the picture gets a plain message. Test: `R4M9_TinyPicture_*`. |
| R4-M4 | Long detection: no progress, no cancel, blocks every picture, result can be lost | fixed | c970ff7 | Progress with elapsed time and estimate, a Cancel button (overlay and status area), the overlay only over the analysed picture, undo history per picture (a result that lands off screen is undoable there), Finish/close while running asks once (stop / keep working). The detector waits on a cancellable semaphore. Tests: `DetectionTests.R4M4_*`, `RobustnessTests.R4M4_*`. |
| R2-H1 | `ProjectName` used as a folder name unchecked (`..`) | fixed | 4d2a0c1 | Export folders are named `<safe name> [<first 8 of ReportId>]` (invalid characters, trailing dots, "."/".." removed; 60 characters max) and checked to be inside the exports folder; the app no longer deletes whole folders. |
| R2-H2 | Reports share one export folder | fixed | 4d2a0c1 | One export folder per report (ReportId in the name). The app deletes only files it wrote (manifest); the user's own files in the folder are kept. |
| H5 | A corrupt or empty data file crashes the app; options silently reset | partly | ce22530 | Never crashes on a damaged, empty, wrong-shape, locked or read-only file: the backup is loaded, the damaged file is kept as `*.corrupt-<time>`, the user is told; options are never reset over a damaged file; a failed save shows a message and keeps the data in memory. Users are checked (nameless entries dropped, [Deleted User] never admin, always one real admin). Rest: start-up retry is a restart (the services are lazy and re-loadable). |
| H8 | Plain-text passwords, built-in default accounts | pending | | |
| R2-H3 | Any assignee can rewrite Inspector/Verifier | pending | | |

## New issues (round 4)

| ID | Issue | Status | Commit | Notes |
|---|---|---|---|---|
| R4-M1 | Detect again throws away adjusted AI circles | fixed | c970ff7 | Detect again replaces only untouched AI circles; adjusted ones are kept and a new alarm inside a kept circle is not added again; the result line says how many were kept. Test: `R4M1_DetectAgain_*`. |
| R4-M2 | A moved AI circle keeps no record of the adjustment | fixed | c970ff7 | Option 1: the circle stays AI/red, gets `AdjustedBy` (user) and `AiOriginal` (the detector's position), drawn dashed; undo removes the mark with the move. Saved in the report JSON and as an `AdjustedBy` attribute of EllipseAnnotation (non-Latin-1 names as character references); unchanged circles keep the vendor's exact bytes. Tests: `DetectionTests.R4M2_*`. |
| R4-M3 | Hit area 23 % larger vertically; a press there resizes | pending | | |
| R4-M5 | DICOM thumbnails rendered at full size on the UI thread | pending | | |
| R4-M6 | Circles stored in a DICOM are invisible; re-saving duplicates them | pending | | |
| R4-M7 | Wrong model file or bad settings: nonsense alarms, no warning | fixed | c970ff7 | `model_sha256` in fod_deploy.json (written by tools/export_onnx.py) checked at load; thr in (0,1), merge_mm, pixel_mm, display_radius_factor > 0, cpu_threads ≥ 0, execution_provider in auto/directml/cpu; anything else refuses to start with a plain sentence. Adapter mismatch was already a ProviderNote, now shown. Tests: `RobustnessTests.R4M7_*`. |
| R4-M8 | ~4 GB (GPU) / ~9 GB (CPU) process memory | partly | c970ff7 | CPU sessions run without the ONNX memory arena (memory is returned after each run; results unchanged, CPU parity tests pass). GPU memory and the effect on the station not measured here: manual check. |
| R4-L1 | Model and settings faults show raw technical messages | fixed | c970ff7 | Setup faults become `FodSetupException` with one sentence ("The FOD detector is not installed correctly (a model file is damaged...). Manual inspection is not affected. Contact support."), Hebrew + English in the box, technical text in the app log; the Detect button reads "Detect FOD (unavailable)" with the reason as tooltip, and still retries on click. Tests: `RobustnessTests.R4L1_*`. |
| R4-L2 | Single export says "exported successfully" when it wrote nothing | fixed | 4d2a0c1 | Single export says success only when the file was written; otherwise it names the picture and the reason. |
| R4-L3 | Compressed DICOM can't be opened; codec package not registered | pending | | |
| R4-L5 | ONNX `SessionOptions` never disposed | fixed | c970ff7 | SessionOptions are disposed once the sessions are created (DirectML and CPU). |

## Earlier issues (status in round 4 → now)

| ID | Issue | Round-4 status | Status | Commit | Notes |
|---|---|---|---|---|---|
| C1 | Every non-admin login crashes | Fixed | was fixed | | |
| C3 | Add Images crashes on a shared sort key | Fixed | was fixed | | |
| M14 | Data location depends on the working directory / program folder | Still present | pending | | |
| R3-H1 | Photos stored by absolute path in the program folder | Still present | pending | | |
| H7 | One undecodable image makes Save crash | Changed | fixed | 4d2a0c1 | An undecodable picture is skipped and listed with the reason in the one completion message; the others are exported. |
| H1 | Combined report groups by type | Fixed (main trigger) | pending | | residual: two (R) reports, first wins |
| H2 | Combined report never works with default side names | Fixed for new installs | pending | | residual: old `Left`/`Right` options |
| M15 | No global exception handling and no logging | Still present | pending | | |
| M10 | Closing with unsaved changes asks twice | Still present | fixed | fb155af | After "No" the editor is back to the saved state, so it is not dirty and a second close doesn't ask. |
| M3 | UI selection state saved and changes export colours | Still present | fixed | fb155af, 4d2a0c1 | Selection not saved; exports draw circles in the author's colour (the selected one too). Test: `M3_ExportedColour_IsTheAuthorColour_EvenWhenSelected`. |
| M17 | Vulnerable / unused NuGet packages | Worse | pending | | |
| R2-M5 | Partially valid JSON loads and crashes later | Still present | fixed | ce22530 | `ReportService.Normalize`: null records, lists and dictionaries repaired, missing names rebuilt, repairs listed to the user. Users checked in `UserService.Reload`. |
| M16 | Concurrent use or locked files: last writer wins | Still present | pending | | |
| R2-M6 | Two reports with the same ReportId | Still present | fixed | ce22530 | Duplicate ReportIds get new IDs at load (user told); `UpdateReport` finds the report by reference first; `AddReport` never adds a second report with the same ID. |
| M7 | Editor rewrites the project name in another format | Still present | fixed | fb155af | One name format, `InspectionReportModel.BuildProjectName` ("Type * Tail (Side)", Report Entry's), used by the editor too. |
| R2-M7 | EXIF orientation ignored | Still present | pending | | |
| R2-M8 | Large photos: memory and UI-thread cost | Worse | pending | | |
| R3-M1 | Crash or full disk during export leaves a partial export | Still present | fixed | 4d2a0c1 | The report export is written into a new temp folder with a manifest, then swapped in; the previous export is kept until the new one is complete; if the folder is in use the files are replaced one by one, each atomically. |
| R2-M2 | Delete Image during an export crashes the export | Still present | fixed | fb155af, 4d2a0c1 | Save exports from its own snapshot (new objects), so Delete Image during an export can't change it; a second Save while one runs is ignored. Test: `R2M2_DeleteImageDuringSave_DoesNotCrash`. |
| M8 | Export overwrites same-name files, mislabels formats | Partly fixed | fixed | 4d2a0c1 | Same as R4-L4. |
| R2-M1 | Exported image held open crashes Save | Changed | fixed | 4d2a0c1 | A JPEG held open by another program is listed ("open in another program; the previous export of it is still there"), the rest is exported. |
| M13 | Excel → PDF flow weak points, no PDF without Excel | Still present | pending | | |
| M12 | Excel status mapping duplicated; header fields never filled | Still present | pending | | |
| M1 | Circle radius wrong on non-square images | Still present | pending | | |
| M11 | "Zoom out" makes large images bigger | Still present | pending | | |
| R2-M3 | Delete Image silently saves every other pending edit | Still present | fixed | fb155af | Delete Image no longer saves the report: it removes the image from the working copy (unsaved change); the app's copy goes to the Recycle Bin when the report is saved; "No" brings the image back. |
| M18 | Problems in the AI analysis flow | Changed | pending | | see R4-H2, R4-M1, R4-M4 |
| M2 | Hit-testing uses mixed units | Worse | pending | | see R4-M3 |
| M5 | New images default to "serviceable" | Still present | pending | | |
| M4 | "Unserviceable" button never turns red | Fixed | was fixed | | tooltip spelling fixed with M5 |
| R2-M4 | Image paths from the JSON opened unchecked (UNC) | Still present | pending | | |
| R2-M9 | `[Deleted User]` and admin offered as Inspector/Verifier | Still present | pending | | |
| R3-M2 | Disk fills up with no warning | Worse | pending | | |
| M9 | Report Entry drops images with the same name | Still present | pending | | |
| M6 | Report Entry drops the Test Date | Fixed | was fixed | | |
| L1 | Thumbnails decode at full resolution | Worse | pending | | see R4-M5 |
| L2 | Thumbnail converter throws on a corrupt image | Fixed | was fixed | | |
| R3-L4 | Timestamps from the local clock | Still present | pending | | |
| L10 | Build warnings | Worse | pending | | |
| R2-L9 | Default Test Date uses the culture's calendar | Still present | pending | | |
| R2-L2 | Look-alike user names accepted | Still present | pending | | |
| R2-L11 | Light theme has no selection colours | Still present | pending | | |
| L5 | Admin input validation | Still present | pending | | |
| L9 | Role checks case-sensitive | Still present | pending | | |
| R3-L3 | Exported images lose colour profile and capture time | Still present | pending | | |
| R2-L7 | Misleading export error for long names | Still present | partly | 4d2a0c1 | Folder names are capped at 60 characters and errors say "the file or folder name is too long". Option length is not limited when an option is added. |
| L8 | "Save complete" box asks a question | Still present | fixed | 4d2a0c1 | The completion box says what was saved and exported where ("2 of 3 picture(s) exported ... Folder: ...") and lists what was not, with reasons. |
| L3 | Rotation not saved but marks dirty | Still present | fixed | fb155af | Rotation is a view setting: no longer an unsaved change (it is still not saved, as before). |
| L4 | Native handle churn, undisposed editors | Worse | partly | a2d829b | A replaced editor is disposed at once (MainViewModel) and drops any load still running; the colour filter is disposed after each paint. Rest: SessionOptions with R4-L5. |
| R2-L1 | Ghost selection after Undo destroys Redo | Still present | pending | | |
| R2-L4 | Report creator opened as Inspector | Still present | pending | | |
| L6 | Dead and unfinished code | Worse | pending | | see section 5 |
| R3-L2 | Trailing colons in Hebrew PDF labels | Not re-tested | pending | | |
| L7 | Deleting a project leaves its folders | Still present | pending | | |
| R2-L5 | Hub "Next" past the end | Still present | pending | | |
| R2-L6 | Two queued Submit commands create two reports | Still present | pending | | |
| R3-L1 | Failed submit leaves copied images | Still present | pending | | |
| R2-L3 | Every copy fails, report still created | Still present | pending | | |
| R2-L10 | Accessibility gaps | Still present | pending | | |
| R2-L8 | Dates always in US format | Still present | pending | | |
| G-6 | Any assignee can delete a whole report | Still present | pending | | |
| G-8 | Deleting a user rewrites past reports | Still present | pending | | |
| G-12 | Either role can flip a status, no record | Still present | pending | | |
| G-5 | No audit trail, sign-off or locked state | Still present | pending | | |
| G-24 | No app/detector version stored | Still present | pending | | |

## Duplicate code (section 4)

| ID | Clone | Status | Commit | Notes |
|---|---|---|---|---|
| D1 | Excel cell map and Excel → PDF flow, twice | pending | | |
| D2 | Render + circles + JPG, three times | fixed | 4d2a0c1 | `PictureRenderer` (load, colour filter, compose + JPEG) and `ReportExporter` (names, per-picture export, report folder) replace the three copies. |
| D3 | Six unused converters | pending | | |
| D4 | Two `ImageItemModel` classes | pending | | |
| D5 | Add/Remove per option list | pending | | |
| D6 | Same property-setter body | pending | | |
| D7 | Image sort order twice | pending | | |
| D8 | Loading options into combo boxes | pending | | |
| — | `.dcm`/`.dicom` test in 12 places | pending |  | `PictureRenderer.IsDicom` is the app's one copy (the editor's 10 copies removed with D2); the detector keeps its own `FodPicture.IsDicomPath`. Converter: with R4-M5. |

## Code quality (section 5)

| Topic | Status | Commit | Notes |
|---|---|---|---|
| Dead code | pending | | |
| Unused packages | pending | | |
| `async void` / no global handler | pending | | |
| Swallowed exceptions | pending | | |
| Console / Debug output | pending | | |
| Disposal | pending | | |
| `FodDetector` lock can't be cancelled while waiting | pending | | |
| Warm-up failure not shown | pending | | |
| Magic numbers | pending | | |
| Naming and hygiene (CS0105, CS1998, CS0618, size of the editor view model) | pending | | |

## Product decisions

Each was taken as the safest user-preserving option; the Command Center or the users can overrule any of them.

1. **Delete image (C2):** the image always leaves the report. Only the app's own copy (inside `ReportImages`) is deleted, to the Recycle Bin, and only when the report is saved; "No, don't save" brings the image back. A file anywhere else stays on disk with the note "Removed from the report; original file left in place: <path>". No extra confirmation.
2. **Delete image no longer saves** the report's other pending edits (R2-M3); the editor saves only on Save / Save and Finish / "Yes" in the unsaved prompt.
3. **Rotation is a view setting** (not saved, not an unsaved change) (L3).
4. **Report name format** is "Type * Tail (Side)" everywhere (M7).
5. **Damaged data files are never overwritten:** the app loads the `.bak`, keeps the damaged file as `.corrupt-<time>`, and tells the user; options defaults are used in memory but not written over a damaged file (R3-C1, H5).
6. **Export folders** are named "<project name> [first 8 characters of the report ID]", one per report; earlier exports stay in their old folders. The app deletes only files listed in the folder's `.export-manifest.txt`; files the user put there are kept (R2-H1, R2-H2).
7. **Name collisions in one export** keep the extension in the name: `L7_dcm.jpg`, `L7_jpg.jpg` (R4-L4).
8. **Adjusted AI circles (R4-M2, option 1):** stay AI and red, drawn dashed, with `AdjustedBy` and the detector's original position; written to the DICOM as an `AdjustedBy` attribute.
9. **Detect again (R4-M1)** keeps AI circles the inspector adjusted, replaces the untouched ones, and doesn't re-add an alarm inside a kept circle.
10. **Detection while closing (R4-M4):** Finish/close asks once "Stop it and close?"; No keeps the editor open with the run going.
11. **Detector warnings are saved with the report** (`AiNotesByImage`), so a reviewer sees them later (R4-H2).
12. **Pictures smaller than 384 px a side** are refused by the detector with a plain message (R4-M9).
13. **The detector refuses unvalidated settings or model files** (checksums in `fod_deploy.json`); manual inspection keeps working, the Detect button says "(unavailable)" and still retries on click (R4-M7, R4-L1).
14. **Public detector API:** `Detect` now returns `FodDetection`, which is still an `IReadOnlyList<FodCircle>` (existing code compiles unchanged); setup faults are `FodSetupException` (wrapping the former `FileNotFoundException`), too-small pictures `FodInputException`.
15. **Tests never touch the real Recycle Bin** (`RecycleBin.Override`).
