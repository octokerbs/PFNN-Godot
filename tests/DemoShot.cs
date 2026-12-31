using System;
using Godot;

namespace Pfnn;

/// <summary>Runs the real main scene with simulated key presses and saves frames to PFNN_SHOTS.</summary>
public partial class DemoShot : Node
{
	private int _frame;
	private PfnnCharacter _player;

	public override void _Ready()
	{
		var main = GD.Load<PackedScene>("res://main.tscn").Instantiate();
		AddChild(main);
		_player = main.GetNode<PfnnCharacter>("Player");
	}

	private static void Press(Key key, bool down) => Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = down });

	public override void _PhysicsProcess(double delta)
	{
		_frame++;
		// Walk, run, become a zombie, walk back.
		if (_frame == 30) Press(Key.D, true);
		if (_frame == 150) Press(Key.Shift, true);
		if (_frame == 300) Press(Key.Z, true);
		if (_frame == 420) { Press(Key.Shift, false); Press(Key.D, false); Press(Key.S, true); }
		if (_frame % 60 == 0) GD.Print($"t={_frame / 60f:0}s pos={_player.GlobalPosition:0.00} speed={_player.Speed:0.00} zombie={_player.CurrentZombie:0.00} fps={Engine.GetFramesPerSecond()}");
		if (_frame % 60 == 0 && OS.GetEnvironment("PFNN_SHOTS") is { Length: > 0 } folder)
			GetViewport().GetTexture().GetImage().SavePng($"{folder}/demo_{_frame:000}.png");
		if (_frame > 600) GetTree().Quit();
	}
}
