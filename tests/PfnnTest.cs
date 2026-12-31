using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;

namespace Pfnn;

/// <summary>
/// Closed-loop checks of the controller inside Godot. All scenarios run at once, far from each other:
///   godot --headless --fixed-fps 60 --path . res://tests/pfnn_test.tscn
/// Exit code = number of failed checks.
/// </summary>
public partial class PfnnTest : Node3D
{
	private const int Warmup = 120, Frames = 900;

	private sealed class Case
	{
		public string Name;
		public float Zombie, Speed, MinSpeed, MaxSpeed;
		public bool Run, Crouch, Circle, Slope, Steps, Jump;
		public PfnnCharacter Body;
		public Vector3 LastL, LastR;
		public float Travel, Slide, Planted, HeadY, HandY, HandZ, MaxJump, LastPhase, Cycles, Penetration;
		public int Samples, Bad;
	}

	// Human speeds are the ones the original network reaches: its mocap jogs at 1.4 m/s (median).
	private readonly List<Case> _cases = new()
	{
		new() { Name = "human idle", MaxSpeed = 0.08f },
		new() { Name = "human walk", Speed = 1.5f, MinSpeed = 1.1f, MaxSpeed = 1.9f },
		new() { Name = "human run", Speed = 4f, Run = true, MinSpeed = 1.7f, MaxSpeed = 3f },
		new() { Name = "human crouch", Speed = 1.2f, Crouch = true, MinSpeed = 0.7f, MaxSpeed = 1.6f },
		new() { Name = "human circle", Speed = 1.5f, Circle = true, MinSpeed = 1f, MaxSpeed = 1.9f },
		new() { Name = "human slope", Speed = 1.5f, Slope = true, MinSpeed = 0.9f, MaxSpeed = 2f },
		new() { Name = "human steps", Speed = 1.5f, Steps = true, MinSpeed = 0.8f, MaxSpeed = 2f },
		new() { Name = "human jump", Speed = 3.5f, Run = true, Jump = true, MinSpeed = 1.6f, MaxSpeed = 3f },
		new() { Name = "half walk", Zombie = 0.5f, Speed = 1f, MinSpeed = 0.6f, MaxSpeed = 1.5f },
		new() { Name = "zombie idle", Zombie = 1f, MaxSpeed = 0.08f },
		new() { Name = "zombie walk", Zombie = 1f, Speed = 0.6f, MinSpeed = 0.35f, MaxSpeed = 0.95f },
		new() { Name = "zombie run", Zombie = 1f, Speed = 1.3f, Run = true, MinSpeed = 0.8f, MaxSpeed = 1.8f },
		new() { Name = "zombie circle", Zombie = 1f, Speed = 0.6f, Circle = true, MinSpeed = 0.3f, MaxSpeed = 0.95f },
		new() { Name = "zombie steps", Zombie = 1f, Speed = 0.6f, Steps = true, MinSpeed = 0.3f, MaxSpeed = 1f },
		new() { Name = "zombie slope", Zombie = 1f, Speed = 0.6f, Slope = true, MinSpeed = 0.3f, MaxSpeed = 1f },
	};
	private int _frame;
	private long _start;

