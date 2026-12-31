"""Validate auto_phase() against the hand-labelled phases of the original dataset."""
import sys

import numpy as np

import motion

base = sys.argv[1] + "/data/animations/"
for clip in ["LocomotionFlat01_000", "LocomotionFlat02_000", "LocomotionFlat04_000", "LocomotionFlat08_000",
             "NewCaptures01_000", "NewCaptures05_000"]:
    b = motion.Bvh(base + clip + ".bvh")
    pos, _ = b.fk(motion.TO_CM, slice(None, None, 2))
    truth = np.loadtxt(base + clip + ".phase")[::2]
    est, moving = motion.auto_phase(pos)
    ok = (moving > 0.99) & (truth > 0) & (truth < 1)
    d = np.exp(2j * np.pi * (truth - est)[ok])
    mean = np.angle(d.mean()) / (2 * np.pi)
    err = np.abs(np.angle(d * np.exp(-2j * np.pi * mean))) / (2 * np.pi)
    print(f"{clip}: residual offset {mean:+.3f}  |err| median {np.median(err):.3f}  p90 {np.quantile(err, .9):.3f}  used {ok.mean():.0%}")
