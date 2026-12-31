using System;
using Godot;

namespace Pfnn;

/// <summary>
/// Side-by-side view of the learned blend: zombie = 0, 0.25, 0.5, 0.75 and 1 with the same controls.
/// With PFNN_SHOTS=folder it saves a frame every 20 ticks and quits.
/// </summary>
public partial class Showcase : Node3D
{
	private readonly PfnnCharacter[] _bodies = new PfnnCharacter[5];
	private Camera3D _camera;
	private int _frame;

	public override void _Ready()
	{
		var scene = GD.Load<PackedScene>("res://assets/character/pfnn_character.tscn");
		for (int i = 0; i < _bodies.Length; i++)
		{
			_bodies[i] = scene.Instantiate<PfnnCharacter>();
			_bodies[i].Zombie = i / 4f;
			_bodies[i].Position = new Vector3((i - 2) * 1.6f, 0f, 0f);
			AddChild(_bodies[i]);
			_bodies[i].AddChild(new Label3D { Text = $"zombie {i / 4f:0.00}", Position = new Vector3(0, 2f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled });
		}
		_camera = GetNode<Camera3D>("Camera");
	}

	public override void _PhysicsProcess(double delta)
	{
		float centre = 0f;
		foreach (var b in _bodies)
		{
			b.DesiredVelocity = Vector3.Back * Mathf.Lerp(1.2f, 0.7f, b.Zombie);
			centre += b.GlobalPosition.Z / _bodies.Length;
		}
		_camera.LookAtFromPosition(new Vector3(4.5f, 1.9f, centre + 6.5f), new Vector3(0f, 0.9f, centre));
		if (OS.GetEnvironment("PFNN_SHOTS") is not { Length: > 0 } folder) return;
		if (++_frame > 200 && _frame % 20 == 0) GetViewport().GetTexture().GetImage().SavePng($"{folder}/show_{_frame:000}.png");
		if (_frame > 300) GetTree().Quit();
	}
}
