using Godot;

namespace Pfnn;

/// <summary>Keyboard / gamepad control and orbit camera. Child of a <see cref="PfnnCharacter"/>.</summary>
[GlobalClass]
public partial class PlayerBrain : Node
{
	[Export] public Camera3D Camera;
	[Export] public float WalkSpeed = 1.5f, RunSpeed = 4f, CrouchSpeed = 1.2f;
	[Export] public float ZombieWalkSpeed = 0.6f, ZombieRunSpeed = 1.3f;
	[Export] public float CameraDistance = 3.8f;

	private PfnnCharacter _body;
	private float _yaw, _pitch = -0.3f;
	private Vector3 _focus;

	public override void _Ready()
	{
		_body = GetParent<PfnnCharacter>();
		_focus = _body.GlobalPosition;
	}

	public override void _UnhandledInput(InputEvent e)
	{
		if (e is InputEventMouseButton { Pressed: true } button)
		{
			if (button.ButtonIndex == MouseButton.Left) Input.MouseMode = Input.MouseModeEnum.Captured;
			if (button.ButtonIndex == MouseButton.WheelUp) CameraDistance = Mathf.Max(1.5f, CameraDistance * 0.9f);
			if (button.ButtonIndex == MouseButton.WheelDown) CameraDistance = Mathf.Min(12f, CameraDistance * 1.1f);
		}
		else if (e is InputEventMouseMotion motion && Input.MouseMode == Input.MouseModeEnum.Captured)
		{
			_yaw -= motion.Relative.X * 0.003f;
			_pitch = Mathf.Clamp(_pitch - motion.Relative.Y * 0.003f, -1.3f, 0.3f);
		}
		else if (e is InputEventKey { Pressed: true, Echo: false } key)
		{
			if (key.PhysicalKeycode == Key.Escape) Input.MouseMode = Input.MouseModeEnum.Visible;
			if (key.PhysicalKeycode == Key.Space) _body.RequestJump();
			if (key.PhysicalKeycode == Key.Z) _body.Zombie = _body.Zombie < 0.5f ? 1f : 0f;
		}
	}

	public override void _PhysicsProcess(double delta)
	{
		// These actions already include WASD, the arrows and the left stick (see project.godot).
		var stick = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
		float blend = (Input.IsPhysicalKeyPressed(Key.E) ? 1f : 0f) - (Input.IsPhysicalKeyPressed(Key.Q) ? 1f : 0f);
		_body.Zombie = Mathf.Clamp(_body.Zombie + blend * 0.5f * (float)delta, 0f, 1f);
		_body.Crouching = Input.IsPhysicalKeyPressed(Key.C);
		_body.Running = Input.IsPhysicalKeyPressed(Key.Shift) || Input.GetJoyAxis(0, JoyAxis.TriggerRight) > 0.5f;

		float human = _body.Crouching ? CrouchSpeed : _body.Running ? RunSpeed : WalkSpeed;
		float zombie = _body.Running && !_body.Crouching ? ZombieRunSpeed : ZombieWalkSpeed;
		var view = new Basis(Vector3.Up, _yaw);
		_body.DesiredVelocity = view * new Vector3(stick.X, 0f, stick.Y) * Mathf.Lerp(human, zombie, _body.CurrentZombie);
		_body.DesiredFacing = Input.IsMouseButtonPressed(MouseButton.Right) ? -view.Z : Vector3.Zero;
	}

	public override void _Process(double delta)
	{
		if (Camera == null) return;
		_focus = _focus.Lerp(_body.GlobalPosition + Vector3.Up * 1.1f, 1f - Mathf.Exp(-10f * (float)delta));
		var back = Basis.FromEuler(new Vector3(_pitch, _yaw, 0f)).Z;
		var eye = _focus + back * CameraDistance;
		var hit = _body.GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(_focus, eye));
		if (hit.Count > 0) eye = (Vector3)hit["position"] - back * 0.2f;
		Camera.LookAtFromPosition(eye, _focus);
	}
}
