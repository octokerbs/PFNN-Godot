using System;
using Godot;

namespace Pfnn;

/// <summary>
/// Puts the pose of the network's 31-joint skeleton on a Mixamo rig.
///
/// Bones are matched by global orientation: for each bone we precompute the constant C that turns
/// the joint's rotation R into the bone's, G = R * C, so that both point the same way whatever the
/// local axes, rest pose or proportions of the rig are. A two-bone IK then plants the feet.
/// </summary>
public sealed class PfnnSkeleton
{
	private static readonly (string bone, int joint)[] Map =
	{
		("Hips", 0), ("Spine", 11), ("Spine1", 12), ("Spine2", 13), ("Neck", 15), ("Head", 16),
		("LeftShoulder", 17), ("LeftArm", 18), ("LeftForeArm", 19), ("LeftHand", 20),
		("RightShoulder", 24), ("RightArm", 25), ("RightForeArm", 26), ("RightHand", 27),
		("LeftUpLeg", 2), ("LeftLeg", 3), ("LeftFoot", 4), ("LeftToeBase", 5),
		("RightUpLeg", 7), ("RightLeg", 8), ("RightFoot", 9), ("RightToeBase", 10),
	};

	// Geometry of the training skeleton (cm): bone directions in its zero pose.
	private static readonly Vector3 HipSocket = new Vector3(0.0288f, -1.7946f, 0.8393f) * 5.6444f;
	private static readonly Vector3 FlatFoot = new(0f, -4.8f, 12.45f); // ankle -> toe of a planted foot
	private const float SocketHeight = 40.4f + 42.3f + 7.5f;           // hip socket over ground, legs straight
	private const float LockContact = 0.6f, UnlockContact = 0.35f, UnlockSpeed = 0.075f, MaxLockDistance = 0.25f, SwingClearance = 0.03f;

	private sealed class Leg
	{
		public int Thigh, Shin, Foot, Toe, Contact;
		public float AnkleHeight, ToeHeight, Lock;
		public Vector3 Planted, LastToe;
	}

	private readonly Skeleton3D _skeleton;
	private readonly int[] _joint, _parent;
	private readonly Basis[] _correction;
	private readonly Transform3D[] _rest, _global;
	private readonly Vector3 _socketOffset;
	private readonly float _heightScale;
	private readonly int _hips;
	private readonly Leg[] _legs;

	public PfnnSkeleton(Skeleton3D skeleton)
	{
		_skeleton = skeleton;
		int n = skeleton.GetBoneCount();
		(_joint, _parent, _correction) = (new int[n], new int[n], new Basis[n]);
		(_rest, _global) = (new Transform3D[n], new Transform3D[n]);
		Array.Fill(_joint, -1);
		for (int b = 0; b < n; b++)
		{
			_parent[b] = skeleton.GetBoneParent(b);
			if (_parent[b] >= b) throw new InvalidOperationException("bones must be sorted parents first");
			_rest[b] = skeleton.GetBoneRest(b);
			// The network does not animate fingers: a slight curl looks better than flat T-pose hands.
			string name = skeleton.GetBoneName(b);
			if (name.Contains("Hand") && (name.Contains("Index") || name.Contains("Middle") || name.Contains("Ring") || name.Contains("Pinky")))
			{
				_rest[b].Basis *= new Basis(Vector3.Right, 0.3f);
				skeleton.SetBonePoseRotation(b, _rest[b].Basis.GetRotationQuaternion());
			}
		}
		foreach (var (bone, joint) in Map)
		{
			int b = Bone(bone);
			_joint[b] = joint;
			_correction[b] = Alignment(bone) * skeleton.GetBoneGlobalRest(b).Basis.Orthonormalized();
		}
		_hips = Bone("Hips");
		var socket = (Rest("LeftUpLeg") + Rest("RightUpLeg")) * 0.5f;
		_socketOffset = HipSocket / 100f - (socket - Rest("Hips"));
		_heightScale = socket.Y / (SocketHeight / 100f);
		_legs = new[] { MakeLeg("Left", 1), MakeLeg("Right", 3) };
	}

