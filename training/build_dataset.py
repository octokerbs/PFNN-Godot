"""Build the training arrays: original PFNN mocap + zombie mocap, same 354 -> 311 layout.

  python build_dataset.py --pfnn <pfnn dir> --style100 <100STYLE dir> --out data [--mixamo <dir made by tools/export_mixamo.gd>]

Input  (354): the 342 inputs of the original network + 12 samples of the new `zombie` gait.
Output (311): unchanged.
"""
import argparse
import csv
import glob
import json
import os
from multiprocessing import Pool

import numpy as np
from scipy.ndimage import gaussian_filter1d, map_coordinates
from scipy.spatial.transform import Rotation

import motion
from motion import FEET_L, FEET_R, HEAD, HIP_L, HIP_R, SHOULDER_L, SHOULDER_R

WINDOW, FOOT_VEL, HEEL_H, TOE_H = 60, 0.02, 5.0, 4.0
JUMPY = ("LocomotionFlat12_000", "NewCaptures03_", "NewCaptures04_000")
FLAT = ("LocomotionFlat", "NewCaptures01_000", "NewCaptures02_000", "WalkingUpSteps09_000", "WalkingUpSteps10_000", "WalkingUpSteps11_000")
PATCHES = None


def clip_type(name):
    if any(k in name for k in JUMPY):
        return "jumpy"
    if "WalkingUpSteps06_000" in name:
        return "beam"
    return "flat" if any(k in name for k in FLAT) else "rocky"


def yaw_matrix(yaw):
    c, s, z, o = np.cos(yaw), np.sin(yaw), np.zeros_like(yaw), np.ones_like(yaw)
    return np.stack([c, z, s, z, o, z, -s, z, c], -1).reshape(-1, 3, 3)


def root_frames(pos):
    across = pos[:, SHOULDER_L] - pos[:, SHOULDER_R] + pos[:, HIP_L] - pos[:, HIP_R]
    across /= np.linalg.norm(across, axis=-1, keepdims=True)
    fwd = gaussian_filter1d(np.cross(across, [0, 1, 0]), 20, axis=0, mode="nearest")
    fwd /= np.linalg.norm(fwd, axis=-1, keepdims=True)
    return fwd, yaw_matrix(-np.arctan2(fwd[:, 0], fwd[:, 2]))  # world -> root


def contacts(pos, feet):
    return (np.diff(pos[:, feet], axis=0) ** 2).sum(-1) < FOOT_VEL


def features(pos, rot, phase, gait, zombie):
    """Per-frame network inputs/outputs (heights are appended later)."""
    fwd, to_root = root_frames(pos)
    root = pos[:, 0]
    local = pos - root[:, None] * [1, 0, 1]
    lp = np.einsum("fab,fjb->fja", to_root[:-1], local[:-1])
    lv = np.einsum("fab,fjb->fja", to_root[:-1], pos[1:] - pos[:-1])
    lr = Rotation.from_matrix((to_root[:-1, None] @ rot[:-1]).reshape(-1, 3, 3)).as_rotvec().reshape(-1, 31, 3) / 2
    yaw = np.arctan2(fwd[:, 0], fwd[:, 2])
    dyaw = (np.diff(yaw) + np.pi) % (2 * np.pi) - np.pi
    dphase = np.diff(phase)
    dphase[dphase < 0] += 1
    feet = np.concatenate([contacts(pos, FEET_L), contacts(pos, FEET_R)], -1)

    i = np.arange(WINDOW, len(pos) - WINDOW - 1)
    past = i[:, None] + np.arange(-WINDOW, WINDOW, 10)
    nxt = i[:, None] + 1 + np.arange(0, WINDOW, 10)
    rel = lambda w, base: np.einsum("fab,fkb->fka", to_root[base], root[w] - root[base][:, None])
    dirs = lambda w, base: np.einsum("fab,fkb->fka", to_root[base], fwd[w])
    rp, rd, np_, nd = rel(past, i), dirs(past, i), rel(nxt, i + 1), dirs(nxt, i + 1)
    n = len(i)
    X = np.concatenate([rp[..., 0], rp[..., 2], rd[..., 0], rd[..., 2],
                        gait[past].transpose(0, 2, 1).reshape(n, -1),
                        lp[i - 1].reshape(n, -1), lv[i - 1].reshape(n, -1)], -1)
    Y = np.concatenate([lv[i, 0][:, [0, 2]], -dyaw[i, None], dphase[i, None], feet[i],
                        np_[..., 0], np_[..., 2], nd[..., 0], nd[..., 2],
                        lp[i].reshape(n, -1), lv[i].reshape(n, -1), lr[i].reshape(n, -1)], -1)
    return i, X.astype(np.float32), Y.astype(np.float32), zombie[past].astype(np.float32)


