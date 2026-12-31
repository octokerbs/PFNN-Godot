"""Original (untouched) network on the rebuilt dataset: proves every convention matches."""
import sys

import numpy as np
import torch

from pfnn import OUT_GROUPS, PFNN

data, folder = sys.argv[1:3]
X, Y, P, D = (np.load(f"{data}/{k}.npy", mmap_mode="r") for k in "XYPD")
net = PFNN(folder).eval()
mean = torch.tensor(np.array(Y[::50])).mean(0)
print(f"{'normalised MSE':16s}" + "".join(f"{g:>11s}" for g in OUT_GROUPS))
for d, name in enumerate(("flat", "terrain", "zombie")):
    i = np.sort(np.random.RandomState(0).choice(np.flatnonzero(D == d), 8000, replace=False))
    x, y, p = (torch.tensor(np.array(a[i])) for a in (X, Y, P))
    if d == 2:
        x[:, 342:] = 0
    with torch.no_grad():
        for label, e in ((name, net(x, p) - net.norm_y(y)), ("  predict mean", net.norm_y(mean) - net.norm_y(y))):
            print(f"{label:16s}" + "".join(f"{(e[:, a:b] ** 2).mean():11.4f}" for a, b in OUT_GROUPS.values()))
