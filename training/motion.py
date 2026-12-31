"""BVH loading, forward kinematics, retargeting and automatic phase labelling."""
import re

import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.signal import butter, hilbert, sosfiltfilt
from scipy.spatial.transform import Rotation

# Skeleton used by the original PFNN network (31 joints, CMU naming).
JOINTS = [
    "Hips", "LHipJoint", "LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase",
    "RHipJoint", "RightUpLeg", "RightLeg", "RightFoot", "RightToeBase",
    "LowerBack", "Spine", "Spine1", "Neck", "Neck1", "Head",
    "LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand", "LeftFingerBase", "LeftHandIndex1", "LThumb",
    "RightShoulder", "RightArm", "RightForeArm", "RightHand", "RightFingerBase", "RightHandIndex1", "RThumb",
]
MIRROR = [0, 6, 7, 8, 9, 10, 1, 2, 3, 4, 5, 11, 12, 13, 14, 15, 16,
          24, 25, 26, 27, 28, 29, 30, 17, 18, 19, 20, 21, 22, 23]
SHOULDER_L, SHOULDER_R, HIP_L, HIP_R = 18, 25, 2, 7
FEET_L, FEET_R = [4, 5], [9, 10]  # ankle, toe
HEAD = 16
FLAT_FOOT = np.array([0.0, -4.8, 12.45])  # measured on planted feet of the original data: ankle 7.5 cm, toe 2.7 cm
TO_CM = 5.6444  # original BVH units -> cm


class Bvh:
    def __init__(self, path):
        with open(path) as f:
            header, motion = f.read().split("MOTION", 1)
        self.names, self.parents, self.offsets, self.orders, self.has_pos = [], [], [], [], []
        stack, current, in_end = [], -1, False
        for line in header.splitlines():
            tok = line.split()
            if not tok:
                continue
            if tok[0] in ("ROOT", "JOINT"):
                self.names.append(tok[1])
                self.parents.append(current)
                self.offsets.append(np.zeros(3))
                stack.append(current)
                current = len(self.names) - 1
            elif tok[0] == "End":
                in_end = True
            elif tok[0] == "OFFSET" and not in_end:
                self.offsets[current] = np.array(tok[1:4], float)
            elif tok[0] == "CHANNELS":
                ch = tok[2:]
                self.has_pos.append(len(ch) == 6)
                self.orders.append("".join(c[0] for c in ch if c.endswith("rotation")))
            elif tok[0] == "}":
                if in_end:
                    in_end = False
                else:
                    current = stack.pop()
        self.offsets = np.array(self.offsets)
        m = re.match(r"\s*Frames:\s*(\d+)\s*Frame Time:\s*([\d.]+)", motion)
        self.frametime = float(m.group(2))
        self.data = np.fromstring(motion[m.end():], sep=" ").reshape(int(m.group(1)), -1)

    def fk(self, scale=1.0, frames=slice(None)):
        """Global joint positions (F,J,3) and rotation matrices (F,J,3,3)."""
        data = self.data[frames]
        F, J = len(data), len(self.names)
        pos, rot, c = np.zeros((F, J, 3)), np.zeros((F, J, 3, 3)), 0
        for j, p in enumerate(self.parents):
            local = np.broadcast_to(self.offsets[j], (F, 3))
            if self.has_pos[j]:
                local = data[:, c:c + 3] if p < 0 else local
                c += 3
            r = Rotation.from_euler(self.orders[j].upper(), data[:, c:c + 3], degrees=True).as_matrix()
            c += 3
            if p < 0:
                pos[:, j], rot[:, j] = local, r
            else:
                pos[:, j] = pos[:, p] + np.einsum("fab,fb->fa", rot[:, p], local)
                rot[:, j] = rot[:, p] @ r
        return pos * scale, rot


def align(a, b):
    """Shortest-arc rotation matrix taking direction a onto direction b."""
    a, b = a / np.linalg.norm(a), b / np.linalg.norm(b)
    axis, w = np.cross(a, b), 1.0 + a @ b
    return Rotation.from_quat([*axis, w]).as_matrix()


