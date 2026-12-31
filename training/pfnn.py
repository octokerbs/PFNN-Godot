"""PyTorch PFNN: weights are a cubic Catmull-Rom function of the phase (4 control points)."""
import numpy as np
import torch
import torch.nn.functional as F

J, N_IN, N_OUT, N_ZOMBIE = 31, 342, 311, 12
OUT_GROUPS = {
    "root vel": (0, 2), "root turn": (2, 3), "dphase": (3, 4), "contacts": (4, 8),
    "traj pos": (8, 20), "traj dir": (20, 32), "joint pos": (32, 125), "joint vel": (125, 218), "joint rot": (218, 311),
}


def phase_basis(p):
    """(B,4) blending weights of the control points at phase p in [0,1]."""
    s = (4 * p) % 4
    k = s.long() % 4
    m = s - s.floor()
    w = torch.stack([-0.5 * m**3 + m**2 - 0.5 * m, 1.5 * m**3 - 2.5 * m**2 + 1,
                     -1.5 * m**3 + 2 * m**2 + 0.5 * m, 0.5 * m**3 - 0.5 * m**2], -1)
    idx = (k[:, None] + torch.arange(-1, 3, device=p.device)) % 4
    return torch.zeros(len(p), 4, device=p.device).scatter_(1, idx, w)


class PFNN(torch.nn.Module):
    def __init__(self, folder):
        """Load the original network and widen its input with zero-initialised zombie channels."""
        super().__init__()
        z = np.load(folder + "/network.npz")
        W = [torch.tensor(z[f"L00{i}_W"]) for i in range(3)]
        b = [torch.tensor(z[f"L00{i}_b"]) for i in range(3, 6)]
        W[0] = torch.cat([W[0], torch.zeros(4, W[0].shape[1], N_ZOMBIE)], -1)
        self.W, self.b = torch.nn.ParameterList(W), torch.nn.ParameterList(b)
        load = lambda n: torch.tensor(np.fromfile(f"{folder}/{n}.bin", np.float32))
        xm, xs = load("Xmean"), load("Xstd")
        # Same scale as the other gait channels, no offset: zombie=0 is exactly the original input.
        self.register_buffer("Xmean", torch.cat([xm, torch.zeros(N_ZOMBIE)]))
        self.register_buffer("Xstd", torch.cat([xs, xs[48].repeat(N_ZOMBIE)]))
        self.register_buffer("Ymean", load("Ymean"))
        self.register_buffer("Ystd", load("Ystd"))

    def forward(self, x, p, drop=0.0):
        """Normalised output for raw input x."""
        h, c = (x - self.Xmean) / self.Xstd, phase_basis(p)
        for l in range(3):
            h = F.dropout(h, drop, self.training)
            # Blending the 4 outputs equals blending the 4 weight matrices, but is much cheaper.
            h = torch.einsum("bk,kbo->bo", c, h @ self.W[l].transpose(1, 2)) + c @ self.b[l]
            if l < 2:
                h = F.elu(h)
        return h

    def norm_y(self, y):
        return (y - self.Ymean) / self.Ystd
