using Godot;

namespace Pfnn;

/// <summary>Chases the player; wanders when the player is far. Child of a <see cref="PfnnCharacter"/>.</summary>
[GlobalClass]
public partial class ZombieBrain : Node
{
	[Export] public PfnnCharacter Target;
	[Export] public float SightRange = 18f;
	[Export] public float ReachDistance = 1.3f;
	/// <summary>Speeds seen in the zombie mocap: about 0.5 m/s walking and 1.1 m/s running.</summary>
	[Export] public float WalkSpeed = 0.6f;
	[Export] public float RunSpeed = 1.3f;
	[Export] public bool Runner;

	private PfnnCharacter _body;
	private Vector3 _wander;
	private double _nextWander;

	public override void _Ready() => _body = GetParent<PfnnCharacter>();

	public override void _PhysicsProcess(double delta)
	{
		var toTarget = Target == null ? Vector3.Inf : Target.GlobalPosition - _body.GlobalPosition;
		toTarget.Y = 0f;
		float distance = toTarget.Length();
		if (distance < SightRange)
		{
			// Hysteresis, so that it does not flicker between walking and standing.
			bool stopped = _body.DesiredVelocity == Vector3.Zero;
			bool chase = distance > ReachDistance + (stopped ? 0.5f : 0f);
			_body.Running = Runner && distance > 3f;
			_body.DesiredFacing = toTarget;
			_body.DesiredVelocity = chase ? toTarget / distance * (_body.Running ? RunSpeed : WalkSpeed) : Vector3.Zero;
			return;
		}
		if ((_nextWander -= delta) < 0)
		{
			_nextWander = GD.RandRange(3.0, 7.0);
			_wander = GD.Randf() < 0.25f ? Vector3.Zero : Vector3.Back.Rotated(Vector3.Up, GD.Randf() * Mathf.Tau) * WalkSpeed;
			if (_body.GlobalPosition.Length() > 45f) _wander = -_body.GlobalPosition.Normalized() * WalkSpeed;
		}
		_body.Running = false;
		_body.DesiredFacing = Vector3.Zero;
		_body.DesiredVelocity = _wander;
	}
}
