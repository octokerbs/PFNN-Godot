using System;
using Godot;

namespace Pfnn;

/// <summary>
/// Character animated by a Phase-Functioned Neural Network (Holden et al. 2017), extended with a
/// continuous <see cref="Zombie"/> style. Set the Desired* properties from a brain (player or AI);
/// the network produces root motion and pose, and <see cref="PfnnSkeleton"/> puts it on the rig.
///
/// The simulation runs at the 60 Hz of the training data, in world-space centimetres. The network's
/// convention (right-handed, Y up, facing +Z) is the one of Godot, so no axis conversion is needed.
/// </summary>
[GlobalClass]
public partial class PfnnCharacter : Node3D
{
	public const string Group = "pfnn_character";
	private const int Length = 120, Now = 60, Step = 10, Samples = Length / Step, Joints = 31;
	private const int Gaits = 6, Stand = 0, Walk = 1, Jog = 2, Crouch = 3, Jump = 4;
	private const int InJoints = Samples * 10, InHeights = InJoints + Joints * 6, InZombie = InHeights + Samples * 3;
	private const int OutTrajectory = 8, OutPositions = 32, OutVelocities = OutPositions + 93, OutRotations = OutVelocities + 93;
	private const float SideOffset = 25f, Radius = 38f;

	[Export(PropertyHint.File, "*.bin")] public string Weights = "res://assets/network/pfnn_zombie.bin";
	/// <summary>0 = original human locomotion, 1 = zombie. Everything in between is a learned blend.</summary>
	[Export(PropertyHint.Range, "0,1,0.01")] public float Zombie;
	[Export(PropertyHint.Range, "0.01,1,0.01")] public float Responsiveness = 0.15f;
	/// <summary>How early in the future trajectory your input wins over the network's own prediction.</summary>
	[Export(PropertyHint.Range, "0.25,5,0.05")] public float VelocityBias = 2f;
	[Export(PropertyHint.Range, "0.25,5,0.05")] public float DirectionBias = 2f;
	[Export] public bool FootIk = true;

	/// <summary>World-space target velocity in m/s.</summary>
	public Vector3 DesiredVelocity;
	/// <summary>World-space direction to look at; zero means "where I am going".</summary>
	public Vector3 DesiredFacing;
	public bool Running;
	public bool Crouching;

	public float Phase { get; private set; }
	public float CurrentZombie => _zombie[Now];
	/// <summary>Root speed in m/s, as produced by the network.</summary>
	public float Speed { get; private set; }
	public PfnnSkeleton Rig { get; private set; }

	// Trajectory: one second of past, the present (index 60) and one second of future.
	private readonly Vector3[] _position = new Vector3[Length];
	private readonly Vector3[] _direction = new Vector3[Length];
	private readonly float[,] _gait = new float[Length, Gaits];
	private readonly float[] _zombie = new float[Length];
	private readonly float[] _rootHeight = new float[Length];
	private readonly float[] _heightLeft = new float[Length], _heightRight = new float[Length];

	private readonly Vector3[] _jointPosition = new Vector3[Joints];
	private readonly Vector3[] _jointVelocity = new Vector3[Joints];
	private readonly Basis[] _jointRotation = new Basis[Joints];
	private readonly float[] _contacts = new float[4];

	private PfnnNetwork _net;
	private PfnnNetwork.Scratch _scratch;
	private float[] _x, _y;
	private Vector3 _targetVelocity, _targetDirection;
	private Vector3? _jumpAt;
	private int _jumpFrames;

	public Vector3 TrajectoryPoint(int i) => _position[i] / 100f;
	public Vector3 TrajectoryDirection(int i) => _direction[i];

	public override void _Ready()
	{
		AddToGroup(Group);
		_net = PfnnNetwork.Load(Weights);
		if (_net.InputSize != InZombie + Samples || _net.OutputSize != OutRotations + Joints * 3)
			throw new InvalidOperationException($"{Weights} does not have the layout this character expects");
		_scratch = new PfnnNetwork.Scratch(_net);
		_x = new float[_net.InputSize];
		_y = new float[_net.OutputSize];
		Rig = new PfnnSkeleton(FindSkeleton(this) ?? throw new InvalidOperationException($"{Name} needs a Mixamo Skeleton3D below it"));
		Reset();
	}

	private static Skeleton3D FindSkeleton(Node node)
	{
		foreach (var child in node.GetChildren())
			if ((child as Skeleton3D ?? FindSkeleton(child)) is { } found) return found;
		return null;
	}

