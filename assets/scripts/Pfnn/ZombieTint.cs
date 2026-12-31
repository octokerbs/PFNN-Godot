using System.Collections.Generic;
using Godot;

namespace Pfnn;

/// <summary>Tints the character's materials according to how much of a zombie it currently is.</summary>
[GlobalClass]
public partial class ZombieTint : Node
{
	[Export] public Color Tint = new(0.45f, 0.75f, 0.4f);
	private readonly List<(StandardMaterial3D material, Color color)> _materials = new();
	private PfnnCharacter _body;

	public override void _Ready()
	{
		_body = GetParent<PfnnCharacter>();
		foreach (var node in _body.FindChildren("*", nameof(MeshInstance3D), true, false))
		{
			var mesh = (MeshInstance3D)node;
			for (int s = 0; s < mesh.Mesh.GetSurfaceCount(); s++)
			{
				if (mesh.GetActiveMaterial(s) is not StandardMaterial3D source) continue;
				var own = (StandardMaterial3D)source.Duplicate();
				mesh.SetSurfaceOverrideMaterial(s, own);
				_materials.Add((own, source.AlbedoColor));
			}
		}
	}

	public override void _Process(double delta)
	{
		foreach (var (material, color) in _materials) material.AlbedoColor = color.Lerp(color * Tint, _body.CurrentZombie);
	}
}