# ---------------------------------------------------------------- terrain fitting

def make_patches(pfnn, count=5000, size=128):
    """Random rotated/mirrored 128x128 windows of the original heightmaps."""
    rng, out = np.random.RandomState(2), []
    maps = [np.loadtxt(f) for f in sorted(glob.glob(pfnn + "/data/heightmaps/*_smooth.txt"))]
    prob = np.array([m.size for m in maps], float)
    g = np.stack(np.meshgrid(*[np.arange(size) - size / 2] * 2, indexing="ij"), -1)
    while len(out) < count:
        m = maps[rng.choice(len(maps), p=prob / prob.sum())]
        a = rng.uniform(-np.pi, np.pi)
        r = np.array([[np.cos(a), -np.sin(a)], [np.sin(a), np.cos(a)]]) * [1, rng.choice([-1, 1])]
        c = g @ r.T + rng.uniform([0, 0], m.shape)
        p = map_coordinates(m, [c[..., 0], c[..., 1]], order=1, mode="reflect")
        p -= p.mean()
        if np.abs(p).max() <= 50:
            out.append(p.astype(np.float32))
    return np.array(out)


def sample(P, xz, hscale=3.937007874, vscale=3.0):
    c = xz / hscale + P.shape[1] // 2
    f = np.clip(np.floor(c).astype(int), 0, P.shape[1] - 2)
    a = np.clip(c - f, 0, 1).astype(np.float32)
    x, y = f[:, 0], f[:, 1]
    return vscale * ((1 - a[:, 1]) * ((1 - a[:, 0]) * P[:, x, y] + a[:, 0] * P[:, x + 1, y])
                     + a[:, 1] * ((1 - a[:, 0]) * P[:, x, y + 1] + a[:, 0] * P[:, x + 1, y + 1]))