	/// <summary>Restart from the average pose at the node's current transform.</summary>
	public void Reset()
	{
		var origin = GlobalPosition * 100f;
		var forward = Flat(GlobalBasis.Z).Normalized();
		var root = Yaw(forward);
		for (int i = 0; i < Length; i++)
		{
			_position[i] = origin;
			_direction[i] = forward;
			_rootHeight[i] = _heightLeft[i] = _heightRight[i] = origin.Y;
			_zombie[i] = Zombie;
			for (int g = 0; g < Gaits; g++) _gait[i, g] = g == Stand ? 1f : 0f;
		}
		_targetDirection = forward;
		_targetVelocity = Vector3.Zero;
		Array.Copy(_net.OutputMean, _y, _y.Length);
		for (int j = 0; j < Joints; j++)
		{
			_jointPosition[j] = root * Out(OutPositions, j) + origin;
			_jointVelocity[j] = root * Out(OutVelocities, j);
		}
		Phase = 0f;
		_jumpAt = null;
	}

	/// <summary>Jump over whatever is roughly half a second ahead on the current path.</summary>
	public void RequestJump()
	{
		if (_jumpAt != null || _targetVelocity.Length() < 1f) return;
		_jumpAt = _position[Now + 30];
		_jumpFrames = 90;
	}

	public override void _PhysicsProcess(double delta)
	{
		var space = GetWorld3D().DirectSpaceState;
		UpdateTargets();
		PredictTrajectory(space);
		var rootPosition = new Vector3(_position[Now].X, _rootHeight[Now], _position[Now].Z);
		var root = Yaw(_direction[Now]);
		FillInput(space, rootPosition, root);
		_net.Predict(_x, Phase, _y, _scratch);
		ReadPose(rootPosition, root);

		GlobalTransform = new Transform3D(root, rootPosition / 100f);
		Rig.Apply(this, _jointPosition, _jointRotation, FootIk ? _contacts : null, space);
		Advance();
	}

	private void UpdateTargets()
	{
		var velocity = Flat(DesiredVelocity) * (100f / 60f);
		_targetVelocity = _targetVelocity.Lerp(velocity, Responsiveness);
		var facing = Flat(DesiredFacing);
		if (facing.LengthSquared() < 1e-4f) facing = _targetVelocity.Length() < 0.1f ? _targetDirection : _targetVelocity;
		_targetDirection = Slerp(_targetDirection, facing.Normalized(), Responsiveness);

		bool still = velocity.Length() < 0.1f && _targetVelocity.Length() < 0.4f;
		int active = still ? Stand : Crouching ? Crouch : Running ? Jog : Walk;
		for (int g = Stand; g <= Crouch; g++) _gait[Now, g] = Mathf.Lerp(_gait[Now, g], g == active ? 1f : 0f, 0.1f);
		_zombie[Now] = Mathf.Lerp(_zombie[Now], Mathf.Clamp(Zombie, 0f, 1f), 0.05f);
		if (_jumpAt != null && --_jumpFrames <= 0) _jumpAt = null;
	}

	private void PredictTrajectory(PhysicsDirectSpaceState3D space)
	{
		// Blend the trajectory predicted by the network with the one asked by the user:
		// near points belong to the network, far ones to the user.
		Vector3 previous = _position[Now];
		for (int i = Now + 1; i < Length; i++)
		{
			float t = (i - Now) / (float)Now;
			var delta = (_position[i] - previous).Lerp(_targetVelocity, 1f - Mathf.Pow(1f - t, VelocityBias));
			previous = _position[i];
			_position[i] = _position[i - 1] + Flat(delta);
			_direction[i] = Slerp(_direction[i], _targetDirection, 1f - Mathf.Pow(1f - t, DirectionBias));
			for (int g = 0; g < Gaits; g++) _gait[i, g] = _gait[Now, g];
			_zombie[i] = _zombie[Now];
		}
		foreach (var node in GetTree().GetNodesInGroup(World.ObstacleGroup))
			if (node is StaticBody3D body && body.GlobalPosition.DistanceSquaredTo(GlobalPosition) < 400f)
				for (int i = Now; i < Length; i++) _position[i] = World.PushOut(body, _position[i], Radius);
		foreach (var node in GetTree().GetNodesInGroup(Group))
			if (node is PfnnCharacter other && other != this)
				for (int i = Now; i < Length; i++)
				{
					var away = Flat(_position[i] - other._position[Now]);
					float d = away.Length();
					if (d < 2f * Radius && d > 1e-3f) _position[i] += away / d * (2f * Radius - d) * 0.5f;
				}
		for (int i = Now; i < Length; i++)
			_gait[i, Jump] = _jumpAt is { } at ? 1f - Mathf.Clamp((Flat(_position[i] - at).Length() - 30f) / 60f, 0f, 1f) : 0f;

		for (int i = Now; i < Length; i += Step)
			_position[i].Y = World.Height(space, _position[i].X, _position[i].Z, _position[Now].Y);
		float mean = 0f;
		for (int i = 0; i < Length; i += Step) mean += _position[i].Y / Samples;
		_rootHeight[Now] = mean;
	}

