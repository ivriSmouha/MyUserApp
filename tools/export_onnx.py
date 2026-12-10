"""Export the NDEX FOD U-Nets (.pt) to ONNX for the in-app detector (MyUserApp/Models/Fod/).

The NDEX repository is used READ-ONLY: the model class is imported from its scripts/train_cnn.py (the module
scripts/predict_fod.py uses), nothing is written there (no __pycache__ either).

usage (from the MyUserApp repository root):
  tools\\.venv\\Scripts\\python tools\\export_onnx.py --ndex C:\\Users\\ilan\\Documents\\GitHub\\NDEX

It reads NDEX's deploy.json, exports every model of its "default" entry to <out>/<run name>.onnx, writes
<out>/fod_deploy.json (the settings the C# detector uses) and checks ONNX Runtime against PyTorch on a random input.

Each exported graph takes x [N, 2, H, W] float32 (the two clipped high-pass channels, H and W multiples of 16) and
returns sigmoid(logits) [N, 1, H, W]: the heat map of one model. Flip test-time augmentation, tiling, model
averaging, peaks and merging are done in C# exactly as predict_fod.py does them.
"""
import sys, os, json, argparse, datetime, hashlib

sys.dont_write_bytecode = True          # keep the NDEX checkout untouched


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--ndex', default=r'C:\Users\ilan\Documents\GitHub\NDEX')
    ap.add_argument('--out', default=os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                                                  'MyUserApp', 'Models', 'Fod'))
    ap.add_argument('--opset', type=int, default=17)
    a = ap.parse_args()

    sys.path.insert(0, a.ndex)
    sys.path.insert(0, os.path.join(a.ndex, 'scripts'))
    import numpy as np, torch
    import train_cnn as T                # the module predict_fod.py uses (UNet, normalise, predict_heatmap, peaks)

    class HeatNet(torch.nn.Module):
        def __init__(self, unet):
            super().__init__(); self.unet = unet

        def forward(self, x):
            return torch.sigmoid(self.unet(x))

    deploy = json.load(open(os.path.join(a.ndex, 'deploy.json')))
    d = deploy['default']
    os.makedirs(a.out, exist_ok=True)
    import onnxruntime as ort
    models = []
    for w in d['weights']:
        src = os.path.join(a.ndex, w)
        name = os.path.basename(os.path.dirname(src)) + '.onnx'      # runs/hp_all/last.pt -> hp_all.onnx
        dst = os.path.join(a.out, name)
        m = T.UNet(); m.load_state_dict(torch.load(src, map_location='cpu', weights_only=True)); m.eval()
        net = HeatNet(m).eval()
        dummy = torch.zeros(1, T.IN_CH, 768, 768)
        torch.onnx.export(net, dummy, dst, opset_version=a.opset, input_names=['x'], output_names=['heat'],
                          dynamic_axes={'x': {0: 'n', 2: 'h', 3: 'w'}, 'heat': {0: 'n', 2: 'h', 3: 'w'}},
                          do_constant_folding=True)
        # check: ONNX Runtime (CPU) against PyTorch (CPU) on a random input in the network's input range
        rng = np.random.default_rng(0)
        x = np.clip(rng.normal(0, 1.5, (1, T.IN_CH, 384, 512)), -4, 4).astype(np.float32)
        with torch.no_grad():
            ref = net(torch.from_numpy(x)).numpy()
        sess = ort.InferenceSession(dst, providers=['CPUExecutionProvider'])
        got = sess.run(None, {'x': x})[0]
        diff = float(np.abs(ref - got).max())
        print(f'{w} -> {dst}  ({os.path.getsize(dst) / 1e6:.1f} MB)  max |onnx - torch| = {diff:.2e}', flush=True)
        assert diff < 1e-4, 'ONNX export does not match PyTorch'
        models.append(name)

    cfg = {
        '_comment': 'Settings of the in-app FOD detector, taken from NDEX deploy.json (default entry) by '
                    'tools/export_onnx.py on ' + datetime.date.today().isoformat() + '. Inference re-implements '
                    'NDEX scripts/predict_fod.py: half-size area average, L = -log1p(dose), channels '
                    '(L - blur60(L))/0.5 and (L - blur12(L))/0.3 clipped to +-4, 768 px tiles with 96 px overlap, '
                    'flip TTA (none, horizontal, vertical), average of the models, peaks (NMS 12 half-size px) above '
                    'thr, radius = max(2.4 * half-maximum radius, 20) full-size px, alarms closer than merge_mm '
                    'merged. display_radius_factor: drawn circle radius = factor * r (NDEX overlay uses 1.8). '
                    'execution_provider: auto = DirectML on a DirectX 12 GPU if present, else CPU; cpu = always CPU; '
                    'directml = GPU only (no fallback). gpu_adapter: \'\' = the GPU with the most video memory, '
                    'a number = that DXGI adapter index, text = the first GPU whose name contains it (e.g. \'A5000\'). '
                    'tta_batched: true = the 3 flips of a tile in one network call (faster), false = one call per flip '
                    '(same results; the log then times each flip). The provider and GPU actually used, and every '
                    'detection\'s step times, are logged to %LOCALAPPDATA%\\MyUserApp\\logs\\fod-YYYY-MM.jsonl. '
                    'model_sha256: SHA-256 of each model file; the detector refuses a model whose checksum differs '
                    '(an install or copy mistake). cpu_threads: 0 = ONNX Runtime default (one per physical core). '
                    'tta false = 3x faster, not what NDEX validated. '
                    'NDEX deploy.json _comment: ' + deploy.get('_comment', ''),
        'models': models,
        'model_sha256': {m: hashlib.sha256(open(os.path.join(a.out, m), 'rb').read()).hexdigest() for m in models},
        'thr': d['thr'],
        'merge_mm': d.get('merge_mm', 0),
        'pixel_mm': 0.1,
        'tta': True,
        'execution_provider': 'auto',
        'gpu_adapter': '',
        'cpu_threads': 0,
        'tta_batched': True,
        'display_radius_factor': 1.8,
        'parts': deploy.get('parts', {}),
        'validated_parts': deploy.get('validated_parts', []),
    }
    with open(os.path.join(a.out, 'fod_deploy.json'), 'w', encoding='utf-8') as f:
        json.dump(cfg, f, indent=1, ensure_ascii=False)
    print('wrote', os.path.join(a.out, 'fod_deploy.json'))


if __name__ == '__main__':
    main()