	public override void _Ready()
	{
		var scene = GD.Load<PackedScene>("res://assets/character/pfnn_character.tscn");
		for (int i = 0; i < _cases.Count; i++)
		{
			var c = _cases[i];
			var body = new StaticBody3D { Position = new Vector3(i * 200f, 0f, 0f) };
			body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(190f, 2f, 190f) }, Position = Vector3.Down });
			if (c.Slope) body.RotationDegrees = new Vector3(-12f, 0f, 0f);
			for (int k = 0; c.Steps && k < 12; k++) // like the low blocks of the demo
				body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(4f, 0.24f, 0.6f) }, Position = new Vector3(0f, 0.12f, 3f + 2.5f * k) });
			AddChild(body);
			c.Body = scene.Instantiate<PfnnCharacter>();
			c.Body.Zombie = c.Zombie;
			if (OS.GetEnvironment("PFNN_WEIGHTS") is { Length: > 0 } weights) c.Body.Weights = weights;
			c.Body.FootIk = OS.GetEnvironment("PFNN_NO_IK").Length == 0;
			if (OS.GetEnvironment("PFNN_BIAS") is { Length: > 0 } bias) c.Body.VelocityBias = bias.ToFloat();
			c.Body.Position = body.Position;
			AddChild(c.Body);
		}
		_start = Stopwatch.GetTimestamp();
	}

	public override void _PhysicsProcess(double delta)
	{
		foreach (var c in _cases) Tick(c);
		if (++_frame == Frames) Report();
	}

	private void Tick(Case c)
	{
		var b = c.Body;
		var heading = Vector3.Back.Rotated(Vector3.Up, c.Circle ? _frame / 60f * 0.7f : 0f);
		b.DesiredVelocity = heading * c.Speed;
		b.Running = c.Run;
		b.Crouching = c.Crouch;
		if (c.Jump && _frame == 400) b.RequestJump();
		if (_frame < 2) return;

		Vector3 head = b.Rig.BonePosition("Head"), hips = b.Rig.BonePosition("Hips");
		Vector3 l = b.Rig.BonePosition("LeftToeBase"), r = b.Rig.BonePosition("RightToeBase");
		float ground = b.GlobalPosition.Y;
		if (!head.IsFinite() || head.Y - ground < 0.4f || (head - hips).Normalized().Y < 0.3f) c.Bad++;
		if (_frame > Warmup)
		{
			c.Samples++;
			c.Travel += b.Speed / 60f;
			c.HeadY += head.Y - ground;
			c.MaxJump = Mathf.Max(c.MaxJump, Mathf.Min(l.Y, r.Y) - ground);
			var hands = b.GlobalTransform.AffineInverse() * ((b.Rig.BonePosition("LeftHand") + b.Rig.BonePosition("RightHand")) * 0.5f);
			c.HandY += hands.Y;
			c.HandZ += hands.Z;
			c.Cycles += Mathf.PosMod(b.Phase - c.LastPhase, 1f);
			// Something has to carry the weight: sliding is the speed of the stillest toe touching the ground.
			float still = Mathf.Inf;
			foreach (var (now, last) in new[] { (l, c.LastL), (r, c.LastR) })
				if (now.Y - GroundAt(c, now) < 0.035f) still = Mathf.Min(still, new Vector2(now.X - last.X, now.Z - last.Z).Length());
			if (still < Mathf.Inf)
			{
				c.Slide += still;
				c.Planted++;
			}
			if (OS.GetEnvironment("PFNN_TRACE") == c.Name && _frame is > 300 and < 480)
				GD.Print($"TRACE {_frame} L h={l.Y - GroundAt(c, l):0.000} v={(l - c.LastL).Length() * 6000:0} R h={r.Y - GroundAt(c, r):0.000} v={(r - c.LastR).Length() * 6000:0} phase={b.Phase:0.00} locks={b.Rig.Locks} gl={GroundAt(c, l):0.00} gr={GroundAt(c, r):0.00}");
			c.Penetration = Mathf.Max(c.Penetration, Mathf.Max(GroundAt(c, l) - l.Y, GroundAt(c, r) - r.Y));
		}
		(c.LastL, c.LastR, c.LastPhase) = (l, r, b.Phase);
	}

	private float GroundAt(Case c, Vector3 p) =>
		World.Height(GetWorld3D().DirectSpaceState, p.X * 100f, p.Z * 100f, c.Body.GlobalPosition.Y * 100f) / 100f;

	private void Report()
	{
		double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds / _frame / _cases.Count;
		int failed = 0;
		GD.Print($"{"case",-15}{"m/s",6}{"cyc/s",7}{"head",6}{"handY",7}{"handZ",7}{"slide cm/s",11}{"penetr",8}{"airborne",9}{"bad",5}");
		foreach (var c in _cases)
		{
			float n = c.Samples, speed = c.Travel / n * 60f, slide = c.Slide / Mathf.Max(1f, c.Planted) * 6000f;
			var why = new List<string>();
			void Check(bool ok, string what) { if (!ok) why.Add(what); }
			Check(c.Bad == 0, "collapsed pose");
			Check(speed >= c.MinSpeed && speed <= c.MaxSpeed, $"speed outside {c.MinSpeed}-{c.MaxSpeed}");
			// Sharp 24 cm risers are harsher than the smoothed terrain of the training data: feet graze them.
			Check(slide < (c.Steps ? 15f : 10f), "feet slide");
			Check(c.Penetration < (c.Steps ? 0.08f : 0.05f), "feet below ground");
			if (c.Speed > 0f) Check(c.Cycles / n * 60f > 0.3f, "phase stuck");
			if (c.Crouch) Check(c.HeadY / n < 1.25f, "not crouching");
			if (c.Zombie == 1f) Check(c.HandY / n > 0.95f && c.HandZ / n > 0.38f, "arms not raised in front");
			if (c.Zombie == 0f && !c.Crouch && !c.Run) Check(c.HandZ / n < 0.33f, "human with zombie arms");
			if (c.Jump) Check(c.MaxJump > 0.12f, "did not jump");
			if (why.Count > 0) failed++;
			GD.Print($"{c.Name,-15}{speed,6:0.00}{c.Cycles / n * 60f,7:0.00}{c.HeadY / n,6:0.00}{c.HandY / n,7:0.00}{c.HandZ / n,7:0.00}{slide,11:0.0}{c.Penetration,8:0.000}{c.MaxJump,9:0.00}{c.Bad,5}  {(why.Count == 0 ? "ok" : "FAIL: " + string.Join(", ", why))}");
		}
		GD.Print($"{ms:0.00} ms per character and frame. {failed} failed.");
		GetTree().Quit(failed);
	}
}
