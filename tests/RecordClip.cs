using Godot;

namespace Pfnn;

/// <summary>Records a walking zombie as an animation on the Mixamo rig: round-trip test data for tools/export_mixamo.gd.</summary>
public partial class RecordClip : Node3D
{
	private PfnnCharacter _body;
	private Skeleton3D _skeleton;
	private readonly Animation _clip = new() { Length = 6f };
	private int _frame;

	public override void _Ready()
	{
		var ground = new StaticBody3D();
		ground.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
		AddChild(ground);
		_body = GD.Load<PackedScene>("res://assets/character/pfnn_character.tscn").Instantiate<PfnnCharacter>();
		_body.Zombie = 1f;
		AddChild(_body);
		_skeleton = (Skeleton3D)_body.FindChildren("*", nameof(Skeleton3D), true, false)[0];
		for (int b = 0; b < _skeleton.GetBoneCount(); b++)
			_clip.TrackSetPath(_clip.AddTrack(Animation.TrackType.Rotation3D), $"Skeleton3D:{_skeleton.GetBoneName(b)}");
		_clip.TrackSetPath(_clip.AddTrack(Animation.TrackType.Position3D), $"Skeleton3D:{_skeleton.GetBoneName(0)}");
	}

	public override void _PhysicsProcess(double delta)
	{
		_body.DesiredVelocity = Vector3.Back * 0.6f;
		if (++_frame < 120) return;
		double t = (_frame - 120) / 60.0;
		var toWorld = _skeleton.GlobalTransform;
		for (int b = 0; b < _skeleton.GetBoneCount(); b++)
			_clip.RotationTrackInsertKey(b, t, b == 0 ? (toWorld.Basis * new Basis(_skeleton.GetBonePoseRotation(0))).GetRotationQuaternion() : _skeleton.GetBonePoseRotation(b));
		_clip.PositionTrackInsertKey(_skeleton.GetBoneCount(), t, toWorld * _skeleton.GetBonePosePosition(0));
		if (t < 6) return;
		var scene = GD.Load<PackedScene>("res://assets/character/model/Character.fbx").Instantiate();
		var player = new AnimationPlayer { Name = "Recorded" };
		var library = new AnimationLibrary();
		library.AddAnimation("zombie", _clip);
		player.AddAnimationLibrary("", library);
		scene.GetNode("AnimationPlayer").Free();
		scene.AddChild(player);
		player.Owner = scene;
		var packed = new PackedScene();
		packed.Pack(scene);
		ResourceSaver.Save(packed, OS.GetEnvironment("PFNN_CLIP"));
		GetTree().Quit();
	}
}
