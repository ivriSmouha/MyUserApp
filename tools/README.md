# FOD detection in MyUserApp: tools and tests

The editor's **Detect FOD** button runs the NDEX detector (the average of the two U-Nets `runs/hp_all` and
`runs/hps1_all`, threshold 0.175, alarms within 6 mm merged) inside the app with ONNX Runtime. No Python is needed
on the station. Saving a report also writes each DICOM picture as `.dcm` with every circle in the Carestream
annotation tag (0033,1070), in the format the original FOD files use (y counted from the bottom).

| | |
|---|---|
| `MyUserApp.Fod/` | detector and DICOM annotation layer (no WPF): `FodDetector` (NDEX `predict_fod.py` re-implemented), `FodPreprocessing`, `FodPeaks`, `FodPicture` (incl. 12-bit F-15I conversion), `FodPartNames`, `DicomAnnotationLayer`, `FodCircles` |
| `MyUserApp/Models/Fod/` | `hp_all.onnx`, `hps1_all.onnx` (31 MB each) and `fod_deploy.json` (NDEX `deploy.json` values + app settings); copied next to the exe |
| `MyUserApp/Services/FodDetectionService.cs` | the app's `IAnnotationService`: loads the models once, runs off the UI thread, maps alarms to AI circles |
| `MyUserApp.Fod.Tests/` | unit tests, parity with NDEX, DICOM round trip, end to end |
| `tools/export_onnx.py` | `.pt` -> `.onnx` (imports the model class from NDEX read-only) and writes `fod_deploy.json` |
| `tools/ndex_reference.py` | NDEX's own output for the parity test |
| `tools/FodCli/` | command-line twin of `predict_fod.py` on the C# detector (timing, batches) |

## Settings (`Models/Fod/fod_deploy.json`, editable on the station)

* `thr`, `merge_mm`, `validated_parts`: from NDEX `deploy.json`.
* `execution_provider`: `auto` (DirectML on any DirectX 12 GPU if there is one, else the CPU), `cpu`, `directml`.
* `tta`: flip test-time augmentation as NDEX validated it; `false` is 3 times faster but not what was tested.
* `display_radius_factor`: drawn circle = 1.8 x the detector's object radius (as NDEX's overlay draws it).

## Re-exporting after NDEX changes its models

```
python -m venv --system-site-packages tools\.venv
tools\.venv\Scripts\python -m pip install onnx onnxruntime
tools\.venv\Scripts\python tools\export_onnx.py --ndex C:\path\to\NDEX
```

It exports every model of NDEX `deploy.json` ("default" entry), checks ONNX Runtime against PyTorch, and rewrites
`fod_deploy.json` (re-apply local edits such as `execution_provider`).

## Tests

```
dotnet test MyUserApp.Fod.Tests
```

runs the unit tests (part names, OpenCV-equivalent kernels, peaks and merging, the annotation XML byte for byte
against a real file's value, save / read back on synthetic DICOMs). The real-data tests run when these environment
variables are set (X-ray files are never committed; use copies):

| variable | |
|---|---|
| `FOD_SAMPLES` | folder of FOD DICOM copies |
| `FOD_REFERENCE` | output of `tools\.venv\Scripts\python tools\ndex_reference.py --device cpu --out <dir> <FOD_SAMPLES>\*.dcm` |
| `NDEX_ROOT` | NDEX checkout, read-only: the round trip reads the saved files back with its `fod/annotations.py` |
| `FOD_PROVIDER` | provider of the parity test (`cpu` by default) and the end-to-end test (`auto`) |

* **Parity:** same network input, same averaged heat map, same alarms as NDEX (peaks within 2 px, scores within
  1e-3) at the deploy threshold and at 0.05.
* **Round trip:** every element and the pixel data unchanged; the existing inspector circles kept; NDEX's reader finds
  the new circles at the same place.
* **End to end:** detect -> editor circles -> saved `.dcm` -> read back; the inspector's FOD are among the alarms.

## Timing

```
dotnet run --project tools\FodCli -c Release -- --provider cpu C:\path\to\pictures
```