	private void FillInput(PhysicsDirectSpaceState3D space, Vector3 rootPosition, Basis root)
	{
		var toRoot = root.Transposed();
		for (int s = 0; s < Samples; s++)
		{
			int i = s * Step;
			var pos = toRoot * (_position[i] - rootPosition);
			var dir = toRoot * _direction[i];
			_x[s] = pos.X;
			_x[Samples + s] = pos.Z;
			_x[Samples * 2 + s] = dir.X;
			_x[Samples * 3 + s] = dir.Z;
			for (int g = 0; g < Gaits; g++) _x[Samples * (4 + g) + s] = _gait[i, g];

			if (i >= Now) // the past does not change
			{
				var side = Yaw(_direction[i]).X * SideOffset;
				var (r, l) = (_position[i] + side, _position[i] - side);
				_heightRight[i] = World.Height(space, r.X, r.Z, _position[i].Y);
				_heightLeft[i] = World.Height(space, l.X, l.Z, _position[i].Y);
			}
			_x[InHeights + s] = _heightRight[i] - rootPosition.Y;
			_x[InHeights + Samples + s] = _position[i].Y - rootPosition.Y;
			_x[InHeights + Samples * 2 + s] = _heightLeft[i] - rootPosition.Y;
			_x[InZombie + s] = _zombie[i];
		}
		var before = new Vector3(_position[Now - 1].X, _rootHeight[Now - 1], _position[Now - 1].Z);
		var toBefore = Yaw(_direction[Now - 1]).Transposed();
		for (int j = 0; j < Joints; j++)
		{
			In(InJoints + j * 3, toBefore * (_jointPosition[j] - before));
			In(InJoints + Joints * 3 + j * 3, toBefore * _jointVelocity[j]);
		}
	}

	private void ReadPose(Vector3 rootPosition, Basis root)
	{
		for (int j = 0; j < Joints; j++)
		{
			var velocity = root * Out(OutVelocities, j);
			var position = root * Out(OutPositions, j) + rootPosition;
			// Averaging the predicted position with the integrated one removes jitter.
			_jointPosition[j] = (_jointPosition[j] + velocity).Lerp(position, 0.5f);
			_jointVelocity[j] = velocity;
			_jointRotation[j] = root * Exp(Out(OutRotations, j));
		}
		Array.Copy(_y, 4, _contacts, 0, 4);
	}

	private void Advance()
	{
		for (int i = 0; i < Now; i++)
		{
			_position[i] = _position[i + 1];
			_direction[i] = _direction[i + 1];
			_rootHeight[i] = _rootHeight[i + 1];
			_heightLeft[i] = _heightLeft[i + 1];
			_heightRight[i] = _heightRight[i + 1];
			_zombie[i] = _zombie[i + 1];
			for (int g = 0; g < Gaits; g++) _gait[i, g] = _gait[i + 1, g];
		}
		// Standing still damps root motion and phase so that the character does not drift.
		float moving = Mathf.Pow(Mathf.Clamp(1f - _gait[Now, Stand], 0f, 1f), 0.25f);
		var motion = moving * (Yaw(_direction[Now]) * new Vector3(_y[0], 0f, _y[1]));
		_position[Now] += motion;
		Speed = motion.Length() * 0.6f;
		_direction[Now] = _direction[Now].Rotated(Vector3.Up, moving * -_y[2]).Normalized();

		var root = Yaw(_direction[Now]);
		for (int i = Now + 1; i < Length; i++)
		{
			int a = i / Step - 6, b = Math.Min(a + 1, 5);
			float m = i % Step / (float)Step;
			float Y(int row) => Mathf.Lerp(_y[OutTrajectory + row * 6 + a], _y[OutTrajectory + row * 6 + b], m);
			_position[i] = root * new Vector3(Y(0), 0f, Y(1)) + _position[Now];
			_direction[i] = (root * new Vector3(Y(2), 0f, Y(3))).Normalized();
		}
		Phase = Mathf.PosMod(Phase + (moving * 0.9f + 0.1f) * _y[3], 1f);
		if (Phase >= 1f) Phase = 0f;
	}

	private Vector3 Out(int start, int joint) => new(_y[start + joint * 3], _y[start + joint * 3 + 1], _y[start + joint * 3 + 2]);
	private void In(int at, Vector3 v) => (_x[at], _x[at + 1], _x[at + 2]) = (v.X, v.Y, v.Z);
	private static Vector3 Flat(Vector3 v) => new(v.X, 0f, v.Z);
	private static Basis Yaw(Vector3 direction) => new(Vector3.Up, Mathf.Atan2(direction.X, direction.Z));

	/// <summary>Rotation from the network's half-angle axis vector.</summary>
	private static Basis Exp(Vector3 v)
	{
		float half = v.Length();
		return half < 1e-5f ? Basis.Identity : new Basis(v / half, 2f * half);
	}

	private static Vector3 Slerp(Vector3 a, Vector3 b, float t)
	{
		float from = Mathf.Atan2(a.X, a.Z);
		float yaw = Mathf.LerpAngle(from, Mathf.Atan2(b.X, b.Z), t);
		return new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
	}
}
