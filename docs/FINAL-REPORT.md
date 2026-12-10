# MyUserApp `fod-integration`: final report

Branch `fod-integration`, from `master` at `07dc8fe` to `0f8590d`, plus the latest commit, which adds the H1/H2/R2-L9 tests and updates this report. Written on 2026-12-10 for work that continues offline at the station: everything needed is in this file, nothing links outside it.

Contents: 1. Summary · 2. Open questions for the user · 3. What was fixed and how · 4. Manual checks on the station · 5. Appendix.

## 1. Summary

### 1.1 What the branch contains

**FOD detection inside the app.** The editor's **Detect FOD** button runs NDEX's FOD detector on the DICOM picture on screen and draws what it finds as red AI circles. There is no Python on the station.

- **Models:** NDEX's two U-Nets (`hp_all`, `hps1_all`), exported to ONNX and averaged, threshold 0.175, alarms closer than 6 mm merged. The settings are in `fod_deploy.json`.
- **Runtime:** ONNX Runtime, fp32. It runs on the GPU through DirectML (any DirectX 12 GPU; the one with the most video memory by default). If DirectML can't start or fails, it falls back to the CPU and says so.
- **Start-up:** the models are loaded and the GPU shaders compiled in the background, so the first click is not slow.
- **Public API** (`MyUserApp.Fod`): `FodDetector.Detect(DicomFile | path, CancellationToken)`, which returns `FodDetection`. That is still a list of `FodCircle(X, Y, R, Score)`, plus Warnings, Device, ProviderNote and Seconds. Also `WarmUpInBackground()`, `Device`, `Problem` and `IsDicomPath`. Everything else is internal.
- **Saving circles into DICOM:** on Save and export, each DICOM picture is written as `.dcm` with every circle in the Carestream annotation tag (0033,1070), in the same layout as the original FOD files. Inspector circles are green, verifier yellow, AI red. Circles already in the file are kept byte for byte.
- **Editing AI circles:** they can be selected, moved, resized and deleted like hand-drawn ones, with undo. An adjusted AI circle is drawn dashed and records who adjusted it (R4-M2).
- **Robustness:** warnings and the CPU note are shown and saved, there is progress with Cancel, the model checksums and settings are checked, pictures that are too small are refused, and compressed DICOM is supported.

**QA round 4 fixes.** Every issue that round 4 marked Still present, Worse, Changed or Partly fixed, the 18 new round-4 issues, the design gaps, the duplicate code (section 4 of the QA report) and the code-quality findings (section 5).

### 1.2 Commits

`07dc8fe..0f8590d`: **28 commits** (9 for the integration, 18 for QA round 4 including the FIXES.md bookkeeping commits, 1 for this report), plus the latest commit, which adds the H1/H2/R2-L9 tests. Nothing has been pushed. The full list is in appendix 5.3.

### 1.3 Final counts (QA round 4)

| Status | Count | Items |
|---|---|---|
| Fixed | 103 | every other issue (section 3) |
| Partly fixed | 2 | R4-M8 (GPU memory not measured on the station), L10 (nullable warnings) |
| Not changed | 1 | R3-L2 (Hebrew PDF colons; not re-tested in round 4) |
| Left as is | 1 | D8 (option loading; rated minor) |
| Fixed before this round (confirmed by QA) | 5 | C1, C3, M4, M6, L2 |

### 1.4 Tests

Final run on the final code, Release build, 0 errors, 409 warnings. The app code has not changed since `0ada25b`; the later commits add the report and tests only (the last one adds `ResidualTests` for H1, H2 and R2-L9).

| Suite | DirectML (GPU) | Forced CPU (`FOD_PROVIDER=cpu`) |
|---|---|---|
| MyUserApp.Tests (app: editor, exports, data files, security, design gaps) | 178 / 178 | 178 / 178 |
| MyUserApp.Fod.Tests (detector units, NDEX parity, DICOM round trip, end to end) | 72 / 72 (7 min 42 s) | 72 / 72 (9 min 27 s) |

The round-4 sandbox tests were copied and adapted into these suites (the QA folder itself was not changed).

### 1.5 Parity with NDEX and timing

- **Parity (CPU, 4 FOD pictures):** at threshold 0.175 the alarms are identical to NDEX's `predict_fod.py` (0 px apart, score difference 0.000). The largest heat-map difference is 1.2e-5. The parity test checks the same network input, the same averaged heat map and the same alarms (peaks within 2 px, scores within 1e-3) at 0.175 and at 0.05. It passes on both providers.
- **Real FOD:** on `7L.dcm` both inspector circles are among the alarms (nearest alarm 4 px and 11 px away), with 23–33 alarms per picture.
- **DICOM round trip:** every element and the pixel data are unchanged, the existing inspector circles are kept, and NDEX's own reader (`fod/annotations.py`) finds the new circles at the same place.

| Where | Time per picture |
|---|---|
| DirectML, RTX 4070 (development PC), warmed up | about 2.3–4 s |
| C# on the CPU (Ryzen 5 3600, 6 cores) | about 86–108 s |
| NDEX PyTorch on the same CPU, for comparison | about 155 s |
| Station (RTX A5000) | **not measured yet**: manual check 12 |

## 2. Open questions for the user

