using Godot;

namespace Pfnn;

/// <summary>Ground height and obstacle queries. All values in centimetres, the unit of the network.</summary>
public static class World
{
	/// <summary>Physics layer 1: anything a character can walk on.</summary>
	public const uint GroundMask = 1;
	/// <summary>StaticBody3D nodes with a BoxShape3D in this group block the characters.</summary>
	public const string ObstacleGroup = "pfnn_obstacle";

	private static readonly Variant PositionKey = "position";
	private static PhysicsRayQueryParameters3D _ray;

	/// <param name="near">Known height nearby; also the answer when there is no ground.</param>
	public static float Height(PhysicsDirectSpaceState3D space, float x, float z, float near)
	{
		_ray ??= new PhysicsRayQueryParameters3D { CollisionMask = GroundMask };
		_ray.From = new Vector3(x, near + 150f, z) / 100f;
		_ray.To = new Vector3(x, near - 1000f, z) / 100f;
		using var hit = space.IntersectRay(_ray);
		return hit.TryGetValue(PositionKey, out var position) ? ((Vector3)position).Y * 100f : near;
	}

	/// <summary>Moves a point (cm) out of a box collider grown by <paramref name="radius"/> cm.</summary>
	public static Vector3 PushOut(StaticBody3D body, Vector3 point, float radius)
	{
		foreach (var child in body.GetChildren())
		{
			if (child is not CollisionShape3D { Shape: BoxShape3D box } shape) continue;
			var frame = shape.GlobalTransform.Orthonormalized();
			var half = box.Size * 0.5f;
			var local = frame.AffineInverse() * (point / 100f);
			float r = radius / 100f, dx = Mathf.Abs(local.X) - half.X, dz = Mathf.Abs(local.Z) - half.Z;
			if (dx >= r || dz >= r) continue;
			if (dx <= 0f && dz <= 0f)
			{
				if (dx > dz) local.X = Mathf.Sign(local.X) * (half.X + r);
				else local.Z = Mathf.Sign(local.Z) * (half.Z + r);
			}
			else
			{
				var nearest = new Vector3(Mathf.Clamp(local.X, -half.X, half.X), local.Y, Mathf.Clamp(local.Z, -half.Z, half.Z));
				var away = local - nearest;
				if (away.Length() >= r) continue;
				local = nearest + away.Normalized() * r;
			}
			var moved = frame * local * 100f;
			point = new Vector3(moved.X, point.Y, moved.Z);
		}
		return point;
	}
}