	public Vector3 BonePosition(string name) => _skeleton.GlobalTransform * _global[Bone(name)].Origin;

	/// <summary>Foot lock state, for debugging: (left, right).</summary>
	public (float, float) Locks => (_legs[0].Lock, _legs[1].Lock);

	private Leg MakeLeg(string side, int contact) => new()
	{
		Thigh = Bone(side + "UpLeg"), Shin = Bone(side + "Leg"), Foot = Bone(side + "Foot"), Toe = Bone(side + "ToeBase"),
		Contact = contact, AnkleHeight = Rest(side + "Foot").Y, ToeHeight = Rest(side + "ToeBase").Y,
	};

	private int Bone(string name)
	{
		int b = _skeleton.FindBone("mixamorig_" + name);
		if (b < 0) b = _skeleton.FindBone(name);
		return b >= 0 ? b : throw new InvalidOperationException($"Mixamo bone '{name}' not found in {_skeleton.GetPath()}");
	}

	private Vector3 Rest(string name) => _skeleton.GetBoneGlobalRest(Bone(name)).Origin;

	/// <summary>Rotation from the rig's rest bone direction to the network's zero-pose direction.</summary>
	private Basis Alignment(string bone) => bone switch
	{
		"LeftUpLeg" => Arc(Rest("LeftLeg") - Rest(bone), new(2.44811f, -6.72613f, 0f)),
		"LeftLeg" => Arc(Rest("LeftFoot") - Rest(bone), new(2.5622f, -7.03959f, 0f)),
		"LeftFoot" => Arc(FlatFoot, new(0.15764f, -0.43311f, 2.32255f)),
		"RightUpLeg" => Arc(Rest("RightLeg") - Rest(bone), new(-2.54253f, -6.98555f, 0f)),
		"RightLeg" => Arc(Rest("RightFoot") - Rest(bone), new(-2.56826f, -7.05623f, 0f)),
		"RightFoot" => Arc(FlatFoot, new(-0.16473f, -0.45259f, 2.36315f)),
		"LeftArm" => Arc(Rest("LeftForeArm") - Rest(bone), Vector3.Right),
		"LeftForeArm" => Arc(Rest("LeftHand") - Rest(bone), Vector3.Right),
		"RightArm" => Arc(Rest("RightForeArm") - Rest(bone), Vector3.Left),
		"RightForeArm" => Arc(Rest("RightHand") - Rest(bone), Vector3.Left),
		_ => Basis.Identity,
	};

	private static Basis Arc(Vector3 from, Vector3 to)
	{
		(from, to) = (from.Normalized(), to.Normalized());
		var axis = from.Cross(to);
		float sin = axis.Length();
		return sin < 1e-6f ? Basis.Identity : new Basis(axis / sin, Mathf.Atan2(sin, from.Dot(to)));
	}

	/// <param name="positions">Joint positions in world cm.</param>
	/// <param name="contacts">Predicted ground contacts (left ankle, toe, right ankle, toe); null disables IK.</param>
	public void Apply(Node3D owner, Vector3[] positions, Basis[] rotations, float[] contacts, PhysicsDirectSpaceState3D space)
	{
		// Work in world space; the skeleton may have any transform below the character.
		var world = _skeleton.GlobalTransform;
		for (int b = 0; b < _global.Length; b++)
		{
			if (b == _hips)
			{
				var origin = positions[0] / 100f;
				float ground = owner.GlobalPosition.Y;
				origin += rotations[0] * _socketOffset;
				origin.Y = ground + (origin.Y - ground) * _heightScale;
				_global[b] = new Transform3D(rotations[0] * _correction[b], origin);
				continue;
			}
			var parent = _parent[b] < 0 ? world : _global[_parent[b]];
			_global[b] = parent * _rest[b];
			if (_joint[b] >= 0) _global[b].Basis = rotations[_joint[b]] * _correction[b];
		}
		if (contacts != null)
			foreach (var leg in _legs) Plant(leg, contacts[leg.Contact], owner.GlobalPosition.Y, space);

		var toSkeleton = world.AffineInverse();
		for (int b = 0; b < _global.Length; b++)
		{
			var parent = _parent[b] < 0 ? world : _global[_parent[b]];
			if (_joint[b] < 0) continue;
			_skeleton.SetBonePoseRotation(b, (parent.Basis.Orthonormalized().Transposed() * _global[b].Basis).GetRotationQuaternion());
			if (b == _hips) _skeleton.SetBonePosePosition(b, parent.AffineInverse() * _global[b].Origin);
		}
		for (int b = 0; b < _global.Length; b++) _global[b] = toSkeleton * _global[b];
	}