# target joint -> source joint, for the two supported source rigs. Joints that do
# not exist in the source simply follow the closest one that does.
STYLE100_MAP = [
    "Hips", "Hips", "LeftHip", "LeftKnee", "LeftAnkle", "LeftToe",
    "Hips", "RightHip", "RightKnee", "RightAnkle", "RightToe",
    "Chest", "Chest3", "Chest4", "Neck", "Neck", "Head",
    "LeftCollar", "LeftShoulder", "LeftElbow", "LeftWrist", "LeftWrist", "LeftWrist", "LeftWrist",
    "RightCollar", "RightShoulder", "RightElbow", "RightWrist", "RightWrist", "RightWrist", "RightWrist",
]
MIXAMO_MAP = [
    "Hips", "Hips", "LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase",
    "Hips", "RightUpLeg", "RightLeg", "RightFoot", "RightToeBase",
    "Spine", "Spine1", "Spine2", "Neck", "Neck", "Head",
    "LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand", "LeftHand", "LeftHand", "LeftHand",
    "RightShoulder", "RightArm", "RightForeArm", "RightHand", "RightHand", "RightHand", "RightHand",
]


def retarget(pos, rot, names, rest, target, joint_map):
    """Retarget T-pose-based global motion to the PFNN skeleton.

    pos/rot: source globals in cm; `rot` must be identity in the source T-pose.
    rest: (J,3) source T-pose joint positions. target: a Bvh with the PFNN skeleton.
    """
    src = [names.index(n) for n in joint_map]
    offs = target.offsets * TO_CM
    leg = lambda up, kn, an, r: np.linalg.norm(r[kn] - r[up]) + np.linalg.norm(r[an] - r[kn])
    trest = np.zeros((31, 3))
    for j in range(1, 31):
        trest[j] = trest[target.parents[j]] + offs[j]
    scale = leg(2, 3, 4, trest) / leg(src[2], src[3], src[4], rest)

    R = rot[:, src].copy()
    # The PFNN zero pose has splayed legs: line its leg bones up with the source's.
    for j, child in ((2, 3), (3, 4), (7, 8), (8, 9)):
        R[:, j] = R[:, j] @ align(trest[child] - trest[j], rest[src[child]] - rest[src[j]])
    # Feet are matched by their sole, not by the ankle->toe line: ankle joints sit at
    # very different heights in each rig. FLAT_FOOT is that line in a planted PFNN foot.
    for j in (4, 9):
        R[:, j] = R[:, j] @ align(trest[j + 1] - trest[j], FLAT_FOOT)

    P = np.zeros((len(pos), 31, 3))
    P[:, 0] = pos[:, src[0]] * scale
    # Different hip construction: match the height of the hip sockets, not of the root.
    P[:, 0, 1] += (rest[src[2]] - rest[src[0]])[1] * scale - trest[2][1]
    for j in range(1, 31):
        p = target.parents[j]
        P[:, j] = P[:, p] + np.einsum("fab,b->fa", R[:, p], offs[j])
    return P, R


def loop(pos, rot, root, seconds, fps=60):
    """Repeat a short looping clip, continuing its root translation and heading."""
    copies = int(np.ceil(seconds * fps / len(pos)))
    heading = lambda f: np.arctan2(rot[f, root, 0, 2], rot[f, root, 2, 2])
    turn = Rotation.from_euler("y", heading(-1) - heading(0)).as_matrix() if copies > 1 else np.eye(3)
    P, R, p, r = [pos], [rot], pos, rot
    for _ in range(copies - 1):
        # The next copy starts one frame of motion after the end of the previous one.
        base = p[-1, root] + (p[-1, root] - p[-2, root])
        r = turn @ r
        q = (p - p[0, root]) @ turn.T + base
        q[..., 1] = p[..., 1]
        p = q
        P.append(p)
        R.append(r)
    return np.concatenate(P), np.concatenate(R)