def fit_heights(pos, kind, nsamples, rng):
    """Terrain under one gait cycle: list of functions xz -> height."""
    cl, cr = contacts(pos, FEET_L), contacts(pos, FEET_R)
    down = np.concatenate([cl, cr], -1)
    down = np.concatenate([down, down[-1:]])
    feet = pos[:, FEET_L + FEET_R] - np.array([HEEL_H, TOE_H] * 2)[:, None] * [0, 1, 0]
    dn, up = feet[down], feet[~down]
    if len(dn) == 0:
        return [lambda p: np.zeros(len(p))]
    ymean = dn[:, 1].mean()
    if kind == "flat":
        return [lambda p: np.full(len(p), ymean)]
    center = dn[:, [0, 2]].mean(0)
    s = slice(None, None, max(1, len(dn) // 60))
    u = slice(None, None, max(1, len(up) // 60))
    td = sample(PATCHES, dn[s][:, [0, 2]] - center)
    tm = td.mean(1, keepdims=True)
    tu = sample(PATCHES, up[u][:, [0, 2]] - center) - tm
    fu = up[u][:, 1] - ymean
    err = 0.1 * ((td - tm - (dn[s][:, 1] - ymean)) ** 2).mean(1) + (np.maximum(tu - fu, 0) ** 2).mean(1)
    if kind == "jumpy":
        err += (np.maximum(fu - 5.0 - tu, 0) ** 2).mean(1)
    if kind == "beam":
        c = pos[::4, 0][:, [0, 2]]
        o = c + rng.normal(size=c.shape) * 50
        far = (np.linalg.norm(o[:, None] - c[None], axis=-1) > 15).all(1)
        if far.any():
            err += (np.maximum(sample(PATCHES, o[far] - center) - sample(PATCHES, c[far] - center) + 40, 0) ** 2).mean(1)
    fns = []
    X = dn[s][:, [0, 2]]
    D = np.linalg.norm(X[:, None] - X[None], axis=-1)
    eps = 1 / max(D.mean(), 1e-3)
    for k in np.argsort(err)[:nsamples]:
        patch, off = PATCHES[k:k + 1], ymean - tm[k, 0]
        base = lambda p, patch=patch, off=off: sample(patch, p - center)[0] + off
        # Linear RBF residual so the terrain passes through the foot contacts.
        w = np.linalg.solve(eps * D - 0.1 * np.eye(len(D)), dn[s][:, 1] - base(X))
        fns.append(lambda p, base=base, w=w: base(p) + (eps * np.linalg.norm(p[:, None] - X[None], axis=-1)) @ w)
    return fns


def with_heights(pos, i, X, Y, Z, fns):
    fwd, to_root = root_frames(pos)
    right = np.stack([to_root[:, 0, 0], to_root[:, 0, 2]], -1)
    c = pos[:, 0][:, [0, 2]]
    w = i[:, None] + np.arange(-WINDOW, WINDOW, 10)
    lo, hi = w.min(), w.max() + 1
    for fn in fns:
        hr, hc, hl = (fn((c + d * right)[lo:hi])[w - lo] for d in (25.0, 0.0, -25.0))
        mean = hc.mean(1, keepdims=True)
        x, y = X.copy(), Y.copy()
        x[:, 121:120 + 93:3] -= mean
        y[:, 33:32 + 93:3] -= mean
        yield np.concatenate([x, hr - mean, hc - mean, hl - mean, Z], -1).astype(np.float32), y


# ---------------------------------------------------------------- clips

def original_clip(path):
    name = os.path.basename(path)[:-4]
    bvh = motion.Bvh(path)
    pos, rot = bvh.fk(motion.TO_CM, slice(None, None, 2))
    phase = np.loadtxt(path[:-4] + ".phase")[::2]
    g = np.loadtxt(path[:-4] + ".gait")[::2]
    gait = np.stack([g[:, 0], g[:, 1], g[:, 2] + g[:, 3], g[:, 4] + g[:, 6], g[:, 5], g[:, 7]], -1)
    kind = clip_type(name)
    if kind == "flat":
        gait[:, 3] = 1 - np.clip((pos[:, HEAD, 1] - 80) / 50, 0, 1)
    i, X, Y, Z = features(pos, rot, phase, gait, np.zeros(len(pos)))
    rng, out = np.random.RandomState(0), []
    steps = [l.split() for l in open(path[:-4] + "_footsteps.txt") if l.strip()]
    for cur, nxt in zip(steps, steps[1:]):
        if cur[-1].endswith("*") or nxt[-1].endswith("*") or len(nxt) < 2:
            continue
        a, b = int(cur[0]) // 2 - WINDOW, int(nxt[0]) // 2 - WINDOW
        if a < 0 or b >= len(X):
            continue
        s = slice(a, b + 1)
        fns = fit_heights(pos[a:b + 2 * WINDOW + 1], kind, 1 if kind == "flat" else 2, rng)
        p = np.concatenate([[0], phase[i[s]][1:-1], [1]])
        for x, y in with_heights(pos, i[s], X[s], Y[s], Z[s], fns):
            out.append((x, y, p, np.full(len(x), 0 if kind == "flat" else 1), np.zeros(len(x))))
    return name, [np.concatenate(v) for v in zip(*out)] if out else None


def zombie_gait(pos, running):
    speed = np.linalg.norm(np.gradient(gaussian_filter1d(pos[:, 0], 15, axis=0), axis=0)[:, [0, 2]], axis=-1) * 60
    move = np.clip((speed - 8) / 20, 0, 1)
    g = np.zeros((len(pos), 6))
    g[:, 0], g[:, 2 if running else 1] = 1 - move, move
    return g


def rolling_hills(rng):
    """Random smooth terrain (cm) with slopes of up to ~20 degrees."""
    a = rng.uniform(0, 2 * np.pi, 4)
    amp, wave = rng.uniform(0, 0.16, 3), rng.uniform(250, 900, 3) / (2 * np.pi)
    shift, tilt = rng.uniform(0, 2 * np.pi, 3), rng.uniform(0, 0.25)
    d = np.stack([np.cos(a), np.sin(a)], -1)
    return lambda xz: xz @ d[3] * tilt + sum(amp[k] * wave[k] * np.sin(xz @ d[k] / wave[k] + shift[k]) for k in range(3))


def zombie_clip(job):
    name, pos, rot, running = job
    rng, out = np.random.RandomState(len(pos)), []
    for tag, (p, r) in (("", (pos, rot)), ("_mirror", motion.mirror(pos, rot))):
        phase, _ = motion.auto_phase(p)
        gait, floor = zombie_gait(p, running), fit_heights(p, "flat", 1, None)[0](p[:1, 0])[0]
        # The mocap is all on flat ground: add versions of it draped over random hills.
        for h in [lambda xz: np.zeros(len(xz))] + [rolling_hills(rng) for _ in range(args.hills)]:
            pd, rd = motion.drape(p, r, h)
            i, X, Y, Z = features(pd, rd, phase, gait, np.ones(len(p)))
            x, y = next(with_heights(pd, i, X, Y, Z, [lambda xz: h(xz) + floor]))
            # Same final stretch held out in the clip and in its mirror, so nothing leaks.
            out.append((x, y, phase[i], np.full(len(x), 2), np.arange(len(x)) > 0.92 * len(x)))
    return name, [np.concatenate(v) for v in zip(*out)]


def zombie_jobs(args):
    target = motion.Bvh(args.pfnn + "/data/animations/LocomotionFlat01_000.bvh")
    jobs = []
    if args.style100:
        cuts = {r["STYLE_NAME"]: r for r in csv.DictReader(open(args.style100 + "/Frame_Cuts.csv"))}["Zombie"]
        for f in sorted(glob.glob(args.style100 + "/Zombie/*.bvh")):
            kind = f[:-4].rsplit("_", 1)[1]
            b = motion.Bvh(f)
            pos, rot = b.fk(1.0, slice(int(cuts[kind + "_START"]), int(cuts[kind + "_STOP"])))
            rest = np.zeros((len(b.names), 3))
            for j in range(1, len(rest)):
                rest[j] = rest[b.parents[j]] + b.offsets[j]
            jobs.append((f"100STYLE {kind}", *motion.retarget(pos, rot, b.names, rest, target, motion.STYLE100_MAP), kind in ("FR", "BR", "SR")))
    for f in sorted(glob.glob(args.mixamo + "/*.json")) if args.mixamo else []:
        z = json.load(open(f))
        pos, rest = np.array(z["pos"]) * 100, np.array(z["rest"]) * 100
        rot = np.array(z["rot"]).reshape(*pos.shape, 3)
        pos, rot = motion.loop(pos, rot, z["names"].index("Hips"), seconds=8)
        jobs.append((os.path.basename(f), *motion.retarget(pos, rot, z["names"], rest, target, motion.MIXAMO_MAP), "run" in f.lower()))
    return jobs


def init(patches, arguments):
    global PATCHES, args
    PATCHES, args = patches, arguments


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--pfnn", required=True)
    ap.add_argument("--style100")
    ap.add_argument("--mixamo")
    ap.add_argument("--out", default="data")
    ap.add_argument("--hills", type=int, default=3, help="hilly variants of each zombie clip")
    ap.add_argument("--workers", type=int, default=6)
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)
    clips = [f for f in sorted(glob.glob(args.pfnn + "/data/animations/*.bvh")) if "rest" not in f]
    clips.sort(key=os.path.getsize, reverse=True)
    results = []
    with Pool(args.workers, init, (make_patches(args.pfnn), args)) as pool:
        z = pool.map_async(zombie_clip, zombie_jobs(args))
        for name, r in pool.imap_unordered(original_clip, clips):
            print(f"{name:36s} {0 if r is None else len(r[0])}", flush=True)
            if r is not None:
                results.append(r)
        for name, r in z.get():
            print(f"{name:36s} {len(r[0])}")
            results.append(r)
    for k, v in zip("XYPDH", zip(*results)):
        a = np.concatenate(v)
        np.save(f"{args.out}/{k}.npy", a.astype(np.int8 if k in "DH" else np.float32))
        print(k, a.shape, "finite:", bool(np.isfinite(a).all()))
