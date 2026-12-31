using Godot;

namespace Pfnn;

/// <summary>Demo scene: spawns the horde, shows the HUD and the trajectory the network sees.</summary>
public partial class Demo : Node3D
{
	[Export] public PackedScene CharacterScene;
	[Export] public PfnnCharacter Player;
	[Export] public int ZombieCount = 7;

	private HSlider _slider;
	private Label _info;
	private ImmediateMesh _lines;
	private bool _showTrajectory = true;

	public override void _Ready()
	{
		for (int i = 0; i < ZombieCount; i++)
		{
			float angle = i * Mathf.Tau / ZombieCount + 0.4f;
			var zombie = CharacterScene.Instantiate<PfnnCharacter>();
			zombie.Name = $"Zombie{i + 1}";
			zombie.Zombie = 1f;
			// Every zombie is a slightly different mix of the two learned styles.
			if (i % 3 == 2) zombie.Zombie = 0.7f;
			var spot = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * (8f + 2.5f * (i % 3));
			zombie.Transform = new Transform3D(new Basis(Vector3.Up, angle + Mathf.Pi), spot);
			zombie.AddChild(new ZombieBrain { Target = Player, Runner = i % 3 == 1, WalkSpeed = 0.5f + 0.08f * (i % 4) });
			AddChild(zombie);
		}

		_lines = new ImmediateMesh();
		var material = new StandardMaterial3D
		{
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, VertexColorUseAsAlbedo = true, NoDepthTest = true,
		};
		AddChild(new MeshInstance3D { Mesh = _lines, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });

		var panel = new PanelContainer { Position = new Vector2(16, 16) };
		var box = new VBoxContainer { CustomMinimumSize = new Vector2(330, 0) };
		_info = new Label();
		_slider = new HSlider { MinValue = 0, MaxValue = 1, Step = 0.01, FocusMode = Control.FocusModeEnum.None };
		_slider.ValueChanged += v => Player.Zombie = (float)v;
		box.AddChild(_info);
		box.AddChild(_slider);
		box.AddChild(new Label
		{
			Text = "WASD / flechas: moverse    Shift: correr\nC: agacharse    Espacio: saltar\nQ / E: menos / más zombie    Z: alternar\n" +
				"Click: capturar mouse    Click der.: mirar al frente\nT: ver trayectoria    Esc: soltar mouse",
		});
		panel.AddChild(box);
		var layer = new CanvasLayer();
		layer.AddChild(panel);
		AddChild(layer);
	}

	public override void _UnhandledInput(InputEvent e)
	{
		if (e is InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.T }) _showTrajectory = !_showTrajectory;
	}

	public override void _Process(double delta)
	{
		_slider.SetValueNoSignal(Player.Zombie);
		_info.Text = $"Zombie {Player.CurrentZombie:P0}   {Player.Speed:0.0} m/s   fase {Player.Phase:0.00}   {Engine.GetFramesPerSecond()} fps";
		_lines.ClearSurfaces();
		if (!_showTrajectory) return;
		_lines.SurfaceBegin(Mesh.PrimitiveType.Lines);
		for (int i = 0; i < 110; i += 10)
		{
			var color = i < 60 ? Colors.DimGray : Colors.Orange;
			var lift = Vector3.Up * 0.03f;
			Line(Player.TrajectoryPoint(i) + lift, Player.TrajectoryPoint(i + 10) + lift, color);
			Line(Player.TrajectoryPoint(i) + lift, Player.TrajectoryPoint(i) + Player.TrajectoryDirection(i) * 0.25f + lift, Colors.DeepSkyBlue);
		}
		_lines.SurfaceEnd();
	}

	private void Line(Vector3 a, Vector3 b, Color color)
	{
		_lines.SurfaceSetColor(color);
		_lines.SurfaceAddVertex(a);
		_lines.SurfaceSetColor(color);
		_lines.SurfaceAddVertex(b);
	}
}