	private void Plant(Leg leg, float contact, float near, PhysicsDirectSpaceState3D space)
	{
		Vector3 hip = _global[leg.Thigh].Origin, knee = _global[leg.Shin].Origin;
		Vector3 ankle = _global[leg.Foot].Origin, toe = _global[leg.Toe].Origin;
		float Ground(Vector3 p) => World.Height(space, p.X * 100f, p.Z * 100f, near * 100f) / 100f;

		// Shuffling zombies rarely stop their feet completely, so the network is unsure about contacts:
		// a toe that is low and nearly still also counts as planted.
		float speed = (toe - leg.LastToe).Length() * 60f;
		leg.LastToe = toe;
		if (toe.Y - Ground(toe) < leg.ToeHeight + 0.03f) contact = Mathf.Max(contact, 1f - Mathf.Clamp((speed - 0.3f) / 0.4f, 0f, 1f));

		if (contact >= LockContact && leg.Lock <= 0f) (leg.Lock, leg.Planted) = (1f, toe);
		else if (contact < UnlockContact || leg.Lock < 1f) leg.Lock = Mathf.Max(0f, leg.Lock - UnlockSpeed);
		if (new Vector2(leg.Planted.X - toe.X, leg.Planted.Z - toe.Z).Length() > MaxLockDistance) leg.Lock = 0f;

		var toeTarget = toe.Lerp(new Vector3(leg.Planted.X, toe.Y, leg.Planted.Z), leg.Lock);
		// A swinging foot clears the ground a little, or shuffling steps would scrape uphill slopes.
		float toeFloor = Ground(toeTarget) + leg.ToeHeight + SwingClearance * (1f - Mathf.Clamp(contact, leg.Lock, 1f));
		toeTarget.Y = Mathf.Max(Mathf.Lerp(toeTarget.Y, toeFloor, leg.Lock), toeFloor);
		var target = ankle + toeTarget - toe;
		target.Y = Mathf.Max(target.Y, Ground(target) + leg.AnkleHeight * 0.9f);

		// Two-bone IK keeping the current knee plane.
		float upper = (knee - hip).Length(), lower = (ankle - knee).Length();
		var line = target - hip;
		float reach = Mathf.Clamp(line.Length(), Mathf.Abs(upper - lower) + 0.01f, (upper + lower) * 0.999f);
		line = line.Normalized();
		target = hip + line * reach;
		var pole = knee - hip - line * line.Dot(knee - hip);
		if (pole.LengthSquared() < 1e-6f) pole = _global[_hips].Basis.Z;
		float cos = Mathf.Clamp((upper * upper + reach * reach - lower * lower) / (2f * upper * reach), -1f, 1f);
		var newKnee = hip + line * (cos * upper) + pole.Normalized() * (Mathf.Sqrt(1f - cos * cos) * upper);

		_global[leg.Thigh].Basis = Arc(knee - hip, newKnee - hip) * _global[leg.Thigh].Basis;
		_global[leg.Shin] = new Transform3D(Arc(ankle - knee, target - newKnee) * _global[leg.Shin].Basis, newKnee);
		_global[leg.Foot] = new Transform3D(Arc(toe - ankle, toeTarget - target) * _global[leg.Foot].Basis, target);
		_global[leg.Toe].Origin = _global[leg.Foot] * _rest[leg.Toe].Origin;
	}
}
