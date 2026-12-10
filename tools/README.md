# FOD detection in MyUserApp: tools and tests

The editor's **Detect FOD** button hands the DICOM picture on screen to the FOD detector and draws what it returns
as AI circles, which can be selected, moved, resized and deleted like hand-drawn ones (with undo). The detector runs
NDEX's two U-Nets (`runs/hp_all`, `runs/hps1_all`, averaged, threshold 0.175, alarms within 6 mm merged) inside the
app with ONNX Runtime; no Python on the station.

## Detection API (`MyUserApp.Fod`)

The whole public surface; everything else in the project is internal:

```csharp
public sealed record FodCircle(double X, double Y, double R);   // full-size pixels, y from the top; R = radius to draw

public static class FodDetector
{
    IReadOnlyList<FodCircle> Detect(DicomFile dicom, CancellationToken ct = default);   // the DICOM already open
    IReadOnlyList<FodCircle> Detect(string dicomPath, CancellationToken ct = default);
    Task WarmUpInBackground();   // call when the app starts: loads the models, compiles the GPU shaders
    string Device { get; }       // "GPU" / "CPU": where the last detection ran
}
```

Internal: the engine (`FodEngine`: preprocessing, tiles, flips, model average, peaks, merge), scores, threshold,
heat maps, part names and their warnings, settings, GPU choice and CPU fallback, the timing log.
**`tools/FodCli` and `MyUserApp.Fod.Tests` use these internals through `InternalsVisibleTo`.** They are
development tools (benchmarks, parity with NDEX) and are not shipped with the app.

Saving circles into DICOM files is the app's save feature and lives apart, in **`MyUserApp.DicomAnnotations`**
(`DicomAnnotationLayer`, `ImageEllipse`, `CircleGeometry`): saving a report writes each DICOM picture as `.dcm`
with every circle in the Carestream annotation tag (0033,1070), in the format the original FOD files use
(y counted from the bottom).

| | |
|---|---|
| `MyUserApp.Fod/` | the detector (see above); no WPF |
| `MyUserApp.DicomAnnotations/` | the DICOM annotation layer of the save feature; no WPF |
| `MyUserApp/Models/Fod/` | `hp_all.onnx`, `hps1_all.onnx` (31 MB each) and `fod_deploy.json` (NDEX `deploy.json` values + app settings); copied next to the exe |
| `MyUserApp/Services/FodDetectionService.cs` | the app side: calls `FodDetector.Detect` off the UI thread, turns the circles into editor circles |
| `MyUserApp.Fod.Tests/` | unit tests, parity with NDEX, DICOM round trip, end to end |
| `tools/export_onnx.py` | `.pt` -> `.onnx` (imports the model class from NDEX read-only) and writes `fod_deploy.json` |
| `tools/ndex_reference.py` | NDEX's own output for the parity test |
| `tools/FodCli/` | command-line twin of `predict_fod.py` on the internal engine (timing, batches) |

## Settings (`Models/Fod/fod_deploy.json`, editable on the station)

* `thr`, `merge_mm`, `validated_parts`: from NDEX `deploy.json`.
* `execution_provider`: `auto` (default: DirectML on a DirectX 12 GPU; if DirectML cannot start, or fails on its
  first run, the CPU), `cpu` (force the CPU), `directml` (GPU only, an error instead of the fallback).
* `gpu_adapter`: `""` (default) = the GPU with the most video memory; a number = that DXGI adapter index (FodCli
  lists them); text = the first GPU whose name contains it, e.g. `"A5000"`. No match: the default, with a note.
* `cpu_threads`: `0` = ONNX Runtime's default (one per physical core).
* `tta`: flip test-time augmentation as NDEX validated it; `false` is 3 times faster but not what was tested.
* `tta_batched`: `true` = the 3 flips of a tile in one network call; `false` = one call per flip (same alarms,
  each flip timed in the log).
* `display_radius_factor`: drawn circle = 1.8 x the detector's object radius (as NDEX's overlay draws it).

Inference is fp32 on both providers (no fp16). The app loads the models and runs each once on a 768 px tile in the
background at start-up (DirectML compiles its shaders on the first run), so the first Detect click is not slow; a
click during the warm-up waits for it.

## Log

`%LOCALAPPDATA%\MyUserApp\logs\fod-YYYY-MM.jsonl` (the program folder may be read-only; if the log folder cannot
be written, `%TEMP%\MyUserApp\logs`). One JSON object per line:

* `"event":"start"`: provider and GPU actually used (`provider`, `adapter`, `adapter_index`, `adapter_vram_mb`),
  `load_ms`, `warmup_ms`, `note` (why the CPU or another GPU was used), `error`.
* `"event":"detect"`: `file`, `path`, `part`, `width`, `height`, `bits_stored`, `f15i_converted`, `provider`,
  `adapter`, `cold` (first run without warm-up), `tta_flips`, `tta_batched`, `threshold`, `detections`, `top_score`,
  `warnings`, and `ms`, the time of each step in milliseconds in the order they ran:
  `load_models` (only if this detection loaded them), `read_decode`, `f15i_convert` (12-bit only), `half_size`,
  `log1p`, `blur_sigma60`, `blur_sigma12`, `channels_clip`, `tensor_copy` (tiles into the input tensors, all models),
  `infer:hp_all`, `infer:hps1_all` (network calls of each model, all tiles; `infer:<model>:orig|hflip|vflip` when
  `tta_batched` is false), `flip_back_accumulate`, `average_models`, `peaks_nms` (maximum filter, peaks, radius),
  `merge` (6 mm), `annotations` (alarms to the returned circles), `total` (the whole `Detect` call).

```
{"time":"2026-12-10T15:02:11.482+02:00","event":"detect","file":"L7.dcm",...,"provider":"DirectML","adapter":"NVIDIA RTX A5000","cold":false,...,"ms":{"read_decode":71.2,"half_size":9.1,...,"total":2512.4}}
```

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
dotnet run --project tools\FodCli -c Release -- --provider directml --warmup --steps C:\path\to\pictures
```

`--provider cpu|directml|auto`, `--gpu-adapter A5000`, `--warmup` (else the first picture is a cold run),
`--split-flips`, `--repeat N`, `--steps` (print every step), `--steps-csv FILE`, `--log [DIR]` (the app's log).
