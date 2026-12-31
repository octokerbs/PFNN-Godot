using System.Diagnostics;
using Godot;

namespace Pfnn;

/// <summary>Time of one network evaluation: godot --headless res://tests/bench.tscn</summary>
public partial class Bench : Node
{
	public override void _Ready()
	{
		var net = PfnnNetwork.Load("res://assets/network/pfnn_zombie.bin");
		var (x, y, s) = (new float[net.InputSize], new float[net.OutputSize], new PfnnNetwork.Scratch(net));
		for (int i = 0; i < 300; i++) net.Predict(x, i / 300f, y, s);
		long t = Stopwatch.GetTimestamp();
		for (int i = 0; i < 1000; i++) net.Predict(x, i / 1000f, y, s);
		GD.Print($"Predict: {Stopwatch.GetElapsedTime(t).TotalMilliseconds / 1000:0.000} ms");
		GetTree().Quit();
	}
}
