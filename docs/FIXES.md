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
| H5 | A corrupt or empty data file crashes the app; options silently reset | fixed | ce22530, f791a77 | Never crashes on a damaged, empty, wrong-shape, locked or read-only data file (ce22530); data files now live in the data folder (M14) and every swallowed error is logged (M15). |
| H8 | Plain-text passwords, built-in default accounts | fixed | f791a77 | Passwords stored as PBKDF2-SHA256 (120,000 iterations, salted). Existing users.json is migrated automatically on start (same logins keep working); plain-text copies in users.json.bak and backup\ are overwritten. admin/123 and new or reset accounts must choose a new password at the next login (ChangePasswordWindow). [Deleted User] can never log in. users.json removed from the repo. |
| R2-H3 | Any assignee can rewrite Inspector/Verifier | fixed | f791a77 | Inspector/Verifier are shown read-only in the editor; the administrator changes them in Admin Panel → Report Assignments (saved with an audit line in the app log). |

## New issues (round 4)

| ID | Issue | Status | Commit | Notes |
|---|---|---|---|---|
| R4-M1 | Detect again throws away adjusted AI circles | fixed | c970ff7 | Detect again replaces only untouched AI circles; adjusted ones are kept and a new alarm inside a kept circle is not added again; the result line says how many were kept. Test: `R4M1_DetectAgain_*`. |
| R4-M2 | A moved AI circle keeps no record of the adjustment | fixed | c970ff7 | Option 1: the circle stays AI/red, gets `AdjustedBy` (user) and `AiOriginal` (the detector's position), drawn dashed; undo removes the mark with the move. Saved in the report JSON and as an `AdjustedBy` attribute of EllipseAnnotation (non-Latin-1 names as character references); unchanged circles keep the vendor's exact bytes. Tests: `DetectionTests.R4M2_*`. |
| R4-M3 | Hit area 23 % larger vertically; a press there resizes | fixed | 8302464 | Grab area = circle + 5 screen pixels, measured in pixels (same all round); the resize band is centred on the line, so a press just outside draws a new circle and the rim is still easy to grab. |
| R4-M5 | DICOM thumbnails rendered at full size on the UI thread | fixed | 8302464 | ThumbnailLoader: thumbnails made off the UI thread, 256 px wide (DICOM rendered once and scaled down), cached by file time; Hub preview uses it too and drops stale loads. |
| R4-M6 | Circles stored in a DICOM are invisible; re-saving duplicates them | fixed | 8302464 | Circles stored in a DICOM are shown read-only in their own colour (never edited, saved into the report or exported twice). Saving skips circles the layer already has (±0.5 px); stored elements stay byte-for-byte. |
| R4-M7 | Wrong model file or bad settings: nonsense alarms, no warning | fixed | c970ff7 | `model_sha256` in fod_deploy.json (written by tools/export_onnx.py) checked at load; thr in (0,1), merge_mm, pixel_mm, display_radius_factor > 0, cpu_threads ≥ 0, execution_provider in auto/directml/cpu; anything else refuses to start with a plain sentence. Adapter mismatch was already a ProviderNote, now shown. Tests: `RobustnessTests.R4M7_*`. |
| R4-M8 | ~4 GB (GPU) / ~9 GB (CPU) process memory | partly | c970ff7 | CPU sessions run without the ONNX memory arena (memory is returned after each run; results unchanged, CPU parity tests pass). GPU memory and the effect on the station not measured here: manual check. |
| R4-L1 | Model and settings faults show raw technical messages | fixed | c970ff7 | Setup faults become `FodSetupException` with one sentence ("The FOD detector is not installed correctly (a model file is damaged...). Manual inspection is not affected. Contact support."), Hebrew + English in the box, technical text in the app log; the Detect button reads "Detect FOD (unavailable)" with the reason as tooltip, and still retries on click. Tests: `RobustnessTests.R4L1_*`. |
| R4-L2 | Single export says "exported successfully" when it wrote nothing | fixed | 4d2a0c1 | Single export says success only when the file was written; otherwise it names the picture and the reason. |
| R4-L3 | Compressed DICOM can't be opened; codec package not registered | fixed | 8302464 | App.ConfigureDicom registers NativeTranscoderManager (fo-dicom.Codecs): compressed DICOM opens in the editor and the detector. |
| R4-L5 | ONNX `SessionOptions` never disposed | fixed | c970ff7 | SessionOptions are disposed once the sessions are created (DirectML and CPU). |

## Earlier issues (status in round 4 → now)

| ID | Issue | Round-4 status | Status | Commit | Notes |
|---|---|---|---|---|---|
| C1 | Every non-admin login crashes | Fixed | was fixed | | |
| C3 | Add Images crashes on a shared sort key | Fixed | was fixed | | |
| M14 | Data location depends on the working directory / program folder | Still present | fixed | f791a77 | One data folder: MYUSERAPP_DATA_ROOT, else data_root.txt next to the program, else %ProgramData%\MyUserApp (shared by all Windows users). On first start the old users/reports/options and ReportImages are copied there from the working directory or program folder (nothing deleted, runs once, user told). Unwritable folder → warning at start. |
| R3-H1 | Photos stored by absolute path in the program folder | Still present | fixed | f791a77 | Photo paths inside the data folder are stored relative to it; old absolute ReportImages paths are remapped to the migrated copy. Missing pictures are listed when a report opens; their circles and status stay. |
| H7 | One undecodable image makes Save crash | Changed | fixed | 4d2a0c1 | An undecodable picture is skipped and listed with the reason in the one completion message; the others are exported. |
| H1 | Combined report groups by type | Fixed (main trigger) | fixed | 8302464 | Residual fixed: when two reports of the same side match, the newest is used and the user is told which. Tests: `ResidualTests.H1_TwoReportsForOneSide_TheNewestIsUsed_AndTheUserIsTold`, `ResidualTests.H1_OneReportPerSide_NoNoteAboutDuplicates` (added later, tests only). |
| H2 | Combined report never works with default side names | Fixed for new installs | fixed | 8302464 | Residual fixed: the side is read as L/R, Left/Right or the Hebrew names (and from the report name when the field is empty). Tests: `ResidualTests.H2_SideField_IsReadInEveryKnownSpelling` (17 cases), `ResidualTests.H2_EmptySideField_FallsBackToTheReportName_AndAFilledFieldWins`, `ResidualTests.H2_CombinedReport_WithOldOrHebrewSideNames_IsMade` (3 cases), `ResidualTests.H2_FolderWithoutOneSide_SaysSo_AndMakesNothing` (added later, tests only). |
| M15 | No global exception handling and no logging | Still present | fixed | 8302464 | App hooks DispatcherUnhandledException (logged, message says unsaved work is still open, app keeps running), TaskScheduler.UnobservedTaskException and AppDomain.UnhandledException; all go to the app log. async void handlers catch and log. |
| M10 | Closing with unsaved changes asks twice | Still present | fixed | fb155af | After "No" the editor is back to the saved state, so it is not dirty and a second close doesn't ask. |
| M3 | UI selection state saved and changes export colours | Still present | fixed | fb155af, 4d2a0c1 | Selection not saved; exports draw circles in the author's colour (the selected one too). Test: `M3_ExportedColour_IsTheAuthorColour_EvenWhenSelected`. |
| M17 | Vulnerable / unused NuGet packages | Worse | fixed | 8302464 | System.Security.Cryptography.Xml pinned to 10.0.16 (patched; FreeSpire.XLS pulls in 4.5.0). fo-dicom.Codecs is now used (R4-L3). |
| R2-M5 | Partially valid JSON loads and crashes later | Still present | fixed | ce22530 | `ReportService.Normalize`: null records, lists and dictionaries repaired, missing names rebuilt, repairs listed to the user. Users checked in `UserService.Reload`. |
| M16 | Concurrent use or locked files: last writer wins | Still present | fixed | 8302464 | Single instance per data folder (named Global mutex, any Windows account): a second copy says the app is already open and exits. Saves stay atomic (R3-C1). |
| R2-M6 | Two reports with the same ReportId | Still present | fixed | ce22530 | Duplicate ReportIds get new IDs at load (user told); `UpdateReport` finds the report by reference first; `AddReport` never adds a second report with the same ID. |
| M7 | Editor rewrites the project name in another format | Still present | fixed | fb155af | One name format, `InspectionReportModel.BuildProjectName` ("Type * Tail (Side)", Report Entry's), used by the editor too. |
| R2-M7 | EXIF orientation ignored | Still present | fixed | 85f0531 | Photos are decoded through SKCodec and turned upright by their EXIF orientation everywhere (editor, thumbnails, Hub preview, exports). Circles saved by earlier versions on sideways photos are moved to the same spot automatically when a report loads (once; PictureOrientation=1 marks it). |
| R2-M8 | Large photos: memory and UI-thread cost | Worse | fixed | 85f0531 | Grey DICOM held as 8-bit (15 MB instead of 61 MB, full detail, never scaled); photos over 6000 px are scaled for the editor only (exports use the full picture); the colour filter is made once per brightness/contrast change. |
| R3-M1 | Crash or full disk during export leaves a partial export | Still present | fixed | 4d2a0c1 | The report export is written into a new temp folder with a manifest, then swapped in; the previous export is kept until the new one is complete; if the folder is in use the files are replaced one by one, each atomically. |
| R2-M2 | Delete Image during an export crashes the export | Still present | fixed | fb155af, 4d2a0c1 | Save exports from its own snapshot (new objects), so Delete Image during an export can't change it; a second Save while one runs is ignored. Test: `R2M2_DeleteImageDuringSave_DoesNotCrash`. |
| M8 | Export overwrites same-name files, mislabels formats | Partly fixed | fixed | 4d2a0c1 | Same as R4-L4. |
| R2-M1 | Exported image held open crashes Save | Changed | fixed | 4d2a0c1 | A JPEG held open by another program is listed ("open in another program; the previous export of it is still there"), the rest is exported. |
| M13 | Excel → PDF flow weak points, no PDF without Excel | Still present | fixed | 8302464 | With Excel installed the workbook still opens for editing first; without Excel (or if it can't start) the PDF is made directly from the filled template. PDF written on a worker thread via a temp file; temp workbook deleted; async void caught and logged. |
| M12 | Excel status mapping duplicated; header fields never filled | Still present | fixed | 8302464 | ExcelReportService: one 44-cell map (case ignored), header filled (tail number C9, reason I9; location F9 left for the inspector), pictures without a cell listed to the user. Editor copy deleted. |
| M1 | Circle radius wrong on non-square images | Still present | fixed | 8302464 | Drawn radius measured in pixels (passes through the pointer in every direction), stored as a fraction of the width like resize. |
| M11 | "Zoom out" makes large images bigger | Still present | fixed | 8302464 | Zoom-out limit = min(0.1, half the fit scale); zooming out never enlarges, zooming in never shrinks. |
| R2-M3 | Delete Image silently saves every other pending edit | Still present | fixed | fb155af | Delete Image no longer saves the report: it removes the image from the working copy (unsaved change); the app's copy goes to the Recycle Bin when the report is saved; "No" brings the image back. |
| M18 | Problems in the AI analysis flow | Changed | fixed | c970ff7 | Remaining parts fixed: warnings kept and shown (R4-H2), adjusted circles kept (R4-M1), cancel/undo/overlay (R4-M4); MockAnnotationService deleted (85f0531). |
| M2 | Hit-testing uses mixed units | Worse | fixed | 8302464 | See R4-M3. |
| M5 | New images default to "serviceable" | Still present | fixed | 8302464 | New pictures start as לא נבדק (not reviewed); the button marks שמיש / גו"ז. Save says how many are still not reviewed (no question); Excel leaves their cell empty. Existing stored statuses are kept. |
| M4 | "Unserviceable" button never turns red | Fixed | was fixed | | tooltip spelling fixed with M5 |
| R2-M4 | Image paths from the JSON opened unchecked (UNC) | Still present | fixed | 8302464 | AppPaths.IsSafeToOpen: network (\\server), device and '..' paths from a report file are never opened (loader, thumbnails, Hub preview, missing check); such pictures stay in the report as 'can't be opened'. |
| R2-M9 | `[Deleted User]` and admin offered as Inspector/Verifier | Still present | fixed | 8302464 | Report Entry offers only real non-admin accounts; the editor no longer offers assignees at all (R2-H3). |
| R3-M2 | Disk fills up with no warning | Worse | fixed | 8302464 | Warning (not a block) below 5 GB free on the data folder's disk at start-up and on Submit. |
| M9 | Report Entry drops images with the same name | Still present | fixed | 8302464 | Same-name pictures from different folders are both kept (L7 (2).jpg); the same file picked twice counts once; per report folder named by its ID. |
| M6 | Report Entry drops the Test Date | Fixed | was fixed | | |
| L1 | Thumbnails decode at full resolution | Worse | fixed | 8302464 | See R4-M5. |
| L2 | Thumbnail converter throws on a corrupt image | Fixed | was fixed | | |
| R3-L4 | Timestamps from the local clock | Still present | fixed | 2fcccf4 | Start-up warns when the computer clock is behind the newest saved report. Stored times stay local with their UTC offset (System.Text.Json writes it), so they are unambiguous. |
| L10 | Build warnings | Worse | partly | a141784 | CS0105, CS1998 and CS0618 fixed; nullable annotations added where they are certain (events, ICommand signatures, optional null parameters): 471 → 409 warnings (about 205 unique, all nullable warnings in code written before nullable checking). The rest need a look at each place; TreatWarningsAsErrors is not turned on. |
| R2-L9 | Default Test Date uses the culture's calendar | Still present | fixed | ce22530 | Default Test Date written with the invariant (Gregorian) calendar, ISO yyyy-MM-dd. Tests: `ResidualTests.R2L9_DefaultTestDate_IsGregorianIso_InEveryCulture` (he-IL with the Hebrew calendar, he-IL, ar-SA, th-TH, fa-IR, en-US; added later, tests only). |
| R2-L2 | Look-alike user names accepted | Still present | fixed | 2fcccf4 | New user names are normalised (NFKC, invisible characters removed, spaces collapsed), limited to letters, digits, spaces and . _ -, and compared in that form (look-alikes refused). |
| R2-L11 | Light theme has no selection colours | Still present | fixed | 2fcccf4 | Light theme defines the selection colours like the dark theme. |
| L5 | Admin input validation | Still present | fixed | 85f0531 | Options: trimmed, blank refused, duplicates found case-insensitively (ce22530). Admin panel: the Add buttons and Add User stay disabled for blank or whitespace input. |
| L9 | Role checks case-sensitive | Still present | fixed | 85f0531 | UserService.SameName (case and spaces ignored) used for every role check: editor, Hub roles, report list, login. |
| R3-L3 | Exported images lose colour profile and capture time | Still present | fixed | 2fcccf4 | Photos are decoded into sRGB (their ICC profile is applied); exported JPEGs carry the source EXIF block with the orientation set to upright. |
| R2-L7 | Misleading export error for long names | Still present | fixed | 4d2a0c1, a141784 | Also: option values longer than 60 characters are refused when they are added (with a message). |
| L8 | "Save complete" box asks a question | Still present | fixed | 4d2a0c1 | The completion box says what was saved and exported where ("2 of 3 picture(s) exported ... Folder: ...") and lists what was not, with reasons. |
| L3 | Rotation not saved but marks dirty | Still present | fixed | fb155af | Rotation is a view setting: no longer an unsaved change (it is still not saved, as before). |
| L4 | Native handle churn, undisposed editors | Worse | fixed | a2d829b, 85f0531 | Replaced editors disposed at once (a2d829b); one cached colour filter per editor, disposed with it; SessionOptions disposed (R4-L5). |
| R2-L1 | Ghost selection after Undo destroys Redo | Still present | fixed | 85f0531 | Undo/Redo drop a selection whose circle is gone; Delete ignores a ghost selection, so Redo survives. |
| R2-L4 | Report creator opened as Inspector | Still present | fixed | 85f0531 | After Submit the creator opens the report in the role it gives them (inspector, verifier or both); a creator who is not assigned goes to the Hub with a message. |
| L6 | Dead and unfinished code | Worse | fixed | 85f0531 | Removed: ImageExportService, MockAnnotationService, 10 unused converters, DashboardViewModel, the editor's Excel copy and unused user list, Models/ImageItemModel (GetOrCreateReportImageFolder was already gone); stale Compile Remove entries dropped. |
| R3-L2 | Trailing colons in Hebrew PDF labels | Not re-tested | not changed |  | Not re-tested in round 4, so outside the brief; needs a check of a real Hebrew PDF (product decision 32). |
| L7 | Deleting a project leaves its folders | Still present | fixed | 2fcccf4 | Deleting permanently sends the report's picture folders (unless another report uses them) and its export folder to the Recycle Bin; a copy of the record stays in deleted-reports\. |
| R2-L5 | Hub "Next" past the end | Still present | fixed | 85f0531 | Hub Next/Previous only move inside the list; the index is clamped before use. |
| R2-L6 | Two queued Submit commands create two reports | Still present | fixed | 8302464 | Submit ignores a second click while one runs. |
| R3-L1 | Failed submit leaves copied images | Still present | fixed | 8302464 | A report that can't be saved is not kept in memory and its copied pictures are removed. |
| R2-L3 | Every copy fails, report still created | Still present | fixed | 8302464 | If no picture could be copied no empty report is created; partial failures are listed in one message. |
| R2-L10 | Accessibility gaps | Still present | fixed | 2fcccf4 | Buttons and inputs with a tooltip have AutomationProperties.Name; grids and tree named; thumbnails, reports and folders have readable names (ToString); Enter opens the selected report in the Hub tree and list. |
| R2-L8 | Dates always in US format | Still present | fixed | 2fcccf4 | Hub dates shown as yyyy-MM-dd HH:mm (unambiguous in every locale). |
| G-6 | Any assignee can delete a whole report | Still present | fixed | 2fcccf4 | Hub Delete hides the report (IsDeleted, DeletedBy, DeletedAt) and audits it; Admin Panel → Deleted Reports restores it or deletes it permanently. |
| G-8 | Deleting a user rewrites past reports | Still present | fixed | 2fcccf4 | Users are disabled, not deleted (IsActive): names stay on past reports, login refused, not offered for new work, Enable undoes it; the last active admin can't be disabled. Reports already rewritten by older versions are not changed back. |
| G-12 | Either role can flip a status, no record | Still present | fixed | 2fcccf4 | Each saved status change records who and when (StatusChangedBy) and goes to the audit log; both roles may still change statuses. |
| G-5 | No audit trail, sign-off or locked state | Still present | fixed | 2fcccf4 | Append-only audit\audit-yyyy.jsonl (UTC, user, action, report, detail): logins, report created/saved/deleted/restored/removed, status changes, assignments, users added/disabled/enabled, password changes. A signed/locked report state is not added (see decisions). |
| G-24 | No app/detector version stored | Still present | fixed | 2fcccf4 | Reports store AppVersion and SchemaVersion (2) on every save; AI notes name the detector (model checksums, threshold) and the app version. |

## Duplicate code (section 4)

| ID | Clone | Status | Commit | Notes |
|---|---|---|---|---|
| D1 | Excel cell map and Excel → PDF flow, twice | fixed | 8302464 | One copy in ExcelReportService; the editor's unbound copy removed. |
| D2 | Render + circles + JPG, three times | fixed | 4d2a0c1 | `PictureRenderer` (load, colour filter, compose + JPEG) and `ReportExporter` (names, per-picture export, report folder) replace the three copies. |
| D3 | Six unused converters | fixed | 85f0531 | All unused converters deleted (the six of D3 plus AuthorToBrush and three SelectedTo* converters). |
| D4 | Two `ImageItemModel` classes | fixed | 8302464 | The unused Models/ImageItemModel.cs removed. |
| D5 | Add/Remove per option list | fixed | ce22530 | One AddOption/RemoveOption for every option list. |
| D6 | Same property-setter body | fixed | a141784 | BaseViewModel.SetField(ref, value) for the plain setters (12); the editor's report fields share SetReportField and brightness/contrast share Adjust. |
| D7 | Image sort order twice | fixed | a141784 | One ImageOrder (Rank, Sort, Codes) used by Report Entry, the editor and the Excel cell map. |
| D8 | Loading options into combo boxes | left as is |  | Each screen fills its lists in a few one-line assignments from OptionsService; the report rates it minor (leave or share), so it is left. |
| — | `.dcm`/`.dicom` test in 12 places | fixed | a141784 | One rule: PictureRenderer.IsDicom calls the new public FodDetector.IsDicomPath (FodPicture's rule), so the app and the detector always agree; the existing FodDetector API is unchanged. |

## Code quality (section 5)

| Topic | Status | Commit | Notes |
|---|---|---|---|
| Dead code | fixed | 85f0531 | See L6. |
| Unused packages | fixed | 85f0531 | fo-dicom.Codecs now registered (R4-L3); Cryptography.Xml pinned to a patched version (M17). IconPacks.Material is used (RotateLeft/RotateRight icons in the editor), so it stays. |
| `async void` / no global handler | fixed | 85f0531 | Global handlers (M15); every async void (Window_Closing, ExportSingleImage, GenerateCombinedReport, UpdateImageDisplay via ThumbnailLoader which never throws) catches and logs. |
| Swallowed exceptions | fixed | 85f0531 | Thumbnail, placeholder, cursor and export failures go to the app log; save failures are listed to the user (4d2a0c1). |
| Console / Debug output | fixed | 85f0531 | No Console/Debug output left in the app; everything goes to AppLog. |
| Disposal | fixed | 85f0531 | See L4, R4-L5, R4-H4. |
| `FodDetector` lock can't be cancelled while waiting | fixed | c970ff7 | The gate is a SemaphoreSlim and waits with the caller's token. |
| Warm-up failure not shown | fixed | c970ff7 | A failed warm-up shows on the Detect button ("Detect FOD (unavailable)") with the reason in its tooltip (R4-L1). |
| Magic numbers | fixed | 85f0531 | Editor pointer thresholds named in EditorInteraction; thumbnail width, editor photo cap and disk threshold are named constants; detector values are in fod_deploy.json. |
| Naming and hygiene (CS0105, CS1998, CS0618, size of the editor view model) | fixed | a141784 | CS0105 and CS1998 gone (85f0531/8302464); obsolete SKMatrix.PostConcat(ref) replaced; the editor view model split into ImageEditorViewModel.cs (state, load, save), .Interaction.cs, .Detection.cs and .Export.cs. Comments are not translated. |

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
16. **Data folder:** `%ProgramData%\MyUserApp` by default (shared by all Windows accounts on the station), overridable by `data_root.txt` next to the program. Existing data is **copied** there automatically on the first start; the old files are left in place (nothing deleted).
17. **Passwords:** hashed automatically on the first start; existing logins keep working. `admin`/`123`, new accounts and passwords reset by the admin must be changed at the next login. Minimum length 4, not the user name, not 123/000 (kept low for the offline station). Plain-text copies in `users.json.bak` and `backup\` are overwritten with the hashed file. `users.json` removed from the repository.
18. **Assignments:** only the administrator changes Inspector/Verifier (Admin Panel → Report Assignments); the editor shows them read-only. The admin may set the same person for both (a warning is shown, not a block).
19. **Excel/PDF:** the Excel editing step stays when Excel is installed; without Excel the PDF is made directly. The shot location (F9) is not recorded by the app and is left for the inspector.
20. **Statuses:** new pictures start "לא נבדק" (not reviewed). Statuses already stored in reports are kept as they are (an old "שמיש" may have been the old default; it can't be told apart). Save reports how many are still not reviewed but never asks.
21. **Circles stored in a DICOM** are shown read-only in their own colour and are not copied into the report.
22. **Single instance:** one copy of the app per data folder on the computer; a second copy explains and exits.
23. **Unhandled errors** are logged and shown, and the app keeps running so the user can save (instead of closing).
24. **Low disk space** (under 5 GB) warns at start-up and on Submit; nothing is blocked.
25. **EXIF orientation:** photos are shown and exported upright. Circles that earlier versions saved on sideways photos are moved to the same spot automatically, once per report (a picture whose file is missing at that moment can't be moved, because the orientation is read from the file).
26. **DICOM is never scaled** for the editor (the detail is what is inspected); grey X-rays are held as 8-bit instead. Only photos over 6000 px are scaled, and only on screen.
27. **Deleting a report** in the Hub is restorable (Admin Panel → Deleted Reports); only "Delete permanently" there removes it, sending its folders to the Recycle Bin. Everyone who could delete before still can.
28. **Deleting a user** disables the account instead; past reports keep the real name. Open work is reassigned by the admin in Report Assignments (not automatically to "[Deleted User]"). Reports already rewritten by earlier versions stay as they are.
29. **Status changes** are recorded (who, when) but both roles can still make them; no role restriction was added.
30. **Audit log** is added; a signed/locked report state is **not** added (it would block edits; a product decision for the users).
31. **User names:** letters (any script), digits, spaces and . _ - (max 40), normalised; existing names are not changed.
32. **R3-L2** (trailing colons in the Hebrew PDF labels) was "Not re-tested" in round 4 and is outside the brief; not changed. It needs a look at a real PDF with a Hebrew reader.

## Final test run (app code as at 0ada25b; tests added later, including ResidualTests; Release build, 0 errors, 409 warnings)

| Suite | DirectML (GPU) | Forced CPU (`FOD_PROVIDER=cpu`) |
|---|---|---|
| MyUserApp.Tests | 178 / 178 | 178 / 178 |
| MyUserApp.Fod.Tests (NDEX parity, DICOM round trip, API) | 72 / 72 (7 m 42 s) | 72 / 72 (9 m 27 s) |

Progress notes after each group are kept in this file (with commit ids) instead of being sent as messages.