def mirror(pos, rot):
    m = np.array([-1.0, 1.0, 1.0])
    return pos[:, MIRROR] * m, rot[:, MIRROR] * m[:, None] * m[None, :]


def arcs(a, b):
    """Batched shortest-arc rotations taking directions a onto b."""
    a, b = (v / np.linalg.norm(v, axis=-1, keepdims=True) for v in (a, b))
    return Rotation.from_quat(np.concatenate([np.cross(a, b), 1 + (a * b).sum(-1, keepdims=True)], -1)).as_matrix()


def drape(pos, rot, height):
    """Adapt flat-ground motion to terrain height(xz): feet follow the ground below them,
    the body follows the ground below the root and the legs are re-aimed in between."""
    at = lambda j: height(pos[:, j][:, [0, 2]])
    body = at(0)
    p, r = pos.copy(), rot.copy()
    p[..., 1] += body[:, None]
    lowest = body
    for hip, knee, ankle, toe in ((2, 3, 4, 5), (7, 8, 9, 10)):
        ha, ht = at(ankle), at(toe)
        lowest = np.minimum(lowest, ha)
        p[:, knee, 1] = pos[:, knee, 1] + 0.5 * (body + ha)
        p[:, ankle, 1], p[:, toe, 1] = pos[:, ankle, 1] + ha, pos[:, toe, 1] + ht
    # Lower the body towards the lower foot, otherwise that leg would have to stretch.
    drop = gaussian_filter1d(0.6 * (body - lowest), 8)[:, None]
    legs = [3, 4, 5, 8, 9, 10]
    p[:, [j for j in range(31) if j not in legs], 1] -= drop
    p[:, [3, 8], 1] -= 0.5 * drop
    for chain in ((2, 3, 4, 5), (7, 8, 9, 10)):
        for a, b in zip(chain, chain[1:]):
            r[:, a] = arcs(pos[:, b] - pos[:, a], p[:, b] - p[:, a]) @ rot[:, a]
        r[:, chain[3]] = r[:, chain[2]] @ np.swapaxes(rot[:, chain[2]], 1, 2) @ rot[:, chain[3]]
    return p, r


def auto_phase(pos, fps=60.0, idle_rate=0.5):
    """Phase in [0,1) from foot speeds, valid for any walking direction.

    The swinging foot is the fast one, so (left - right) foot speed oscillates once
    per gait cycle; its analytic signal gives the phase. Offset calibrated against
    the hand labels of the original dataset (see check_phase.py).
    """
    feet = pos[:, [4, 5, 9, 10]]
    speed = np.linalg.norm(np.gradient(feet, axis=0), axis=-1) * fps
    sig = speed[:, :2].mean(1) - speed[:, 2:].mean(1)
    sos = butter(2, [0.25, 3.5], "bandpass", fs=fps, output="sos")
    z = hilbert(sosfiltfilt(sos, sig))
    ph = np.unwrap(np.angle(z)) / (2 * np.pi)
    ph = np.maximum.accumulate(ph)
    rate = gaussian_filter1d(np.gradient(ph) * fps, 6)
    amp = gaussian_filter1d(np.abs(z), 20)
    moving = np.clip((amp - 8.0) / 15.0, 0, 1)
    # Integrate a rate that falls back to a slow constant tick when standing still,
    # then pull it to the measured phase wherever there is a real gait.
    out = np.empty(len(ph))
    out[0] = ph[0]
    for i in range(1, len(ph)):
        nxt = out[i - 1] + (moving[i] * np.clip(rate[i], 0.2, 3) + (1 - moving[i]) * idle_rate) / fps
        err = (ph[i] - nxt + 0.5) % 1.0 - 0.5
        out[i] = max(out[i - 1], nxt + 0.2 * moving[i] * err)
    return (out + PHASE_OFFSET) % 1.0, moving


PHASE_OFFSET = 0.20
