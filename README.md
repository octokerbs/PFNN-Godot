<div align="center">

  # 🕹️ Phase-Functioned Neural Network for Character Control in Godot

Developed as part of a Deep Learning course at **FCEN, University of Buenos Aires (UBA)**.  
A [Phase-Functioned Neural Network](https://theorangeduck.com/page/phase-functioned-neural-networks-character-control) (Holden et al., SIGGRAPH 2017) running in **Godot**, fine-tuned with zombie motion capture.
</div>

The character is not playing animation clips: every 1/60 s the network looks at the trajectory, the ground and the
previous pose, and predicts the next pose and the root motion. We extended it with a `zombie` input that goes
**continuously from human (0) to zombie (1)**.

![Five blend values with the same controls](docs/blend.gif)

## ▶️ Running it
You need [Godot 4.4+ (.NET)](https://godotengine.org/download), the .NET SDK (8 or later) and Git LFS.

```
git lfs pull        # character model
```
Open the project in Godot and press Play (F5). The first import takes a minute; Godot 4.4.1 occasionally crashes during
it (in its font importer), in which case just open the project again.

| | |
|---|---|
| WASD / arrows / left stick | move |
| Shift / right trigger | run |
| C, Space | crouch, jump |
| **Q / E, slider, Z** | **less / more zombie, toggle** |
| Click, right click, wheel | capture mouse, face the camera direction, zoom |
| T | show the trajectory the network sees |

To use it in another scene, instance `assets/character/pfnn_character.tscn`, and set `DesiredVelocity`, `Running`,
`Crouching` and `Zombie` from your own script (see `PlayerBrain.cs` and `ZombieBrain.cs`). Ground is anything on
physics layer 1; box-shaped `StaticBody3D`s in the group `pfnn_obstacle` are avoided. When exporting the game add
`*.bin` to the export filter of non-resource files.

## 🧠 How it works
| | |
|---|---|
| `PfnnNetwork.cs` | Inference in plain C# (about 0.2 ms, no native Eigen library) |
| `PfnnCharacter.cs` | Trajectory prediction, network input/output, phase. Port of Holden's runtime |
| `PfnnSkeleton.cs` | Retargets the 31 predicted joints to a Mixamo rig by *global orientation*, plus foot IK |
| `Demo.cs`, `PlayerBrain.cs`, `ZombieBrain.cs`, `Terrain.cs` | Demo |

All in `assets/scripts/Pfnn`. We use the **original** network and not Unity's "Adam" one because only the original has
public training data, which is what allows mixing it with new motion. It also shares Godot's axis convention.

### Training
1. **Original data**: Holden's mocap, terrain-fitted as in the paper.
2. **Zombie data**: the *Zombie* style of [100STYLE](https://www.ianxmason.com/100style/) (walk, run, strafe, backwards,
   turns, idle), retargeted to the PFNN skeleton and mirrored. The phase is labelled automatically from foot speeds; against
   the hand-made labels of the original data the median error is 2–3 % of a cycle. As it was all captured on flat ground, we
   also drape it over random hills.
3. **Blends**: linear interpolations between a zombie frame and a normal frame with the same phase and a similar
   trajectory, labelled with the blend factor, so in-between values are learned and not extrapolated.
4. The first layer gets 12 new inputs (the `zombie` gait along the trajectory) initialised to zero, so training starts from
   exactly the original network. Batches are half original data, so it does not forget.

| Normalised error (MSE) | original network | ours |
|---|---|---|
| original mocap | 0.176 | **0.175** |
| zombie, frames never seen in training | 0.412 | **0.067** |

In the closed-loop tests in Godot the supporting foot slides about 10 cm/s at most, and 1–3 cm/s when walking on flat ground.

```
cd training
pip install -r requirements.txt
python download_data.py data/raw
python build_dataset.py --pfnn data/raw/pfnn --style100 data/raw/100STYLE --out data
python train.py --data data --pfnn data/raw/pfnn/demo/network/pfnn --out ../assets/network/pfnn_zombie.bin
```
It takes about ten minutes on an Apple M4, besides the download. `check_dataset.py` and `check_phase.py` validate the data.

**Adding Mixamo animations**: put the FBX files (downloaded *with skin*, "In Place" unchecked) in `res://mixamo`, let Godot
import them, and
```
godot --headless --path . -s tools/export_mixamo.gd -- res://mixamo training/data/mixamo
```
then add `--mixamo data/mixamo` to `build_dataset.py`.

## 🧪 Tests
```
godot --headless --fixed-fps 60 --path . res://tests/pfnn_test.tscn   # 15 scenarios: speed, pose, foot sliding...
godot --path . res://tests/showcase.tscn                              # five blend values side by side
```

## 📌 Limitations
- Running tops out around 2 m/s. So does the original network: its mocap jogs at 1.4 m/s (median).
- Zombie motion on slopes is synthetic, there is no real capture of it.
- Feet graze sharp step edges: the training terrain is smooth.
- Fingers are not animated (the network does not predict them).
- The first port (`assets/scripts/Character`, `DeepLearning`, `Libraries`, the Adam weights and the `Eigen` binaries) is
  no longer used and is kept only for reference.

## 📚 Credits
- [Holden, Komura, Saito: Phase-Functioned Neural Networks for Character Control](https://theorangeduck.com/page/phase-functioned-neural-networks-character-control). Its code, data and weights, from which ours derive, are free for **academic and non-commercial** use only.
- [Mason, Starke, Komura: Real-Time Style Modelling of Human Locomotion via Feature-Wise Transformations and Local Motion Phases](https://zenodo.org/records/8127870) (100STYLE, CC BY 4.0).
- [AI4Animation](https://github.com/sebastianstarke/AI4Animation/tree/master/AI4Animation/SIGGRAPH_2017), the Unity version the project started from. Character model from Mixamo.
