"""Fine-tune the original PFNN on original + zombie + interpolated data.

  python train.py --data data --pfnn <pfnn dir>/demo/network/pfnn --out ../assets/network/pfnn_zombie.bin
"""
import argparse
import math
import time

import numpy as np
import torch
from scipy.spatial import cKDTree

from pfnn import OUT_GROUPS, PFNN


def export(net, path):
    """Single little-endian file read by assets/scripts/DeepLearning/PfnnNetwork.cs."""
    with open(path, "wb") as f:
        f.write(b"PFNN")
        np.array([net.W[0].shape[2], net.W[0].shape[1], net.W[2].shape[1], 4], np.int32).tofile(f)
        for t in (net.Xmean, net.Xstd, net.Ymean, net.Ystd, *net.W, *net.b):
            t.detach().cpu().numpy().astype("<f4").tofile(f)


def match_pairs(X, P, zombie, normal, scale, k=4):
    """For every zombie frame, k normal frames at the same phase on a similar trajectory."""
    def feat(i):
        p = 2 * np.pi * P[i, None]
        return np.concatenate([X[i, :48] / scale[:48], 4 * np.cos(p), 4 * np.sin(p)], -1)
    _, nn = cKDTree(feat(normal)).query(feat(zombie), k=k, workers=6)
    return normal[nn]


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default="data")
    ap.add_argument("--pfnn", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--steps", type=int, default=30000)
    ap.add_argument("--batch", type=int, default=512)
    ap.add_argument("--lr", type=float, default=3e-4)
    ap.add_argument("--dropout", type=float, default=0.3)
    args = ap.parse_args()
    torch.manual_seed(0)
    rng = np.random.default_rng(0)
    dev = "cuda" if torch.cuda.is_available() else "mps" if torch.backends.mps.is_available() else "cpu"

    X, Y, P, D, H = (np.load(f"{args.data}/{k}.npy") for k in "XYPDH")
    net = PFNN(args.pfnn).to(dev)
    normal, zombie = np.flatnonzero(D < 2), np.flatnonzero((D == 2) & (H == 0))
    pairs = match_pairs(X, P, zombie, rng.choice(normal, 200000, replace=False), net.Xstd.cpu().numpy())
    val = {"normal": rng.choice(normal, 8192, replace=False), "zombie": np.flatnonzero((D == 2) & (H == 1))}
    print(f"device {dev}, {len(normal)} normal / {len(zombie)} zombie frames, {len(val['zombie'])} held out")

    def batch():
        n = args.batch // 2
        i = rng.choice(normal, n)
        z = rng.integers(len(zombie), size=n)
        a, b = pairs[z, rng.integers(pairs.shape[1], size=n)], zombie[z]
        # Half pure zombie, half linear blends normal <-> zombie labelled zombie=lam.
        lam = np.where(rng.random(n) < 0.5, 1.0, rng.random(n)).astype(np.float32)[:, None]
        x = np.concatenate([X[i], (1 - lam) * X[a] + lam * X[b]])
        y = np.concatenate([Y[i], (1 - lam) * Y[a] + lam * Y[b]])
        dp = (P[a] - P[b] + 0.5) % 1 - 0.5
        p = np.concatenate([P[i], (P[b] + (1 - lam[:, 0]) * dp) % 1])
        return (torch.from_numpy(t).to(dev) for t in (x, y, p.astype(np.float32)))

    @torch.no_grad()
    def evaluate(name):
        net.eval()
        x, y, p = (torch.from_numpy(a[val[name]]).to(dev) for a in (X, Y, P))
        e = (net(x, p) - net.norm_y(y)) ** 2
        net.train()
        return e.mean().item(), "  ".join(f"{g} {e[:, a:b].mean().item():.3f}" for g, (a, b) in OUT_GROUPS.items())

    opt = torch.optim.Adam(net.parameters(), lr=args.lr)
    sched = torch.optim.lr_scheduler.LambdaLR(
        opt, lambda s: min(1, s / 300) * (0.02 + 0.98 * 0.5 * (1 + math.cos(math.pi * s / args.steps))))
    for n in val:
        print(f"step 0 {n}: %.4f | %s" % evaluate(n), flush=True)
    t0, run = time.time(), 0.0
    for step in range(1, args.steps + 1):
        x, y, p = batch()
        loss = ((net(x, p, args.dropout) - net.norm_y(y)) ** 2).mean()
        opt.zero_grad(set_to_none=True)
        loss.backward()
        opt.step()
        sched.step()
        if step % 100 == 0:
            run = loss.item()
        if step % max(1, args.steps // 10) == 0:
            print(f"step {step} ({time.time() - t0:.0f}s) train {run:.4f}", flush=True)
            for n in val:
                print(f"   {n}: %.4f | %s" % evaluate(n), flush=True)
            export(net, args.out)