Each item gives the **default** taken (always the safest option that keeps the user's data and workflow), **what the user sees**, and the **alternatives** with what changing it would take. Any of them can be overruled. Q1–Q32 are the product decisions listed in `docs/FIXES.md`. Q33 onwards are the other open questions.

### Q1. Delete image (C2)

- **Default:** The picture always leaves the report. Only the app's own copy (inside `ReportImages`) goes to the Recycle Bin, and only when the report is saved. Any other file stays on disk. **Why:** Report Entry used to point at the user's original files, so deleting them permanently lost originals.
- **What the user sees:** No extra confirmation. The status line says "original file left in place: <path>" when it keeps a file.
- **Alternatives:** Delete the original too (dangerous), or ask every time (one more dialog). Either is a small change in `ImageEditorViewModel.RemoveImageFile`.

### Q2. Delete image no longer saves (R2-M3)

- **Default:** Delete Image is an unsaved change like any other. **Why:** It used to save every other pending edit silently.
- **What the user sees:** The report is saved only by Save, Save and Finish, or "Yes" when closing.
- **Alternatives:** Save immediately on delete (the old behaviour): one call after the removal.

### Q3. Rotation is a view setting (L3)

- **Default:** Rotation is not saved and is not an unsaved change. **Why:** It was never saved, but it marked the report dirty.
- **What the user sees:** Each picture opens unrotated.
- **Alternatives:** Save the rotation per picture: a field in the report plus applying it on export (moderate change).

### Q4. Report name format (M7)

- **Default:** "Type * Tail (Side)" everywhere (Report Entry's format). **Why:** The editor rewrote names in a different format.
- **What the user sees:** Names stay stable when the report is edited.
- **Alternatives:** Another format: one place, `InspectionReportModel.BuildProjectName`. Existing names are not renamed automatically.

### Q5. Damaged data files are never overwritten (R3-C1, H5)

- **Default:** Load the `.bak`, keep the damaged file as `.corrupt-<time>`, and tell the user. Default options are used in memory but not written over a damaged file. **Why:** Overwriting would destroy what is left to recover.
- **What the user sees:** A message at start-up. The work goes on with the backup.
- **Alternatives:** Stop the app instead (safer for audits, but blocks work), or rebuild silently (hides problems).

### Q6. Export folders (R2-H1, R2-H2)

- **Default:** One folder per report, "<project name> [first 8 characters of the report ID]". The app deletes only files listed in its manifest. **Why:** Reports with the same name shared one folder and deleted each other's exports.
- **What the user sees:** Folder names carry an ID suffix. Earlier exports stay in their old folders.
- **Alternatives:** Name only (collisions come back), or the full ID (longer names). A one-line change in `ReportExporter.ReportFolder`.

### Q7. Name collisions within one export (R4-L4)

- **Default:** Keep the extension in the name: `L7_dcm.jpg`, `L7_jpg.jpg`. **Why:** Two pictures named L7 overwrote each other.
- **What the user sees:** Only colliding pictures get the suffix.
- **Alternatives:** Numbered suffixes (`L7_2.jpg`). Small change in `ReportExporter`.

### Q8. Adjusted AI circles (R4-M2, option 1)

- **Default:** The circle stays AI and red, is drawn dashed, and records `AdjustedBy` and the detector's original position. Both are also written to the DICOM (`AdjustedBy` attribute). **Why:** This keeps the detector's original result while showing the human correction. Unchanged circles keep the vendor's exact bytes.
- **What the user sees:** Dashed red circles after a move or resize. Their tooltip says who adjusted them.
- **Alternatives:** Option 2: the circle becomes the inspector's (green) and the AI original is dropped. That means a change of author on edit plus a different colour in the DICOM. The audit trail of the AI result would be lost.

### Q9. Detect again (R4-M1)

- **Default:** Keep the AI circles the inspector adjusted, replace the untouched ones, and don't re-add an alarm inside a kept circle. **Why:** Detect again used to throw away the inspector's corrections.
- **What the user sees:** The result line says how many circles were kept.
- **Alternatives:** Replace everything (old behaviour), or ask each time. Small change in `ReplaceAiAnnotationsCommand`.

### Q10. Detection while closing (R4-M4)

- **Default:** Finish or close during a detection asks once: "Stop it and close?". No keeps the editor open with the run going. **Why:** The result used to be dropped silently.
- **What the user sees:** One question, only while a detection is running.
- **Alternatives:** Always cancel without asking, or block closing. Small change in `CanCloseAsync`.

### Q11. Detector warnings saved with the report (R4-H2)

- **Default:** Warnings and the CPU note are kept per picture (`AiNotesByImage`) and shown again when the report is opened. **Why:** A reviewer must see that a part was not validated or that a 12-bit picture was converted.
- **What the user sees:** Amber notes under the result line, also for a later reviewer.
- **Alternatives:** Show only, don't save: remove the field (old reports keep it).

### Q12. Pictures under 384 px a side (R4-M9)

- **Default:** Refused by the detector with a plain message. **Why:** The network needs half a tile, and such inputs made DirectML fail and moved the session to the CPU.
- **What the user sees:** "Too small for FOD detection". Manual inspection works.
- **Alternatives:** Pad small pictures instead: changes the detector input, so it would need a parity check against NDEX.

### Q13. Unvalidated settings or model files (R4-M7, R4-L1)

- **Default:** The detector refuses to start when a model's SHA-256 differs from `fod_deploy.json`, or when a setting is out of range. **Why:** A wrong model gives plausible-looking but wrong alarms.
- **What the user sees:** "Detect FOD (unavailable)" with the reason as tooltip. It retries on click. Manual inspection is not affected.
- **Alternatives:** Warn but run anyway: one flag in `FodSettings.Validate`. Not recommended.

### Q14. Public detector API (R4-H2)

- **Default:** `Detect` returns `FodDetection`, which is still an `IReadOnlyList<FodCircle>`, so existing callers compile unchanged. Setup faults are `FodSetupException`, pictures that are too small `FodInputException`. **Why:** The warnings had to reach the caller without breaking the API.
- **What the user sees:** None directly.
- **Alternatives:** A separate `DetectWithInfo` method, keeping `Detect` returning a plain list. Small API change.

### Q15. Tests never touch the real Recycle Bin

- **Default:** Tests replace the Recycle Bin with a fake (`RecycleBin.Override`). **Why:** Running the suite must not fill the Recycle Bin or delete real files.
- **What the user sees:** None. The real Recycle Bin is checked by hand (manual check 1).
- **Alternatives:** None needed.

### Q16. Data folder (M14)

- **Default:** `%ProgramData%\MyUserApp`, shared by all Windows accounts, overridable by `data_root.txt` next to the program or the `MYUSERAPP_DATA_ROOT` variable. Existing data is copied there on the first start; nothing is deleted. **Why:** The data used to depend on the folder the app was started from, and could be lost or split.
- **What the user sees:** One message on the first start after the update. The old files stay where they were.
- **Alternatives:** A per-user folder (`%LOCALAPPDATA%`), which is not shared between accounts, or a network share (would need locking; see Q22). Changing it is a one-line default in `AppPaths`, or simply a `data_root.txt`.

### Q17. Passwords (H8)

- **Default:** PBKDF2-SHA256 hashes, migrated automatically on the first start; existing logins keep working. admin/123, new accounts and reset passwords must be changed at the next login. Minimum 4 characters, not the user name, not 123/000. **Why:** Plain-text passwords were stored and shown.
- **What the user sees:** A password-change dialog at the first login for those accounts.
- **Alternatives:** Stricter rules (length, complexity): one function, `PasswordHasher.Problem`. The low minimum was kept for the offline station.

### Q18. Assignments (R2-H3)

- **Default:** Only the administrator changes Inspector/Verifier (Admin Panel, Report Assignments). The admin may give both roles to one person: a warning is shown, it is not blocked. **Why:** Any assignee could make themselves both inspector and verifier.
- **What the user sees:** The editor shows the assignees read-only.
- **Alternatives:** Block same-person assignments: one check in the admin panel.

### Q19. Excel/PDF (M13)

- **Default:** With Excel installed, the workbook opens for editing first (as before). Without Excel, the PDF is made directly from the filled template. The shot location (F9) is left for the inspector. **Why:** This keeps the existing editing step and adds a path for stations without Excel.
- **What the user sees:** Two paths, depending on whether Excel is installed.
- **Alternatives:** Always go straight to PDF (no editing step), or record the location in the app (a new report field).

### Q20. Picture statuses (M5)

- **Default:** New pictures start as לא נבדק (not reviewed). Stored statuses are kept as they are. Save reports how many are still not reviewed and never asks. **Why:** "Serviceable" by default could pass a picture nobody looked at.
- **What the user sees:** Old reports may still show an old default "שמיש": it can't be told apart from a real decision.
- **Alternatives:** Block saving or finishing while pictures are not reviewed (a workflow block, not added), or reset old statuses (would lose real decisions).

### Q21. Circles stored in a DICOM (R4-M6)

- **Default:** Shown read-only in their own colour, not copied into the report. **Why:** They are someone else's record (for example the original inspector circles).
- **What the user sees:** Extra circles that can't be selected.
- **Alternatives:** Import them as editable report circles: a conversion step that needs an owner and a colour decision.

### Q22. Single instance (M16)

- **Default:** One copy of the app per data folder on the computer, across Windows accounts. A second copy explains and exits. **Why:** Two copies overwrote each other's saves.
- **What the user sees:** A message if the app is started twice.
- **Alternatives:** Allow several copies with file locking and merge: a large change.

### Q23. Unhandled errors (M15)

- **Default:** Logged and shown. The app keeps running so the user can save. **Why:** Closing on an error would lose unsaved work.
- **What the user sees:** A message naming the log file.
- **Alternatives:** Close after the message: one line in `App.xaml.cs`.

### Q24. Low disk space (R3-M2)

- **Default:** Warn under 5 GB free at start-up and on Submit. Nothing is blocked. **Why:** A DICOM is about 30 MB, and the copies and exports multiply that.
- **What the user sees:** A warning box when space is low.
- **Alternatives:** Block Submit below a threshold, or change the threshold: `DiskSpace.WarnBelowBytes`.

### Q25. EXIF orientation (R2-M7)

- **Default:** Photos are shown and exported upright. Circles that earlier versions saved on sideways photos are moved to the same spot automatically, once per report. **Why:** Circles were drawn on a sideways picture.
- **What the user sees:** Photos look right. A picture whose file is missing at migration time can't be moved (the orientation comes from the file).
- **Alternatives:** Leave old circles where they are (they would sit on the wrong place).

### Q26. DICOM is never scaled for the editor (R2-M8)

- **Default:** Grey X-rays are held as 8-bit (15 MB instead of 61 MB) at full detail. Only photos over 6000 px are scaled, and only on screen. **Why:** The detail is what is inspected.
- **What the user sees:** None, except lower memory use.
- **Alternatives:** Scale X-rays too (less memory, less detail). Not recommended.

### Q27. Deleting a report (G-6)

- **Default:** Delete in the Hub hides the report and can be undone. Only "Delete permanently" in Admin Panel, Deleted Reports removes it and sends its folders to the Recycle Bin. Everyone who could delete before still can. **Why:** Any assignee could delete a whole report for good.
- **What the user sees:** A new Admin Panel tab, "Deleted Reports".
- **Alternatives:** Allow only the admin to delete (removes a workflow from assignees), or delete for good at once (old behaviour).

### Q28. Deleting a user (G-8)

- **Default:** Disable the account instead. Past reports keep the real name. The admin reassigns open work in Report Assignments. **Why:** Deleting rewrote past reports to "[Deleted User]", which loses history.
- **What the user sees:** The Delete button reads Disable/Enable. Disabled users can't log in and aren't offered for new work. Reports already rewritten by older versions stay as they are.
- **Alternatives:** Real deletion with reassignment (the old behaviour).

### Q29. Status changes (G-12)

- **Default:** Who changed each status, and when, is recorded, and both roles can still change statuses. **Why:** This gives a record without blocking a workflow.
- **What the user sees:** None visible beyond the record (stored in the report and the audit log).
- **Alternatives:** Restrict status changes to one role: a role check in the editor.

### Q30. Audit log, no signed/locked state (G-5)

- **Default:** An append-only audit log is added. A signed or locked report state is **not** added (see Q36). **Why:** Locking blocks edits: a product decision for the users.
- **What the user sees:** None visible. The log is in `<data folder>\audit\`.
- **Alternatives:** See Q36.

### Q31. User names (R2-L2)

- **Default:** Letters (any script), digits, spaces and . _ - (at most 40), normalised. Look-alikes are refused. Existing names are not changed. **Why:** Look-alike names could impersonate an account.
- **What the user sees:** A message when a new name is refused.
- **Alternatives:** Other rules: one function, `UserService.NameProblem`.

### Q32. R3-L2 (Hebrew PDF colons)

- **Default:** Not changed. **Why:** Round 4 did not re-test it, so it was outside the brief, and it needs a real PDF and a Hebrew reader to confirm.
- **What the user sees:** Possibly a trailing colon on the wrong side of Hebrew labels in the PDF.
- **Alternatives:** See Q39.

### Q33. Author after an inspector edits an AI circle

- **Default:** Same as Q8: it stays AI (red, dashed) with `AdjustedBy` and the original position. **Why:** This keeps both the detector's result and the correction.
- **What the user sees:** Dashed red circles.
- **Alternatives:** The inspector becomes the author (green). That needs a change of author on edit; the AI original would only survive if stored separately.

### Q34. Detect-again behaviour

- **Default:** Same as Q9: adjusted AI circles are kept, untouched ones replaced.
- **Alternatives:** Replace all, or ask.

### Q35. Selection area (R4-M3)

- **Default:** The grab area is the circle plus 5 screen pixels, the same in every direction. The resize band is centred on the line (at most a fraction of the radius). **Why:** The old area reached 23 % further above and below a circle, and a press there resized the circle.
- **What the user sees:** Circles are still easy to grab. A press just outside draws a new circle.
- **Alternatives:** A wider band: one constant, `EditorInteraction.GrabBandScreenPx`.

### Q36. Signed or locked reports (G-5, not added)

- **Default:** Not added. Reports stay editable by their assignees. The audit log records who changed what. **Why:** Locking a report blocks corrections, and who may unlock is a policy question.
- **What the user sees:** No change.
- **Alternatives:** A "Signed" state per role (inspector, then verifier) that makes the editor read-only, with admin unlock and an audit entry. A moderate change: a report field, editor read-only mode, Hub filter, and one admin action.

### Q37. R4-M8: GPU memory (partly fixed)

- **Default:** CPU sessions run without ONNX Runtime's memory arena, so memory is handed back after each run (results unchanged). Nothing changed on the GPU. **Why:** GPU memory needs the station's A5000 and driver to measure.
- **What the user sees:** None yet.
- **Alternatives:** If memory on the station is too high: release the GPU sessions after a period with no detection (they reload in a few seconds), or disable the DirectML arena too. Both are settings in `FodEngine`. See manual check 5.

### Q38. L10: nullable warnings (partly fixed)

- **Default:** The obsolete API, duplicate `using` and async-without-await warnings are fixed, and the certain nullable annotations added: 471 to 409 warnings. About 205 distinct nullable warnings remain in code written before nullable checking was turned on. **Why:** A scripted pass only moved the warnings around, and wrong annotations would mislead, so each place needs a person to look at it.
- **What the user sees:** None (build output only).
- **Alternatives:** A dedicated pass file by file (roughly a day), then `TreatWarningsAsErrors` for new code. Or turn nullable warnings off for the older files (hides real null bugs; not recommended).

### Q39. R3-L2: trailing colons in Hebrew PDF labels

- **Default:** Not changed. **Why:** Not re-tested in round 4. It needs a real PDF opened in a Hebrew reader.
- **What the user sees:** Possibly a misplaced colon in the PDF labels.
- **Alternatives:** If confirmed: fix the label text in the Excel template (no code), or add a right-to-left mark in `ExcelReportService.FillHeader`.

### Q40. D8: loading options into combo boxes

- **Default:** Left as is. **Why:** The report rates it minor ("leave or share"). Each screen fills its lists in a few one-line assignments.
- **What the user sees:** None.
- **Alternatives:** A shared helper: an hour, no visible change.

### Q41. Model hot-swap: what can change without code

The detector re-implements NDEX's `scripts/predict_fod.py` in C#: the preprocessing, tiles, flips, model average, peaks and merge are code; the networks and numbers come from `Models/Fod/`.

**Can change without code** (re-export with `tools/export_onnx.py`, which rewrites `fod_deploy.json` with the new checksums, then copy the `Models/Fod` folder to the station):

- new weights of the same network (`train_cnn4.py`, any recipe or seed) or more or fewer models in the average;
- `thr`, `merge_mm`, `display_radius_factor`, `validated_parts` (the threshold trade-offs are listed in the file's `_comment`);
- `execution_provider`, `gpu_adapter`, `cpu_threads`, `tta`, `tta_batched`.

**Needs a C# change** (in `MyUserApp.Fod/FodPreprocessing.cs`, `FodEngine.cs` or `FodPeaks.cs`, then a parity run against NDEX):

- any change to the input: resolution (half size), `-log1p`, the sigma-60/12 high-pass channels and their scales (0.5, 0.3), the clip at ±4, the number of input channels;
- tile size or overlap (768 / 96), the flip set, how models are averaged, peak finding (12 px NMS) or the radius rule;
- per-part models or thresholds: `fod_deploy.json` has a `parts` entry, but the C# engine uses it only to mark a part as validated; it does not switch models or thresholds per part;
- a 12-bit pixel conversion other than F-15I's.

**NDEX `train_cnn5.py` (`--arch r34`, ResNet-34 encoder, `--pretrained` ImageNet weights):** it keeps the same two input channels and preprocessing (the pretrained first layer is mapped to 2 channels), so the C# preprocessing would stay. Three things must change first:

1. `tools/export_onnx.py` imports the network from `train_cnn.py`, so it must load the r34 model (with `train_cnn5.load_model`).
2. `train_cnn5.predict_heatmap` pads tiles to multiples of 32 and the C# engine pads to 16. Full 768 px tiles are not affected, but pictures smaller than about 1536 px a side would differ, so the C# padding must follow.
3. NDEX's own `predict_fod.py` still uses `train_cnn.py`, so NDEX would first deploy r34 itself.

The parity test (`FOD_REFERENCE`) then confirms the switch. Rule of thumb: if NDEX's `predict_fod.py` changes, the C# engine must change too.

### Q42. Repository hygiene: about 62 MB of ONNX models in the repo

- **Default:** The two models (31 MB each) and `fod_deploy.json` are committed in `MyUserApp/Models/Fod/` and copied next to the exe on build, so a clone builds and runs offline with no extra step. **Why:** The station is offline, and a self-contained build avoids a missing-model error.
- **What the user sees:** None.
- **Alternatives:** (a) Git LFS: needs LFS on every machine and on the server. (b) Keep the models outside the repo (a release zip, or a shared folder named in a setting) and add a build or start-up check. (c) Keep them as they are. **Also to decide:** whether NDEX's trained models may live in the MyUserApp repository at all (ownership, and who may see the repository). An earlier push of this branch was held back for exactly that reason.

### Q43. GitHub write access

- **Default:** Nothing pushed. The branch exists only locally, in the worktree. **Why:** `7ilan` gets **403** on `ivriSmouha/MyUserApp`: no write access.
- **What the user sees:** None until it is pushed.
- **Alternatives:** (a) The repository owner adds `7ilan` as a collaborator with write access. (b) Fork, push the branch to the fork, and open a pull request. (c) Hand over a git bundle (`git bundle create fod-integration.bundle 07dc8fe..fod-integration`) for the owner to pull. With (a) or (b), decide Q42 first, because the push includes the models.

## 3. What was fixed and how

Grouped by the commit that fixed each issue: first the go-live blocker groups in the order they were fixed, then the Medium and Low issues, the design gaps and the code clean-up. For each issue:

- **Before:** what the user experienced, from the QA report.
- **After:** what the user sees now.
- **How:** the fix in plain words.
- The **commit** and the **tests** that cover it.

Test names are `Class.Method` in `MyUserApp.Tests` or `MyUserApp.Fod.Tests`.

### Group 1: the user's original files are safe (C2) (`7c4c4c3`)

#### C2: Delete image deletes the user's original file

- **Before:** "Delete image" permanently deletes the user's original file.
- **After:** Delete image takes the picture out of the report. Only the app's own copy goes to the Recycle Bin, and only when the report is saved; a file anywhere else stays on disk, and the status line says so.
- **How:** Always removed from the report; only files inside the app's `ReportImages` go to the Recycle Bin; any other file stays, with the note "Removed from the report; original file left in place: <path>" in the editor's status line (no extra box).
- **Commit:** `7c4c4c3` · **Status:** fixed
- **Tests:** `DeleteImageTests.C2_DeleteImage_AddedFromOutside_DeletesOnlyTheAppsCopy_ToTheRecycleBin`, `DeleteImageTests.C2_DeleteImage_LegacyOrPlantedPath_OutsideTheReportFolder_IsRemovedFromTheReport_FileLeftInPlace`, `DeleteImageTests.C2_RemoveImageFile_MalformedOrMissingPath_DoesNothing`

### Group 2: data files that survive crashes and damage (`ce22530`)

#### R3-C1: A crash or full disk during save can make the database unreadable

- **Before:** A crash or full disk during a save can make the database unreadable.
- **After:** A crash, power cut or full disk during a save leaves the previous data file intact. A damaged file is replaced by its backup, and the user is told.
- **How:** One writer for users, reports and options (`Services/JsonStore.cs`): temp file in the same folder, flushed to disk, swapped in with `File.Replace` keeping `.bak`; a dated copy per day in `backup\` (14 kept); refused with a message when the disk has no room; retried when the file is locked for a moment. Loading moved out of the static constructors.
- **Commit:** `ce22530` · **Status:** fixed
- **Tests:** `DataFileTests.R3C1_Save_KeepsThePreviousFileAsBak_AndLeavesNoTempFile`, `DataFileTests.R3C1_ASaveThatDiedHalfway_LeavesTheGoodFile`, `DataFileTests.R3C1_DamagedFile_LoadsTheBackup_AndKeepsTheDamagedFile`, `DataFileTests.R3C1_FirstSaveOfTheDay_KeepsADatedCopy`, `DataFileTests.R3C1_FileLockedForAMoment_SaveWaitsAndSucceeds`, `DataFileTests.R3C1_FileLockedForLong_ClearMessage_OldDataIntact`, `DataFileTests` (no real kill/power-cut test in the suite: a half-written temp file next to the data file is simulated)`

#### H5: A corrupt or empty data file crashes the app; options silently reset

- **Before:** A corrupt or empty data file crashes the app; options silently reset.
- **After:** A damaged, empty, locked or read-only data file no longer crashes the app; the user gets a message and the file is not overwritten.
- **How:** Never crashes on a damaged, empty, wrong-shape, locked or read-only data file (ce22530); data files now live in the data folder (M14) and every swallowed error is logged (M15).
- **Commit:** `ce22530`, `f791a77` · **Status:** fixed
- **Tests:** `DataFileTests.H5_DamagedFile_NoBackup_NotFound_ProblemReported_FileKept`, `DataFileTests.H5_ReadOnlyFile_ClearMessage_NoCrash`, `DataFileTests.H5_CorruptUsersFile_NoCrash_AdminAvailable_UserTold_FileKept`, `DataFileTests.H5_UsersFileNull_StillHasAnAdmin`, `DataFileTests.H5_ReportsFileWrongShape_NoCrash_UserTold`, `DataFileTests.H5_CorruptOptionsFile_IsNotOverwrittenByTheDefaults`, `DataFileTests.H5_ReportsFileReadOnly_SaveFails_WithAMessage_NoCrash`

#### R2-M5: Partially valid JSON loads and crashes later

- **Before:** Partially valid JSON loads fine and crashes later.
- **After:** A partly damaged reports file loads with its problems repaired and listed, instead of crashing later while the user works.
- **How:** `ReportService.Normalize`: null records, lists and dictionaries repaired, missing names rebuilt, repairs listed to the user. Users checked in `UserService.Reload`.
- **Commit:** `ce22530` · **Status:** fixed
- **Tests:** `DataFileTests.R2M5_UsersFile_DeletedUserAsAdmin_AndNamelessEntry_AreRepaired`, `DataFileTests.R2M5_R2M6_PartlyValidReports_AreRepaired_DuplicateIdsSeparated`

#### R2-M6: Two reports with the same ReportId

- **Before:** Two reports with the same ReportId: saving one overwrites the other.
- **After:** Two reports that share an ID are both kept (one gets a new ID, the user is told); saving one never overwrites the other.
- **How:** Duplicate ReportIds get new IDs at load (user told); `UpdateReport` finds the report by reference first; `AddReport` never adds a second report with the same ID.
- **Commit:** `ce22530` · **Status:** fixed
- **Tests:** `DataFileTests (class)`

#### R2-L9: Default Test Date uses the culture's calendar

- **Before:** The default Test Date uses the culture's calendar.
- **After:** The default Test Date is a Gregorian yyyy-MM-dd date in every Windows language.
- **How:** Default Test Date written with the invariant (Gregorian) calendar, ISO yyyy-MM-dd.
- **Commit:** `ce22530` · **Status:** fixed
- **Tests:** `ResidualTests.R2L9_DefaultTestDate_IsGregorianIso_InEveryCulture`

#### D5: Add/Remove per option list

- **Before:** The same Add/Remove method was written once per option list.
- **After:** No visible change: every option list behaves the same way.
- **How:** One AddOption/RemoveOption for every option list.
- **Commit:** `ce22530` · **Status:** fixed
- **Tests:** `LowTests.L5_AdminOptions_BlankOrDuplicateValues_AreNotAdded`, `CodeQualityTests.R2L7_TooLongOption_IsRefusedWhenAdded`

### Group 3: the editor works on a copy (discard and unsaved changes) (`fb155af`)

#### R4-H1: "No, don't save" keeps moved and resized circles

- **Before:** "No, don't save" keeps moved and resized circles.
- **After:** "No, don't save" really discards moved and resized circles: the report goes back to its last saved state.
- **How:** The editor works on a deep copy of the report (circles, adjustments, image list, metadata) and copies it back only on Save; "No" reloads the last saved state.
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `EditorStateTests.R4H1_NoDontSave_AfterMovingACircle_LeavesTheReportUnchanged`, `EditorStateTests.R4H1_SaveThenResizeThenNoDontSave_KeepsTheSavedGeometry`, `EditorStateTests.R4H1_SaveFails_EditorStaysUnsaved_ReportUnchanged`

#### H3: "No, don't save" doesn't discard (brightness, added images)

- **Before:** "No, don't save" doesn't discard: edits leak into saved data.
- **After:** "No, don't save" also discards brightness/contrast changes and images added in this session.
- **How:** Same fix as R4-H1: brightness/contrast of saved adjustments and images added with Add Images no longer leak; an unsaved Add Images copy goes to the Recycle Bin on "No".
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `EditorStateTests.H3_Brightness_OnAnImageWithSavedAdjustments_NoDontSave_DoesNotLeak`, `EditorStateTests.H3_MetadataAndAddedImages_NoDontSave_DoNotLeak_CopyRecycled`

#### H6: Undo clears the "unsaved changes" flag

- **Before:** Undo clears the "unsaved changes" flag.
- **After:** The "unsaved changes" mark is right after undo and redo: undoing back to the saved state is clean, undoing one of several changes is still unsaved.
- **How:** "Unsaved changes" is computed by comparing the editor's content with the last save, after every change, undo and redo: undoing back to the saved state is clean, undoing one of several changes stays dirty.
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `EditorStateTests.H6_Undo_DoesNotClearDirty_WhenOtherUnsavedChangesExist`, `EditorStateTests.H6_MoveThenUndo_IsClean_RedoIsDirty`

#### M10: Closing with unsaved changes asks twice

- **Before:** Closing the window with unsaved changes asks twice.
- **After:** Closing with unsaved changes asks once.
- **How:** After "No" the editor is back to the saved state, so it is not dirty and a second close doesn't ask.
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `EditorStateTests.M10_AfterNoDontSave_ClosingAgainDoesNotAskAgain`

#### M3: UI selection state saved and changes export colours

- **Before:** The UI selection state is saved to JSON and changes the exported colours.
- **After:** Exports draw every circle in its author's colour, also the one that happened to be selected.
- **How:** Selection not saved; exports draw circles in the author's colour (the selected one too).
- **Commit:** `fb155af`, `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.M3_ExportedColour_IsTheAuthorColour_EvenWhenSelected`, `M3_ExportedColour_IsTheAuthorColour_EvenWhenSelected`

#### M7: Editor rewrites the project name in another format

- **Before:** Editing metadata in the editor rewrites the project name in another format.
- **After:** Editing the type, tail or side in the editor keeps the report name in the same format as Report Entry ("Type * Tail (Side)").
- **How:** One name format, `InspectionReportModel.BuildProjectName` ("Type * Tail (Side)", Report Entry's), used by the editor too.
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `MediumTests.M9_TwoPicturesWithTheSameName_BothKept (name format)`

#### R2-M2: Delete Image during an export crashes the export

- **Before:** Delete Image while an export is running crashes the export.
- **After:** Delete Image while an export is running no longer crashes the export.
- **How:** Save exports from its own snapshot (new objects), so Delete Image during an export can't change it; a second Save while one runs is ignored.
- **Commit:** `fb155af`, `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R2M2_DeleteImageDuringSave_DoesNotCrash`, `R2M2_DeleteImageDuringSave_DoesNotCrash`

#### R2-M3: Delete Image silently saves every other pending edit

- **Before:** Delete Image silently saves every other pending edit.
- **After:** Delete Image no longer saves the report's other pending edits behind the user's back; "No, don't save" brings the image back.
- **How:** Delete Image no longer saves the report: it removes the image from the working copy (unsaved change); the app's copy goes to the Recycle Bin when the report is saved; "No" brings the image back.
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `EditorStateTests.R2M3_DeleteImage_DoesNotSaveOtherPendingEdits_AndNoBringsItBack`, `DeleteImageTests.C2_DeleteImage_AddedFromOutside_DeletesOnlyTheAppsCopy_ToTheRecycleBin`

#### L3: Rotation not saved but marks dirty

- **Before:** Rotation isn't saved but marks the report dirty.
- **After:** Rotating a picture is not an unsaved change (rotation is a view setting).
- **How:** Rotation is a view setting: no longer an unsaved change (it is still not saved, as before).
- **Commit:** `fb155af` · **Status:** fixed
- **Tests:** `EditorStateTests.L3_Rotation_IsNotAnUnsavedChange`

### Group 4: one exporter (DICOM JPEGs, folders, names, messages) (`4d2a0c1`)

#### R4-H3: DICOM pictures left out of every JPG export

- **Before:** DICOM pictures are left out of every JPG export (Save, Export Selected, single export).
- **After:** DICOM pictures are exported as JPEG with their circles by Save, Export Selected and single export.
- **How:** One loader for every export (`PictureRenderer.Load`, the same fo-dicom → SKBitmap path as the editor), so DICOM pictures are exported as JPEG by Save, Export Selected and single export.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R4H3_SaveReport_WithDicomImage_ExportsAJpgToo`, `ExportTests.R4H3_ExportSelected_WithDicomImages_ExportsEveryImage`, `ExportTests.R4H3_SingleExport_DicomAsJpg_WritesTheFile`, `ExportTests` (on sample DICOMs)`

#### D2: Render + draw + write JPG block copied three times

- **Before:** The "render picture, draw circles, write JPG" block was copied three times (Save, Export Selected, single export), and the copies behaved differently with DICOM.
- **After:** No visible change: all exports draw pictures the same way.
- **How:** `PictureRenderer` (load, colour filter, compose + JPEG) and `ReportExporter` (names, per-picture export, report folder) replace the three copies.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests (class)`

#### R4-L4: Export file names collide; writer doesn't truncate

- **Before:** Export file names can collide, and the writer doesn't truncate.
- **After:** Two pictures with the same name in one report get two export files (`L7_dcm.jpg`, `L7_jpg.jpg`); no file is overwritten or left with the tail of an older one.
- **How:** Unique names per export (`L7_dcm.jpg`/`L7_jpg.jpg` when two pictures share a name); every file written to a temp name and moved over the target (no tail of an older, longer file).
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R4L4_M8_JpegNames_AreUnique`, `ExportTests.R4L4_Writer_ReplacesTheWholeFile`

#### R2-H1: ProjectName used as a folder name unchecked (..)

- **Before:** ProjectName used as a folder name unchecked: . deletes the program folder.
- **After:** A report name such as `..` can no longer make the export touch folders outside the exports folder; export folders get a safe name with the report ID.
- **How:** Export folders are named `<safe name> [<first 8 of ReportId>]` (invalid characters, trailing dots, "."/".." removed; 60 characters max) and checked to be inside the exports folder; the app no longer deletes whole folders.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R2H1_ExportFolder_StaysInsideTheExportsFolder`, `ExportTests.R2H1_DotDotProjectName_SaveDeletesNothingOutsideItsFolder`

#### R2-H2: Reports share one export folder

- **Before:** Different reports share one export folder; saving one deletes the other's exports.
- **After:** Each report has its own export folder, so saving one report never deletes another report's exports; the user's own files in the folder are kept.
- **How:** One export folder per report (ReportId in the name). The app deletes only files it wrote (manifest); the user's own files in the folder are kept.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R2H2_TwoReportsForTheSameAircraftAndSide_KeepBothExports`, `ExportTests.R2H2_R3M1_ReSave_KeepsTheUsersOwnFiles_RemovesOnlyStaleExports`

#### R4-L2: Single export says "exported successfully" when it wrote nothing

- **Before:** Single-image export says "exported successfully" when it wrote nothing.
- **After:** Single-picture export says "exported" only when the file was written; otherwise it names the picture and the reason.
- **How:** Single export says success only when the file was written; otherwise it names the picture and the reason.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R4L2_SingleExport_UndecodableImage_DoesNotReportSuccess`

#### H7: One undecodable image makes Save crash

- **Before:** One undecodable image makes Save crash.
- **After:** One picture that can't be decoded no longer stops the save: the others are exported and the completion message lists the skipped one with the reason.
- **How:** An undecodable picture is skipped and listed with the reason in the one completion message; the others are exported.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.H7_Save_OneUndecodableImage_OthersExported_AndListed`

#### R3-M1: Crash or full disk during export leaves a partial export

- **Before:** A crash or full disk during export leaves a partial export after deleting the good one.
- **After:** A crash or full disk during export keeps the previous complete export; the new one replaces it only when it is complete.
- **How:** The report export is written into a new temp folder with a manifest, then swapped in; the previous export is kept until the new one is complete; if the folder is in use the files are replaced one by one, each atomically.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests (class)`

#### M8: Export overwrites same-name files, mislabels formats

- **Before:** Export overwrites files with the same name and mislabels formats.
- **After:** Same as R4-L4: every picture gets its own export file with the right format.
- **How:** Same as R4-L4.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests (class)`, `ExportTests`

#### R2-M1: Exported image held open crashes Save

- **Before:** An exported image held open by another program crashes Save.
- **After:** A JPEG held open by another program is listed in the completion message ("open in another program; the previous export of it is still there"); the rest is exported.
- **How:** A JPEG held open by another program is listed ("open in another program; the previous export of it is still there"), the rest is exported.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests.R2M1_R3M1_ExportFileHeldOpen_OthersUpdated_FailureListed_OldFileKept`

#### R2-L7: Misleading export error for long names

- **Before:** Misleading export error for long names.
- **After:** A too-long name gives "the file or folder name is too long" instead of a misleading message; options over 60 characters are refused when added.
- **How:** Also: option values longer than 60 characters are refused when they are added (with a message).
- **Commit:** `4d2a0c1`, `a141784` · **Status:** fixed
- **Tests:** `CodeQualityTests.R2L7_TooLongOption_IsRefusedWhenAdded`

#### L8: "Save complete" box asks a question

- **Before:** The "save complete" box asks a question after saving.
- **After:** The completion box says what was saved and exported where, and lists what was not; it no longer asks a question.
- **How:** The completion box says what was saved and exported where ("2 of 3 picture(s) exported ... Folder: ...") and lists what was not, with reasons.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests (class)`

#### D2: Render + circles + JPG, three times

- **Before:** The "render picture, draw circles, write JPG" block was copied three times (Save, Export Selected, single export), and the copies behaved differently with DICOM.
- **After:** No visible change: all exports draw pictures the same way.
- **How:** `PictureRenderer` (load, colour filter, compose + JPEG) and `ReportExporter` (names, per-picture export, report folder) replace the three copies.
- **Commit:** `4d2a0c1` · **Status:** fixed
- **Tests:** `ExportTests (class)`

### Group 5: the right picture on screen (load race) (`a2d829b`)

#### R4-H4 / H4: Switching pictures quickly shows the wrong picture

- **Before:** Switching pictures quickly shows the wrong picture under the circles (H4, worse with DICOM).
- **After:** Clicking quickly through pictures always shows the selected picture under its own circles; while a picture is loading the canvas is blank, never the previous picture.
- **How:** Load token + captured path: a stale load is dropped and its bitmap freed; the screen is blank (never the previous picture) while a picture decodes; the detector gets the selected picture's file. A picture that can't be shown is named in the status line (no box), its circles kept.
- **Commit:** `a2d829b` · **Status:** fixed
- **Tests:** `ImageLoadTests.R4H4_SwitchingImagesQuickly_ShowsTheSelectedPicture`, `ImageLoadTests.R4H4_DetectorIsHandedTheSelectedPicturesFile`

#### L4: Native handle churn, undisposed editors

- **Before:** Native handle churn and undisposed editors.
- **After:** No visible change: closed editors release their memory at once.
- **How:** Replaced editors disposed at once (a2d829b); one cached colour filter per editor, disposed with it; SessionOptions disposed (R4-L5).
- **Commit:** `a2d829b`, `85f0531` · **Status:** fixed
- **Tests:** code review (disposal); no automated test

### Group 6: FOD detection results kept, explained, cancellable and checked (`c970ff7`)

#### R4-H2: Detector warnings and the CPU-fallback note don't reach the inspector

- **Before:** Detector warnings and the "fell back to CPU" note no longer reach the inspector (regression in ba698da).
- **After:** Detector warnings (part not validated, 12-bit converted, unusual size) and the "GPU unavailable, now on the CPU" note are shown under the result line and saved with the report; a selected AI circle shows its score.
- **How:** `FodDetector.Detect` returns `FodDetection` (still an `IReadOnlyList<FodCircle>`) with Warnings, Device, ProviderNote, SwitchedToCpu, Seconds; `FodCircle.Score`. The editor shows warnings (⚠) under the result line, says once in plain words when the GPU is given up, keeps the notes with the report (`AiNotesByImage`) so a reviewer sees them, and shows a selected AI circle's score.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `DetectionTests.R4H2_Warnings_AreShown_AndKeptWithTheReport`, `RobustnessTests.R4H2_PublicResult_CarriesWarningsDeviceAndScores`

#### R4-M9: One odd picture moves the detector to the CPU for the session

- **Before:** One odd picture moves the detector to the CPU for the rest of the session.
- **After:** A tiny or odd picture gets a plain "too small for FOD detection" message and no longer moves the detector to the slow CPU for the rest of the session.
- **How:** Pictures under 384 px a side get `FodInputException` ("too small for FOD detection") before inference. A GPU failure is retried on separate CPU sessions; the GPU is given up only if the CPU succeeds, otherwise the GPU stays and the picture gets a plain message.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `RobustnessTests.R4M9_TinyPicture_IsRefusedPlainly_AndTheEngineKeepsItsDevice`, `R4M9_TinyPicture_*`

#### R4-M4: Long detection: no progress, no cancel, blocks every picture, result can be lost

- **Before:** A long detection has no progress or cancel, blocks every picture, and its result can be lost.
- **After:** A running detection shows progress (elapsed and estimated time) and has a Cancel button; other pictures can be viewed meanwhile, and a result that arrives on another picture can be undone there. Closing during a run asks once.
- **How:** Progress with elapsed time and estimate, a Cancel button (overlay and status area), the overlay only over the analysed picture, undo history per picture (a result that lands off screen is undoable there), Finish/close while running asks once (stop / keep working). The detector waits on a cancellable semaphore.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `DetectionTests.R4M4_UndoHistory_StaysWithItsPicture`, `DetectionTests.R4M4_SwitchingImageDuringDetect_ResultLandsOnTheAnalysedImage_UndoableThere_OverlayOnlyThere`, `DetectionTests.R4M4_Cancel_StopsTheRun_NothingChanges`, `DetectionTests.R4M4_FinishWhileDetecting_AsksOnce_NoKeepsWorking_YesStops`, `RobustnessTests.R4M4_Cancel_StopsADetection_AndTheNextOneWorks`

#### R4-M1: Detect again throws away adjusted AI circles

- **Before:** Detect again throws away AI circles the inspector already adjusted.
- **After:** Detect again keeps AI circles the inspector moved or resized and replaces only untouched ones; the result line says how many were kept.
- **How:** Detect again replaces only untouched AI circles; adjusted ones are kept and a new alarm inside a kept circle is not added again; the result line says how many were kept.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `DetectionTests.R4M1_DetectAgain_KeepsAiCirclesTheInspectorAdjusted_AndDoesNotDuplicateThem`, `R4M1_DetectAgain_*`

#### R4-M2: A moved AI circle keeps no record of the adjustment

- **Before:** A moved or resized AI circle stays "AI" with no record of the adjustment.
- **After:** A moved or resized AI circle stays red but is drawn dashed and records who adjusted it and where the detector had put it, also in the saved DICOM.
- **How:** Option 1: the circle stays AI/red, gets `AdjustedBy` (user) and `AiOriginal` (the detector's position), drawn dashed; undo removes the mark with the move. Saved in the report JSON and as an `AdjustedBy` attribute of EllipseAnnotation (non-Latin-1 names as character references); unchanged circles keep the vendor's exact bytes.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `DetectionTests.R4M2_MovedAiCircle_StaysAi_RecordsWhoAndTheOriginal_UndoTakesItBack`, `DetectionTests.R4M2_UnchangedCircles_KeepTheVendorBytes_AdjustedByRoundTrips_HebrewToo`, `DetectionTests.R4M2_AdjustedCircle_IsSavedInTheReport`

#### R4-M7: Wrong model file or bad settings: nonsense alarms, no warning

- **Before:** A wrong model file or bad settings give nonsense alarms with no warning.
- **After:** A wrong model file or invalid settings stop the detector with one plain sentence instead of producing nonsense alarms; manual inspection is not affected.
- **How:** `model_sha256` in fod_deploy.json (written by tools/export_onnx.py) checked at load; thr in (0,1), merge_mm, pixel_mm, display_radius_factor > 0, cpu_threads ≥ 0, execution_provider in auto/directml/cpu; anything else refuses to start with a plain sentence. Adapter mismatch was already a ProviderNote, now shown.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `RobustnessTests.R4M7_ShippedSettings_AreValid_AndTheModelsMatchTheirChecksums`, `RobustnessTests.R4M7_SettingsOutOfRange_AreRefused`, `RobustnessTests.R4M7_AnotherModelFile_IsRefusedByChecksum`

#### R4-M8: ~4 GB (GPU) / ~9 GB (CPU) process memory

- **Before:** The detector process holds about 4 GB of memory on the GPU and about 9 GB on the CPU.
- **After:** On the CPU, memory is handed back after each detection. GPU memory has not been measured on the station yet.
- **How:** CPU sessions run without the ONNX memory arena (memory is returned after each run; results unchanged, CPU parity tests pass). GPU memory and the effect on the station not measured here: manual check.
- **Commit:** `c970ff7` · **Status:** partly
- **Tests:** CPU parity tests run with the arena off; GPU memory is a manual check

#### R4-L1: Model and settings faults show raw technical messages

- **Before:** Model and settings faults show raw technical messages.
- **After:** Detector setup faults show one sentence in Hebrew and English (technical text goes to the log); the button reads "Detect FOD (unavailable)" with the reason as tooltip.
- **How:** Setup faults become `FodSetupException` with one sentence ("The FOD detector is not installed correctly (a model file is damaged...). Manual inspection is not affected. Contact support."), Hebrew + English in the box, technical text in the app log; the Detect button reads "Detect FOD (unavailable)" with the reason as tooltip, and still retries on click.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `RobustnessTests.R4L1_DamagedSettings_GiveOneSentence`, `RobustnessTests.R4L1_MissingModel_GivesOneSentence`

#### R4-L5: ONNX SessionOptions never disposed

- **Before:** ONNX SessionOptions are never disposed.
- **After:** No visible change (native handles are released).
- **How:** SessionOptions are disposed once the sessions are created (DirectML and CPU).
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `RobustnessTests (class)`

#### M18: Problems in the AI analysis flow

- **Before:** Problems in the AI analysis flow.
- **After:** The AI flow is complete: warnings kept and shown, adjusted circles kept, Cancel and per-picture undo.
- **How:** Remaining parts fixed: warnings kept and shown (R4-H2), adjusted circles kept (R4-M1), cancel/undo/overlay (R4-M4); MockAnnotationService deleted (85f0531).
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `DetectionTests.R4H2_*, R4M1_*, R4M4_*`

#### `FodDetector` lock can't be cancelled while waiting

- **Before:** A detection waiting for another one to finish could not be cancelled.
- **After:** Cancel works also while a detection is waiting for another to finish.
- **How:** The gate is a SemaphoreSlim and waits with the caller's token.
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `RobustnessTests.R4M4_Cancel_StopsADetection_AndTheNextOneWorks`

#### Warm-up failure not shown

- **Before:** If the detector failed to load at start-up, nothing said so until the first Detect failed with a technical error.
- **After:** A failed start-up shows on the button ("Detect FOD (unavailable)") with the reason as tooltip.
- **How:** A failed warm-up shows on the Detect button ("Detect FOD (unavailable)") with the reason in its tooltip (R4-L1).
- **Commit:** `c970ff7` · **Status:** fixed
- **Tests:** `RobustnessTests.R4L1_DamagedSettings_GiveOneSentence`, `RobustnessTests.R4L1_MissingModel_GivesOneSentence`

### Group 7: passwords, assignments and one data folder (`f791a77`)

#### H8: Plain-text passwords, built-in default accounts

- **Before:** Plain-text passwords shown in the UI, built-in default accounts.
- **After:** Passwords are no longer stored or shown in plain text. Existing logins keep working; admin/123 and reset accounts must choose a new password at the next login.
- **How:** Passwords stored as PBKDF2-SHA256 (120,000 iterations, salted). Existing users.json is migrated automatically on start (same logins keep working); plain-text copies in users.json.bak and backup\ are overwritten. admin/123 and new or reset accounts must choose a new password at the next login (ChangePasswordWindow). [Deleted User] can never log in. users.json removed from the repo.
- **Commit:** `f791a77` · **Status:** fixed
- **Tests:** `SecurityTests.H8_PlainPasswords_AreHashedAutomatically_AndNoPlainCopyIsLeft`, `SecurityTests.H8_DeletedUserPlaceholder_CannotLogIn`, `SecurityTests.H8_NewInstall_DefaultAdmin_MustChangeAtFirstLogin`, `SecurityTests.H8_Login_WithMustChange_AsksForANewPassword_ThenTheOldOneNoLongerWorks`, `SecurityTests.H8_Login_WithMustChange_Cancelled_StaysOnTheLoginScreen`, `SecurityTests.H8_AdminAddsUser_StoredAsHash_UserChoosesOwnPassword_AdminCanReset`, `SecurityTests.H8_PasswordHashes_AreSalted_AndMalformedHashesNeverMatch`

#### R2-H3: Any assignee can rewrite Inspector/Verifier

- **Before:** Any assignee can rewrite Inspector/Verifier in the editor and become both.
- **After:** Inspector and Verifier are shown read-only in the editor; only the administrator changes them (Admin Panel, Report Assignments).
- **How:** Inspector/Verifier are shown read-only in the editor; the administrator changes them in Admin Panel → Report Assignments (saved with an audit line in the app log).
- **Commit:** `f791a77` · **Status:** fixed
- **Tests:** `SecurityTests.R2H3_AdminChangesAssignments_InTheAdminPanel`

#### M14: Data location depends on the working directory / program folder

- **Before:** Data location depends on the working directory; photos and exports on the program folder.
- **After:** All data (users, reports, options, pictures, exports, logs) lives in one folder, `%ProgramData%\MyUserApp` by default, whatever folder the app is started from. Existing data was copied there automatically on the first start.
- **How:** One data folder: MYUSERAPP_DATA_ROOT, else data_root.txt next to the program, else %ProgramData%\MyUserApp (shared by all Windows users). On first start the old users/reports/options and ReportImages are copied there from the working directory or program folder (nothing deleted, runs once, user told). Unwritable folder → warning at start.
- **Commit:** `f791a77` · **Status:** fixed
- **Tests:** `DataLocationTests.M14_DefaultDataFolder_IsProgramData_NotTheWorkingDirectory`, `DataLocationTests.M14_DataRootFile_NamesTheFolder_RelativeToTheProgram`, `DataLocationTests.M14_Migration_CopiesJsonAndPhotos_LeavesTheOldFiles_RunsOnce`, `DataLocationTests.M14_Migration_NothingToMigrate_SaysNothing`

#### R3-H1: Photos stored by absolute path in the program folder

- **Before:** Photos stored by absolute path inside the program folder.
- **After:** Reports keep finding their photos after the data folder moves; a missing picture is listed when the report opens, and its circles and status stay.
- **How:** Photo paths inside the data folder are stored relative to it; old absolute ReportImages paths are remapped to the migrated copy. Missing pictures are listed when a report opens; their circles and status stay.
- **Commit:** `f791a77` · **Status:** fixed
- **Tests:** `DataLocationTests.R3H1_AppPhotos_AreStoredRelative_AndLoadAbsolute_OtherPathsUnchanged`, `DataLocationTests.R3H1_OldAbsolutePath_IntoAnotherInstallsReportImages_FindsTheMigratedCopy`

### Medium issues (`8302464`)

#### R4-M3: Hit area 23 % larger vertically; a press there resizes

- **Before:** The selection area reaches 23 % further above and below a circle, and a press there resizes it.
- **After:** The grab area is the same all round a circle (5 screen pixels outside the line); a press just outside a circle draws a new circle instead of resizing the old one.
- **How:** Grab area = circle + 5 screen pixels, measured in pixels (same all round); the resize band is centred on the line, so a press just outside draws a new circle and the rim is still easy to grab.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `EditorGeometryTests.R4M3_SelectionReach_IsTheSameAboveAndBesideTheCircle`, `EditorGeometryTests.R4M3_PressJustBelowACircle_DrawsANewCircle_NotResizeTheOldOne`, `EditorGeometryTests.R4M3_RimStillResizes_FromInsideAndJustOutsideTheLine_CentreMoves`

#### R4-M5: DICOM thumbnails rendered at full size on the UI thread

- **Before:** DICOM thumbnails are rendered at full size on the UI thread.
- **After:** Reports with many X-rays open and scroll smoothly: thumbnails appear as they are ready instead of freezing the window.
- **How:** ThumbnailLoader: thumbnails made off the UI thread, 256 px wide (DICOM rendered once and scaled down), cached by file time; Hub preview uses it too and drops stale loads.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R4M5_PhotoThumbnail_IsSmall_AndTheFileIsNotLocked`, `MediumTests.R4M5_DicomThumbnail_IsSmall_AndMadeOffTheUiThread`

#### R4-M6: Circles stored in a DICOM are invisible; re-saving duplicates them

- **Before:** Circles already stored in a DICOM are invisible in the editor, and re-saving duplicates them.
- **After:** Circles already stored in a DICOM (for example the original inspector circles) are visible in the editor, read-only in their own colour; re-saving no longer duplicates them.
- **How:** Circles stored in a DICOM are shown read-only in their own colour (never edited, saved into the report or exported twice). Saving skips circles the layer already has (±0.5 px); stored elements stay byte-for-byte.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `EditorGeometryTests.R4M6_EditorShowsTheCirclesStoredInTheDicom_ReadOnly`, `EditorGeometryTests.R4M6_SavingAnAlreadySavedDicom_DoesNotDuplicateTheCircles_StoredBytesKept`

#### R4-L3: Compressed DICOM can't be opened; codec package not registered

- **Before:** Compressed DICOM (JPEG-LS, JPEG 2000) can't be opened or detected; the codec package is referenced but not registered.
- **After:** Compressed DICOM files (JPEG-LS, JPEG 2000 lossless) open in the editor and can be detected.
- **How:** App.ConfigureDicom registers NativeTranscoderManager (fo-dicom.Codecs): compressed DICOM opens in the editor and the detector.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R4L3_CompressedDicom_CanBeWrittenAndOpened`

#### H1: Combined report groups by type

- **Before:** The combined L+R report groups by aircraft type and can merge two airframes.
- **After:** The combined L+R report uses the right pair of reports; when two reports of the same side match, the newest is used and the user is told which.
- **How:** Residual fixed: when two reports of the same side match, the newest is used and the user is told which.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `ResidualTests.H1_TwoReportsForOneSide_TheNewestIsUsed_AndTheUserIsTold`, `ResidualTests.H1_OneReportPerSide_NoNoteAboutDuplicates`, `MediumTests.M13_*`

#### H2: Combined report never works with default side names

- **Before:** The combined report never works with the default side names.
- **After:** The combined report works with old side names too (Left/Right, L/R and the Hebrew names).
- **How:** Residual fixed: the side is read as L/R, Left/Right or the Hebrew names (and from the report name when the field is empty).
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `ResidualTests.H2_SideField_IsReadInEveryKnownSpelling`, `ResidualTests.H2_EmptySideField_FallsBackToTheReportName_AndAFilledFieldWins`, `ResidualTests.H2_CombinedReport_WithOldOrHebrewSideNames_IsMade`, `ResidualTests.H2_FolderWithoutOneSide_SaysSo_AndMakesNothing`, `MediumTests.M13_*`

#### M15: No global exception handling and no logging

- **Before:** No global exception handling and no logging.
- **After:** An unexpected error is logged and shown with a message saying unsaved work is still open; the app keeps running so the user can save.
- **How:** App hooks DispatcherUnhandledException (logged, message says unsaved work is still open, app keeps running), TaskScheduler.UnobservedTaskException and AppDomain.UnhandledException; all go to the app log. async void handlers catch and log.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.M15_CrashMessage_SaysWorkIsStillOpen_AndWhereTheLogIs`

#### M17: Vulnerable / unused NuGet packages

- **Before:** Vulnerable and outdated NuGet packages; unused packages ship native DLLs.
- **After:** No visible change: the vulnerable package is replaced by a patched version.
- **How:** System.Security.Cryptography.Xml pinned to 10.0.16 (patched; FreeSpire.XLS pulls in 4.5.0). fo-dicom.Codecs is now used (R4-L3).
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests (class)`

#### M16: Concurrent use or locked files: last writer wins

- **Before:** Concurrent use or locked files: the last writer wins.
- **After:** A second copy of the app on the same data folder says the app is already open and exits, so two copies can't overwrite each other's saves.
- **How:** Single instance per data folder (named Global mutex, any Windows account): a second copy says the app is already open and exits. Saves stay atomic (R3-C1).
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.M16_SecondCopyOnTheSameDataFolder_IsRefused_OtherFoldersAreNot`

#### M13: Excel → PDF flow weak points, no PDF without Excel

- **Before:** Weak points in the Excel → PDF flow, no PDF without Excel.
- **After:** With Excel installed the workbook opens for editing as before; without Excel the PDF is made directly. The window stays responsive while the PDF is written.
- **How:** With Excel installed the workbook still opens for editing first; without Excel (or if it can't start) the PDF is made directly from the filled template. PDF written on a worker thread via a temp file; temp workbook deleted; async void caught and logged.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.M13_WithoutExcel_ThePdfIsMadeDirectly_TempFileRemoved`, `MediumTests.M13_WithExcel_TheWorkbookOpensForEditing_First`

#### M12: Excel status mapping duplicated; header fields never filled

- **Before:** Excel status mapping duplicated, inconsistent; header fields never filled.
- **After:** The Excel report fills every picture's cell consistently and fills the header (tail number, reason); pictures without a cell are listed.
- **How:** ExcelReportService: one 44-cell map (case ignored), header filled (tail number C9, reason I9; location F9 left for the inspector), pictures without a cell listed to the user. Editor copy deleted.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.M12_OneMap_CaseIgnored_HeaderFilled_UnmappedListed`

#### M1: Circle radius wrong on non-square images

- **Before:** The circle radius is wrong on non-square images.
- **After:** A drawn circle passes through the pointer in every direction, also on non-square pictures.
- **How:** Drawn radius measured in pixels (passes through the pointer in every direction), stored as a fraction of the width like resize.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `EditorGeometryTests.M1_DrawnCircle_PassesThroughThePointer_InEveryDirection`

#### M11: "Zoom out" makes large images bigger

- **Before:** "Zoom out" makes large images bigger.
- **After:** "Zoom out" never makes a picture bigger.
- **How:** Zoom-out limit = min(0.1, half the fit scale); zooming out never enlarges, zooming in never shrinks.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `EditorGeometryTests.M11_ZoomOut_NeverEnlarges_EvenWhenThePictureFitsBelow10Percent`

#### M2: Hit-testing uses mixed units

- **Before:** Hit-testing uses mixed units.
- **After:** Same as R4-M3: hit-testing measures in pixels, the same in every direction.
- **How:** See R4-M3.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `EditorGeometryTests.R4M3_*`

#### M5: New images default to "serviceable"

- **Before:** New and unreviewed images default to "serviceable".
- **After:** New pictures start as לא נבדק (not reviewed); the button marks שמיש / גו"ז. Save says how many are still not reviewed, without asking a question.
- **How:** New pictures start as לא נבדק (not reviewed); the button marks שמיש / גו"ז. Save says how many are still not reviewed (no question); Excel leaves their cell empty. Existing stored statuses are kept.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `EditorGeometryTests.M5_NewPicture_IsNotReviewed_ToggleMarksIt_ExcelLeavesItEmpty`, `EditorGeometryTests.M5_Save_SaysHowManyPicturesAreNotReviewed_WithoutAsking`

#### R2-M4: Image paths from the JSON opened unchecked (UNC)

- **Before:** Image paths from the JSON opened without checking (UNC).
- **After:** Picture paths in a report file that point to the network or a device are never opened; such pictures show as "can't be opened".
- **How:** AppPaths.IsSafeToOpen: network (\\server), device and '..' paths from a report file are never opened (loader, thumbnails, Hub preview, missing check); such pictures stay in the report as 'can't be opened'.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R2M4_NetworkAndUnusualPaths_AreNeverOpened`

#### R2-M9: [Deleted User] and admin offered as Inspector/Verifier

- **Before:** [Deleted User] and admin offered as Inspector/Verifier.
- **After:** Report Entry offers only real non-admin accounts as Inspector/Verifier.
- **How:** Report Entry offers only real non-admin accounts; the editor no longer offers assignees at all (R2-H3).
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R2M9_PlaceholderAndAdmins_AreNotOfferedAsAssignees`

#### R3-M2: Disk fills up with no warning

- **Before:** The disk fills up with no warning.
- **After:** The app warns at start-up and on Submit when less than 5 GB is free; nothing is blocked.
- **How:** Warning (not a block) below 5 GB free on the data folder's disk at start-up and on Submit.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R3M2_LowDiskSpace_Warns_ButDoesNotBlockSubmit`

#### M9: Report Entry drops images with the same name

- **Before:** Report Entry silently drops images with the same name.
- **After:** Report Entry keeps two pictures with the same name from different folders (`L7 (2).jpg`).
- **How:** Same-name pictures from different folders are both kept (L7 (2).jpg); the same file picked twice counts once; per report folder named by its ID.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.M9_TwoPicturesWithTheSameName_BothKept`

#### L1: Thumbnails decode at full resolution

- **Before:** Thumbnails decode at full resolution.
- **After:** Same as R4-M5: thumbnails are small and made off the UI thread.
- **How:** See R4-M5.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R4M5_*`

#### R2-L6: Two queued Submit commands create two reports

- **Before:** Two queued Submit commands create two reports.
- **After:** A double click on Submit creates one report.
- **How:** Submit ignores a second click while one runs.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R2L6_SecondSubmitWhileOneRuns_DoesNothing`

#### R3-L1: Failed submit leaves copied images

- **Before:** Failed submit leaves copied images behind.
- **After:** A report that can't be saved leaves no copied pictures behind.
- **How:** A report that can't be saved is not kept in memory and its copied pictures are removed.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R3L1_ReportCannotBeSaved_CopiedPicturesRemoved_ReportNotKept`

#### R2-L3: Every copy fails, report still created

- **Before:** Every copy fails, report still created.
- **After:** If no picture could be copied, no empty report is created; partial failures are listed.
- **How:** If no picture could be copied no empty report is created; partial failures are listed in one message.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.R2L3_NoPictureCouldBeCopied_NoEmptyReport_FolderRemoved`, `MediumTests.R2L3_SomePicturesFail_ReportCreated_WithOneListOfTheFailures`

#### D1: Excel cell map and Excel → PDF flow, twice

- **Before:** The Excel cell map and the Excel → PDF flow existed twice (Hub and editor) and had drifted apart.
- **After:** No visible change: one Excel cell map and one Excel/PDF flow.
- **How:** One copy in ExcelReportService; the editor's unbound copy removed.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** `MediumTests.M12_OneMap_CaseIgnored_HeaderFilled_UnmappedListed`, `MediumTests.M13_*`

#### D4: Two ImageItemModel classes

- **Before:** Two ImageItemModel classes in different namespaces; only one was used.
- **After:** No visible change.
- **How:** The unused Models/ImageItemModel.cs removed.
- **Commit:** `8302464` · **Status:** fixed
- **Tests:** build (removed code)

### Low issues and code quality (first batch) (`85f0531`)

#### R2-M7: EXIF orientation ignored

- **Before:** EXIF orientation is ignored.
- **After:** Photos taken sideways or upside down are shown and exported upright; circles saved on them by earlier versions are moved to the same spot automatically.
- **How:** Photos are decoded through SKCodec and turned upright by their EXIF orientation everywhere (editor, thumbnails, Hub preview, exports). Circles saved by earlier versions on sideways photos are moved to the same spot automatically when a report loads (once; PictureOrientation=1 marks it).
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `PictureTests.R2M7_SidewaysPhoto_IsShownAndExportedUpright`, `PictureTests.R2M7_EarlierCircles_MoveWithThePhoto_Once`, `PictureTests.R2M7_NewReports_AreMarkedUpright_SoTheirCirclesNeverMove`

#### R2-M8: Large photos: memory and UI-thread cost

- **Before:** Large photos: memory and UI-thread cost, no downscaling.
- **After:** Large photos and X-rays use much less memory (an X-ray 15 MB instead of 61 MB, full detail); very large photos are scaled on screen only.
- **How:** Grey DICOM held as 8-bit (15 MB instead of 61 MB, full detail, never scaled); photos over 6000 px are scaled for the editor only (exports use the full picture); the colour filter is made once per brightness/contrast change.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `PictureTests.R2M8_GreyDicom_IsHeldAt8Bits_FullSize`, `PictureTests.R2M8_HugePhoto_IsScaledForTheEditorOnly`

#### L5: Admin input validation

- **Before:** Admin input validation.
- **After:** Admin Add buttons stay disabled for blank input; options are trimmed and duplicates are found regardless of case.
- **How:** Options: trimmed, blank refused, duplicates found case-insensitively (ce22530). Admin panel: the Add buttons and Add User stay disabled for blank or whitespace input.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `LowTests.L5_AdminOptions_BlankOrDuplicateValues_AreNotAdded`

#### L9: Role checks case-sensitive

- **Before:** Role checks case-sensitive.
- **After:** Roles are recognised whatever the case or spacing of the user name.
- **How:** UserService.SameName (case and spaces ignored) used for every role check: editor, Hub roles, report list, login.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `LowTests.L9_UserNames_MatchIgnoringCaseAndSpaces_Everywhere`

#### R2-L1: Ghost selection after Undo destroys Redo

- **Before:** Ghost selection after Undo destroys Redo.
- **After:** Undo followed by Redo works even when a circle was selected.
- **How:** Undo/Redo drop a selection whose circle is gone; Delete ignores a ghost selection, so Redo survives.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `LowTests.R2L1_UndoOfASelectedCircle_ClearsTheSelection_RedoStillWorks`

#### R2-L4: Report creator opened as Inspector

- **Before:** Report creator opened as Inspector.
- **After:** After Submit the creator opens the report in the role the report gives them, or goes to the Hub with a message if they are not assigned.
- **How:** After Submit the creator opens the report in the role it gives them (inspector, verifier or both); a creator who is not assigned goes to the Hub with a message.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `LowTests.R2L4_Creator_OpensInTheRoleTheReportGivesThem`

#### L6: Dead and unfinished code

- **Before:** Dead and unfinished code.
- **After:** No visible change: unused code removed.
- **How:** Removed: ImageExportService, MockAnnotationService, 10 unused converters, DashboardViewModel, the editor's Excel copy and unused user list, Models/ImageItemModel (GetOrCreateReportImageFolder was already gone); stale Compile Remove entries dropped.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** build (removed code)

#### R2-L5: Hub "Next" past the end

- **Before:** Hub "Next" past the end.
- **After:** Next/Previous in the Hub preview stop at the ends of the list.
- **How:** Hub Next/Previous only move inside the list; the index is clamped before use.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `LowTests.R2L5_HubNext_NeverGoesPastTheLastPicture`

#### D3: Six unused converters

- **Before:** Six near-identical converters, none of them used.
- **After:** No visible change.
- **How:** All unused converters deleted (the six of D3 plus AuthorToBrush and three SelectedTo* converters).
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** build (removed code)

#### Dead code

- **Before:** Unused code shipped with the app (an export service writing debug JPEGs, an unbound Excel flow, six converters, a second ImageItemModel).
- **After:** No visible change.
- **How:** See L6.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** build (removed code)

#### Unused packages

- **Before:** fo-dicom.Codecs shipped but never switched on; a vulnerable System.Security.Cryptography.Xml reference.
- **After:** No visible change.
- **How:** fo-dicom.Codecs now registered (R4-L3); Cryptography.Xml pinned to a patched version (M17). IconPacks.Material is used (RotateLeft/RotateRight icons in the editor), so it stays.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** build (package references)

#### `async void` / no global handler

- **Before:** An exception escaping an async void handler (closing the window, single export, combined report, Hub preview) ended the whole app, unsaved work included.
- **After:** Such an error is logged and shown, and the app keeps running so the user can save (see M15).
- **How:** Global handlers (M15); every async void (Window_Closing, ExportSingleImage, GenerateCombinedReport, UpdateImageDisplay via ThumbnailLoader which never throws) catches and logs.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `MediumTests.M15_CrashMessage_SaysWorkIsStillOpen_AndWhereTheLogIs`

#### Swallowed exceptions

- **Before:** Failures (thumbnails, per-picture export) were caught and dropped, so the user was never told and nothing was logged.
- **After:** Failures are listed to the user where they matter (exports, saves) and always written to the app log.
- **How:** Thumbnail, placeholder, cursor and export failures go to the app log; save failures are listed to the user (4d2a0c1).
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** code review; failures appear in the app log

#### Console / Debug output

- **Before:** Error output went to Console/Debug, which a release WPF app never shows.
- **After:** No visible change.
- **How:** No Console/Debug output left in the app; everything goes to AppLog.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** code review (none left)

#### Disposal

- **Before:** Replaced editors, lost-race bitmaps and ONNX SessionOptions were not released, so memory grew while working.
- **After:** No visible change.
- **How:** See L4, R4-L5, R4-H4.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** code review; see L4, R4-L5, R4-H4

#### Magic numbers

- **Before:** Pointer thresholds and sizes were scattered numbers in the editor code.
- **After:** No visible change.
- **How:** Editor pointer thresholds named in EditorInteraction; thumbnail width, editor photo cap and disk threshold are named constants; detector values are in fod_deploy.json.
- **Commit:** `85f0531` · **Status:** fixed
- **Tests:** `EditorGeometryTests.R4M3_* (use the named EditorInteraction constants)`

### Design gaps and remaining Low issues (audit, restorable deletes, kept history) (`2fcccf4`)

#### R3-L4: Timestamps from the local clock

- **Before:** Record timestamps come from the local clock.
- **After:** If the computer's clock is behind the newest saved report, the app warns at start-up; stored times carry their UTC offset.
- **How:** Start-up warns when the computer clock is behind the newest saved report. Stored times stay local with their UTC offset (System.Text.Json writes it), so they are unambiguous.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.R3L4_ClockBehindTheData_IsReported`

#### R2-L2: Look-alike user names accepted

- **Before:** Look-alike user names accepted.
- **After:** A new user name that only looks like an existing one (full-width letters, hidden characters, other case) is refused.
- **How:** New user names are normalised (NFKC, invisible characters removed, spaces collapsed), limited to letters, digits, spaces and . _ -, and compared in that form (look-alikes refused).
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.R2L2_LookAlikeNames_AreTheSameName`, `GapTests.R2L2_LookAlikeOfAnExistingAccount_IsRefused`

#### R2-L11: Light theme has no selection colours

- **Before:** Light theme has no system selection colours.
- **After:** Selected rows are readable in the light theme too.
- **How:** Light theme defines the selection colours like the dark theme.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** visual; manual check

#### R3-L3: Exported images lose colour profile and capture time

- **Before:** Exported images lose colour profile and capture time.
- **After:** Exported JPEGs keep the photo's colours and its camera data (capture time, camera).
- **How:** Photos are decoded into sRGB (their ICC profile is applied); exported JPEGs carry the source EXIF block with the orientation set to upright.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.R3L3_ExportedJpeg_KeepsTheExif_WithOrientationUpright`

#### L7: Deleting a project leaves its folders

- **Before:** Deleting a project leaves its image and export folders.
- **After:** Deleting a report permanently (Admin Panel) sends its picture and export folders to the Recycle Bin.
- **How:** Deleting permanently sends the report's picture folders (unless another report uses them) and its export folder to the Recycle Bin; a copy of the record stays in deleted-reports\.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.G6_HubDelete_HidesTheReport_AdminRestores_OrRemovesWithItsFolders`, `GapTests.G6_Purge_KeepsAFolderAnotherReportStillUses`

#### R2-L10: Accessibility gaps

- **Before:** Accessibility gaps.
- **After:** Screen readers name the buttons, inputs, lists and pictures; Enter opens the selected report in the Hub.
- **How:** Buttons and inputs with a tooltip have AutomationProperties.Name; grids and tree named; thumbnails, reports and folders have readable names (ToString); Enter opens the selected report in the Hub tree and list.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.R2L10_Items_HaveReadableNames`

#### R2-L8: Dates always in US format

- **Before:** Dates always in US format.
- **After:** Hub dates are shown as yyyy-MM-dd HH:mm.
- **How:** Hub dates shown as yyyy-MM-dd HH:mm (unambiguous in every locale).
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** visual (XAML format string); manual check

#### G-6: Any assignee can delete a whole report

- **Before:** Any assignee can delete a whole report.
- **After:** Delete in the Hub hides the report; the administrator can restore it or delete it permanently in Admin Panel, Deleted Reports.
- **How:** Hub Delete hides the report (IsDeleted, DeletedBy, DeletedAt) and audits it; Admin Panel → Deleted Reports restores it or deletes it permanently.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.G6_HubDelete_HidesTheReport_AdminRestores_OrRemovesWithItsFolders`, `GapTests.G6_Purge_KeepsAFolderAnotherReportStillUses`

#### G-8: Deleting a user rewrites past reports

- **Before:** Deleting a user rewrites past reports.
- **After:** "Delete user" disables the account: past reports keep the real name, the user can't log in, Enable undoes it.
- **How:** Users are disabled, not deleted (IsActive): names stay on past reports, login refused, not offered for new work, Enable undoes it; the last active admin can't be disabled. Reports already rewritten by older versions are not changed back.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.G8_DisablingAUser_KeepsTheirNameOnReports_BlocksLogin_CanBeUndone`, `GapTests.G8_TheLastActiveAdministrator_CannotBeDisabled`

#### G-12: Either role can flip a status, no record

- **Before:** Either role can flip a status, no record.
- **After:** Each saved status change records who changed it and when.
- **How:** Each saved status change records who and when (StatusChangedBy) and goes to the audit log; both roles may still change statuses.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.G12_G24_Save_RecordsWhoChangedAStatus_AndTheVersions`

#### G-5: No audit trail, sign-off or locked state

- **Before:** No audit trail, sign-off or locked state.
- **After:** An audit log records logins, report changes, status changes, assignments, user and password changes.
- **How:** Append-only audit\audit-yyyy.jsonl (UTC, user, action, report, detail): logins, report created/saved/deleted/restored/removed, status changes, assignments, users added/disabled/enabled, password changes. A signed/locked report state is not added (see Q30 and Q36).
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.G5_AuditLog_AppendsOneJsonLinePerEvent_InUtc`

#### G-24: No app/detector version stored

- **Before:** No app/detector version stored.
- **After:** Reports record the app version; AI notes name the detector version (model checksums, threshold).
- **How:** Reports store AppVersion and SchemaVersion (2) on every save; AI notes name the detector (model checksums, threshold) and the app version.
- **Commit:** `2fcccf4` · **Status:** fixed
- **Tests:** `GapTests.G24_DetectorVersion_NamesTheModels`

### Duplicate code and hygiene (`a141784`)

#### L10: Build warnings

- **Before:** Build hygiene: compiler and analyzer warnings.
- **After:** No visible change. Fewer build warnings (471 to 409).
- **How:** CS0105, CS1998 and CS0618 fixed; nullable annotations added where they are certain (events, ICommand signatures, optional null parameters): 471 → 409 warnings (about 205 unique, all nullable warnings in code written before nullable checking). The rest need a look at each place; TreatWarningsAsErrors is not turned on.
- **Commit:** `a141784` · **Status:** partly
- **Tests:** build output (warning count)

#### D6: Same property-setter body

- **Before:** The editor's property setters repeated the same set, notify, mark-unsaved body.
- **After:** No visible change.
- **How:** BaseViewModel.SetField(ref, value) for the plain setters (12); the editor's report fields share SetReportField and brightness/contrast share Adjust.
- **Commit:** `a141784` · **Status:** fixed
- **Tests:** `CodeQualityTests.D6_SetField_NotifiesOnlyOnChange`, `CodeQualityTests.D6_EditorDetailSetters_MarkUnsaved_AndRenameTheProject`

#### D7: Image sort order twice

- **Before:** The picture sort order (L/R, number, H/A suffixes) was written twice.
- **After:** No visible change: Report Entry, the editor and the Excel report order pictures the same way.
- **How:** One ImageOrder (Rank, Sort, Codes) used by Report Entry, the editor and the Excel cell map.
- **Commit:** `a141784` · **Status:** fixed
- **Tests:** `CodeQualityTests.D7_OneImageOrder`, `CodeQualityTests.D7_ReportEntry_Editor_AndExcel_UseTheSameOrder`

#### DICOM extension rule: `.dcm`/`.dicom` test in 12 places

- **Before:** The .dcm/.dicom test was written by hand in 12 places, so the app and the detector could disagree on what a DICOM file is.
- **After:** No visible change: the app and the detector always agree on which files are DICOM.
- **How:** One rule: PictureRenderer.IsDicom calls the new public FodDetector.IsDicomPath (FodPicture's rule), so the app and the detector always agree; the existing FodDetector API is unchanged.
- **Commit:** `a141784` · **Status:** fixed
- **Tests:** `CodeQualityTests.DicomExtension_TheAppAndTheDetectorAgree`

#### Naming and hygiene (CS0105, CS1998, CS0618, size of the editor view model)

- **Before:** Duplicate usings, async methods without await, obsolete SkiaSharp calls, and one 1,970-line editor view model.
- **After:** No visible change.
- **How:** CS0105 and CS1998 gone (85f0531/8302464); obsolete SKMatrix.PostConcat(ref) replaced; the editor view model split into ImageEditorViewModel.cs (state, load, save), .Interaction.cs, .Detection.cs and .Export.cs. Comments are not translated.
- **Commit:** `a141784` · **Status:** fixed
- **Tests:** `CodeQualityTests.Hygiene_EditorViewModel_IsSplitByConcern`

### Fixed before this round, or not changed

#### C1: Every non-admin login crashes

- **Before:** Every non-admin login crashes the application.
- **After:** (Fixed before this round, confirmed by QA.) Non-admin logins work.
- **How:** Fixed before QA round 4, and round 4 re-tested and confirmed it; nothing changed in this round.
- **Commit:** — · **Status:** was fixed
- **Tests:** fixed before this round

#### C3: Add Images crashes on a shared sort key

- **Before:** "Add Images" crashes when two images share a sort key.
- **After:** (Fixed before this round, confirmed by QA.) Add Images no longer crashes.
- **How:** Fixed before QA round 4, and round 4 re-tested and confirmed it; nothing changed in this round.
- **Commit:** — · **Status:** was fixed
- **Tests:** fixed before this round

#### M4: "Unserviceable" button never turns red

- **Before:** The "unserviceable" status button never turns red.
- **After:** (Fixed before this round, confirmed by QA.) The unserviceable button turns red; its tooltip spelling is fixed.
- **How:** Fixed before QA round 4, and round 4 re-tested and confirmed it; nothing changed in this round except: tooltip spelling fixed with M5.
- **Commit:** — · **Status:** was fixed
- **Tests:** fixed before this round

#### M6: Report Entry drops the Test Date

- **Before:** Report Entry drops the selected Test Date.
- **After:** (Fixed before this round, confirmed by QA.) The Test Date is kept.
- **How:** Fixed before QA round 4, and round 4 re-tested and confirmed it; nothing changed in this round.
- **Commit:** — · **Status:** was fixed
- **Tests:** fixed before this round

#### L2: Thumbnail converter throws on a corrupt image

- **Before:** The thumbnail converter throws on a corrupt image.
- **After:** (Fixed before this round, confirmed by QA.) A corrupt image shows no thumbnail instead of throwing.
- **How:** Fixed before QA round 4, and round 4 re-tested and confirmed it; nothing changed in this round.
- **Commit:** — · **Status:** was fixed
- **Tests:** fixed before this round

#### R3-L2: Trailing colons in Hebrew PDF labels

- **Before:** Trailing colons in Hebrew PDF labels (visual, unconfirmed).
- **After:** Not changed.
- **How:** Not re-tested in round 4, so outside the brief; needs a check of a real Hebrew PDF (Q32).
- **Commit:** — · **Status:** not changed
- **Tests:** not changed; manual check of a Hebrew PDF

#### D8: Loading options into combo boxes

- **Before:** Loading the options into the combo boxes is repeated on three screens.
- **After:** Not changed.
- **How:** Each screen fills its lists in a few one-line assignments from OptionsService; the report rates it minor (leave or share), so it is left.
- **Commit:** — · **Status:** left as is
- **Tests:** not changed

## 4. Manual checks on the real station

These need the real station (RTX A5000, its Windows accounts, Excel, the real Recycle Bin). Do them on a copy of the data folder if possible. Each check has the steps and the expected result.

### Check 1. Recycle Bin (C2, L7)

1. Open a report, select a picture that was added through Report Entry, click Delete image, then Save.
2. Open a report whose picture comes from a folder outside the data folder, delete that picture, then Save.

**Expected:** 1: the file is in the Windows Recycle Bin and can be restored. 2: the file stays where it was, and the status line says "original file left in place: <path>".

### Check 2. Move and resize circles by hand (R4-M3, M1)

1. On an X-ray, draw a circle by dragging downwards, then sideways.
2. Press inside a circle and drag (move); press on its line and drag (resize); press a few pixels outside it and drag.
3. Move an AI circle; Undo; Redo.

**Expected:** The drawn circle passes through the pointer. Inside: moves. On the line: resizes. Just outside: a new circle. A moved AI circle is dashed; Undo removes the dash with the move.

### Check 3. Excel/PDF with Excel installed (M13, M12)

1. In the Hub, select an aircraft folder with an L and an R report, and make the combined report.

**Expected:** Excel opens the filled workbook (tail number C9, reason I9, statuses in their cells). After closing it, a PDF is made. Pictures without a cell are listed.

### Check 4. Excel/PDF without Excel (M13)

1. On a PC without Excel (or with Excel unavailable), make the same combined report.

**Expected:** A message, then the PDF directly, with the same content. No error. The window stays responsive.

### Check 5. GPU memory (R4-M8)

1. Start the app, wait about 30 s, and note MyUserApp's memory (Task Manager, Details, Memory (private working set); and GPU memory in the Performance, GPU tab).
2. Run Detect FOD on 5 pictures one after another and note the memory after each.

**Expected:** The memory stays roughly flat after the first detection; it doesn't keep growing. Round 4 on the development PC: about 3.5 GB after warm-up, about 4 GB after one GPU detection. If the station can't spare that, see Q37.

### Check 6. Data migration on the first start (M14, R3-H1, H8)

1. Back up the current data (users.json, inspection_reports.json, app_options.json, ReportImages) first.
2. Start the new version once.
3. Log in with an existing account; open old reports.

**Expected:** A message says the data was copied to `%ProgramData%\MyUserApp` (nothing deleted at the old place). Logins work. users.json now holds hashes, not passwords. Old reports open with their photos and circles; missing photos are listed.

### Check 7. Password dialog (H8)

1. Log in as admin with 123.
2. Try a too-short password, then a valid one.
3. In Admin Panel, reset another user's password and log in as that user.

**Expected:** A password-change dialog appears at login. Weak passwords are refused with a reason. The reset user must choose a new password.

### Check 8. Detection Cancel (R4-M4)

1. Set `execution_provider` to `cpu` in `Models\Fod\fod_deploy.json` (slow, about 90 s), restart, and Detect FOD.
2. Look at another picture while it runs, then click Cancel.
3. Detect again and close the editor while it runs.
4. Set `execution_provider` back to `auto`.

**Expected:** Progress shows the elapsed and estimated time. Other pictures can be viewed. Cancel stops it with "Detection cancelled". Closing asks "Stop it and close?".

### Check 9. Two Windows accounts (M16, M14)

1. Start the app in Windows account A.
2. Switch user (without signing A out) to account B and start the app.

**Expected:** Account B gets "the app is already open" and the second copy exits. After A closes the app, B can start it and sees the same data.

### Check 10. Photos with EXIF orientation (R2-M7, R3-L3)

1. Add a phone photo taken in portrait (EXIF orientation 6) to a report, draw a circle, Save and export.
2. Open an old report (made by the previous version) with such a photo.

**Expected:** The photo is upright in the editor, thumbnail, Hub preview and exported JPEG; the circle is on the same spot. The export keeps the capture date (file Properties, Details). Old circles are moved onto the upright photo.

### Check 11. Deleted Reports tab (G-6, L7)

1. As an inspector, delete a report in the Hub.
2. As admin, open Admin Panel, Deleted Reports: Restore it; delete it again; then Delete permanently.

**Expected:** Deleted: hidden from the Hub, listed with who deleted it and when. Restore: back in the Hub. Delete permanently: gone; its picture and export folders are in the Recycle Bin; a copy of the record is in `<data folder>\deleted-reports\`.

### Check 12. DirectML on the RTX A5000

1. Start the app, wait for the warm-up (about 10–20 s), and Detect FOD on an X-ray.
2. Open `%LOCALAPPDATA%\MyUserApp\logs\fod-YYYY-MM.jsonl` in Notepad.

**Expected:** The status line says "Detected N in X s (GPU)" with X around 2–5 s. In the log, the `"event":"start"` line has `"provider":"DirectML"` and `"adapter":"NVIDIA RTX A5000"` (and no `note`), and the `"event":"detect"` lines have `"provider":"DirectML"` and the step times under `ms` (`total` in milliseconds). If `provider` is `CPU`, the `note` field says why.

### Check 13. Combined report: old side names and duplicate reports (H1, H2)

1. In Admin Panel, add the sides "Left" and "Right" (or use the Hebrew names), and create an L report with side Left and an R report with side Right for the same tail number and test date; make the combined report from their Hub folder.
2. Create a second L report for the same tail and date (so there are two L reports) and make the combined report again.

**Expected:** 1: the combined report is made, with the left statuses in the I column and the right ones in the D column. 2: the newest L report is used, and a message names the reports that were used. These cases are also covered automatically now (`ResidualTests.H1_*`, `ResidualTests.H2_*`); this check confirms them with the station's own option lists.

### Check 14. Disable and enable a user (G-8)

1. In Admin Panel, Users, click Disable on an inspector who has reports; confirm.
2. Try to log in as that user.
3. Open one of their reports as admin or verifier; open Report Assignments.
4. Click Enable.

**Expected:** Login is refused. Their name is still on their reports. They are not offered for new assignments. After Enable, they can log in again. The audit log (`<data folder>\audit\audit-YYYY.jsonl`) has "user disabled" and "user enabled" lines.

Also worth a look: the Hebrew labels in a real PDF (R3-L2, Q39) and the light theme's selection colours (R2-L11).

## 5. Appendix

### 5.1 Where things are

| What | Where |
|---|---|
| Detector models | `MyUserApp/Models/Fod/hp_all.onnx`, `hps1_all.onnx` (31 MB each); copied to `Models\Fod\` next to the exe on build |
| Detector settings | `Models\Fod\fod_deploy.json` next to the exe (editable on the station: threshold, provider, GPU, threads; checksums must match the models) |
| Detector log | `%LOCALAPPDATA%\MyUserApp\logs\fod-YYYY-MM.jsonl` (if not writable: `%TEMP%\MyUserApp\logs`); one JSON line per start and per detection |
| Data folder | `%ProgramData%\MyUserApp` by default; or the folder in `data_root.txt` next to the exe; or the `MYUSERAPP_DATA_ROOT` environment variable |
| In the data folder | `users.json`, `inspection_reports.json`, `app_options.json` (+ `.bak`), `backup\` (one dated copy a day, 14 kept), `ReportImages\<report id>\`, `Exported Reports\<name> [id]\`, `logs\app-YYYY-MM.log` (app errors), `audit\audit-YYYY.jsonl` (audit trail), `deleted-reports\` (records of permanently deleted reports) |
| Fix list | `docs/FIXES.md` (every issue, status, commit, product decisions) |
| Detector documentation | `tools/README.md` (API, settings, log format, re-export, tests, timing) |
| Model export | `tools/export_onnx.py` (reads NDEX read-only), `tools/ndex_reference.py` (NDEX output for parity) |

### 5.2 Running the tests offline

Needs the .NET 8 SDK. The NuGet packages must already be in the local cache (restore once while online, or copy `%USERPROFILE%\.nuget\packages`). From the repository root:

```
dotnet build MyUserApp.sln -c Release
dotnet test MyUserApp.Tests -c Release --no-build
dotnet test MyUserApp.Fod.Tests -c Release --no-build
```

The real-data detector tests (parity, round trip, end to end) run only when these environment variables are set. Without them they are skipped and the rest still runs. Use copies of the X-rays; they are never committed.

```
set FOD_SAMPLES=C:\path\to\copies\of\FOD\dicoms
set FOD_REFERENCE=C:\path\to\ndex\reference\output
set NDEX_ROOT=C:\path\to\NDEX
set FOD_PYTHON=C:\path\to\MyUserApp\tools\.venv\Scripts\python.exe
dotnet test MyUserApp.Fod.Tests -c Release --no-build
set FOD_PROVIDER=cpu
dotnet test MyUserApp.Fod.Tests -c Release --no-build
```

- `FOD_REFERENCE` is made once with `tools\.venv\Scripts\python tools\ndex_reference.py --device cpu --out <dir> <FOD_SAMPLES>\*.dcm`.
- `FOD_PROVIDER=cpu` forces the CPU, for the second run.
- Expected: 178/178 and 72/72 on each provider. The detector suite takes about 6–10 minutes, mostly the CPU parity runs.
- The app tests use a temporary data folder and a fake Recycle Bin: they never touch real data.

### 5.3 Commits

| Commit | Description |
|---|---|
| `b0003c9` | Add the NDEX FOD models as ONNX and their export script |
| `dd2ac9d` | Add MyUserApp.Fod: in-process FOD detector and DICOM annotation layer |
| `2eca12b` | Detect FOD button and DICOM save with embedded circles |
| `dbb688b` | Add FOD tests (parity with NDEX, DICOM round trip, end to end) and FodCli |
| `c4f2cc0` | FOD detector: GPU adapter choice, warm-up, CPU fallback, per-step timing log |
| `92a2f09` | App: warm up the FOD detector at start-up, log each detection, "Detected N in X s (GPU)" status |
| `736b5bc` | FOD log: readable JSON (no \u escapes for "+" or Hebrew), document settings and log format |
| `fd670e1` | FOD detector: parallel tile fill and flip-back accumulation (bit-identical) |
| `ba698da` | FOD: one public call (FodDetector.Detect), DICOM save code apart, AI circles movable and resizable |
| `7c4c4c3` | C2: Delete image recycles only the app's own copy; app test project |
| `ce22530` | R3-C1, H5, R2-M5, R2-M6: atomic data files, safe loading |
| `fb155af` | R4-H1, H3, H6, M10, R2-M3, L3, M7: editor works on a copy; dirty by comparison |
| `4d2a0c1` | R4-H3, D2, R4-L4, H7, R2-M1, R3-M1, M8, R4-L2, L8, R2-H1, R2-H2, M3: one exporter |
| `a2d829b` | R4-H4, H4, L4: picture loads can't put the wrong picture on screen |
| `eb41974` | FIXES.md: commit ids for R4-H4 group |
| `c970ff7` | R4-H2, R4-M9, R4-M4, R4-M7, R4-M8 part, R4-L1, R4-L5, R4-M1, R4-M2: detection results kept, cancellable, checked |
| `1e92e4b` | FIXES.md: commit id for group 6 |
| `f791a77` | H8, R2-H3, M14, R3-H1, H5: hashed passwords, admin-only assignments, one data folder |
| `8302464` | M15, M16, M17, R4-L3, M12, M13, D1, D4, M1, M2, R4-M3, M11, M5, R4-M6, R4-M5, L1, R2-M4, R2-M9, R3-M2, M9, R2-L3, R2-L6, R3-L1 |
| `172c1b5` | FIXES.md: commit ids for group 7 and the Mediums |
| `85f0531` | R2-M7, R2-M8, L4, L6, D3, L5, R2-L5, R2-L1, R2-L4, L9 + code quality: upright photos, lighter pictures, dead code gone |
| `6976997` | FIXES.md: commit ids for 85f0531 |
| `2fcccf4` | G-5, G-6, L7, G-8, G-12, G-24, R2-L2, R3-L4, R3-L3, R2-L8, R2-L11, R2-L10: audit trail, restorable deletes, kept history |
| `51f59e1` | FIXES.md: commit ids for 2fcccf4 |
| `a141784` | D6, D7, R2-L7, L10, hygiene: shared helpers, one DICOM rule, editor view model split |
| `0ada25b` | FIXES.md: commit ids for a141784 |
| `48cf3f6` | FIXES.md: final test run, R3-L2 marked not changed |
| `0f8590d` | docs: final report of the FOD integration and QA round 4 (Markdown + offline HTML) |
| (latest) | tests: H1/H2 combined-report residuals and R2-L9 default test date; FIXES.md and this report updated |
