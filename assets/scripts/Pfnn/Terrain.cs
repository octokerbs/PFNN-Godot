using Godot;

namespace Pfnn;

/// <summary>Procedural walkable terrain: flat in the middle, rolling hills around it.</summary>
[GlobalClass]
public partial class Terrain : StaticBody3D
{
	[Export] public int Size = 160;
	[Export] public float HillHeight = 3.5f;
	[Export] public float FlatRadius = 14f;
	[Export] public Material Material;

	public override void _Ready()
	{
		var noise = new FastNoiseLite { Seed = 7, Frequency = 0.022f, FractalOctaves = 2 };
		float Height(float x, float z)
		{
			float far = Mathf.SmoothStep(FlatRadius, FlatRadius + 20f, new Vector2(x, z).Length());
			return far * HillHeight * noise.GetNoise2D(x, z);
		}
		float Clamped(int x, int z) => Height(Mathf.Clamp(x, 0, Size) - Size / 2f, Mathf.Clamp(z, 0, Size) - Size / 2f);

		int n = Size + 1;
		var (vertices, normals, heights) = (new Vector3[n * n], new Vector3[n * n], new float[n * n]);
		var indices = new int[Size * Size * 6];
		int k = 0;
		for (int z = 0; z < n; z++)
			for (int x = 0; x < n; x++)
			{
				int i = z * n + x;
				heights[i] = Clamped(x, z);
				vertices[i] = new Vector3(x - Size / 2f, heights[i], z - Size / 2f);
				normals[i] = new Vector3(Clamped(x - 1, z) - Clamped(x + 1, z), 2f, Clamped(x, z - 1) - Clamped(x, z + 1)).Normalized();
				if (x == Size || z == Size) continue;
				foreach (int v in new[] { i, i + 1, i + n, i + 1, i + n + 1, i + n }) indices[k++] = v;
			}
		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = vertices;
		arrays[(int)Mesh.ArrayType.Normal] = normals;
		arrays[(int)Mesh.ArrayType.Index] = indices;
		var mesh = new ArrayMesh();
		mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
		AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = Material });
		AddChild(new CollisionShape3D { Shape = new HeightMapShape3D { MapWidth = n, MapDepth = n, MapData = heights } });
	}
}
