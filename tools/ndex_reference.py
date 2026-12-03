"""Reference output of NDEX itself for the C# parity test (MyUserApp.Fod.Tests, ParityTests).

For each picture it runs NDEX's own code (scripts/predict_fod.py: read_picture, half-size INTER_AREA,
train_cnn.predict_heatmap of every model in deploy.json, mean, peaks, radius, merge) and writes to --out:
  <name>.heat.bin    the averaged heat map, float32, row-major, half size
  <name>.input.bin   the network input (2 channels, float32, half size) of train_cnn.normalise
  <name>.json        detections at the deploy threshold ("detections", identical to predict_fod.py's JSON)
                     and at --low_thr ("detections_low"), heat shape, device, seconds
The NDEX repository is used read-only (no __pycache__ written).

usage:
  tools\\.venv\\Scripts\\python tools\\ndex_reference.py --ndex C:\\...\\NDEX --out <dir> a.dcm b.dcm ...
"""
import sys, os, json, time, argparse

sys.dont_write_bytecode = True


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('inputs', nargs='+')
    ap.add_argument('--ndex', default=r'C:\Users\ilan\Documents\GitHub\NDEX')
    ap.add_argument('--out', required=True)
    ap.add_argument('--low_thr', type=float, default=0.05)
    ap.add_argument('--device', default='')
    a = ap.parse_args()
    sys.path.insert(0, a.ndex); sys.path.insert(0, os.path.join(a.ndex, 'scripts'))
    import numpy as np, cv2, torch
    import predict_fod as P
    import train_cnn as T
    device = a.device or ('cuda' if torch.cuda.is_available() else 'cpu')
    weights, thr, merge = P.part_config('', a.ndex)
    models = P.load_models(weights, device)
    os.makedirs(a.out, exist_ok=True)

    def post(heat, t):      # the lines of predict_fod.predict_file after the heat map
        dets = T.peaks_to_detections(heat, thr=t, nms=12, with_radius=True)
        for d in dets:
            d['r'] = float(max(2.4 * d['r'], 20.0)); d['x'] = float(d['x']); d['y'] = float(d['y']); d['score'] = round(d['score'], 3)
        return P.merge_close(dets, 10.0 * merge)

    for p in a.inputs:
        stem = os.path.join(a.out, os.path.splitext(os.path.basename(p))[0])
        t0 = time.time()
        res, heat, img2 = P.predict_file(p, models, device, thr, tta=True, merge_mm=merge)
        sec = time.time() - t0
        x, _ = T.normalise(img2)
        heat.astype(np.float32).tofile(stem + '.heat.bin')
        x.astype(np.float32).tofile(stem + '.input.bin')
        out = dict(file=p, device=device, seconds=round(sec, 2), thr=thr, merge_mm=merge, low_thr=a.low_thr,
                   heat_shape=list(heat.shape), detections=res['detections'], detections_low=post(heat, a.low_thr))
        with open(stem + '.json', 'w') as f: json.dump(out, f, indent=1)
        print(f"{os.path.basename(p)}: {res['n']} alarms at {thr}, {len(out['detections_low'])} at {a.low_thr}, {sec:.1f} s on {device}", flush=True)


if __name__ == '__main__':
    main()
