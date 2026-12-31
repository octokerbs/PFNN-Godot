using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Pfnn;

/// <summary>
/// Phase-Functioned Neural Network inference in plain C# (no native Eigen plugin needed).
/// The weights are a cubic Catmull-Rom spline of the phase through 4 control points, evaluated
/// at load time for 50 phases like the original demo (~120 MB of RAM, 4x faster than blending).
/// Read-only after loading, so one instance is shared by every character.
/// </summary>
public sealed class PfnnNetwork
{
	private const int ControlPoints = 4, Slices = 50;
	private static readonly Dictionary<string, PfnnNetwork> Cache = new();

	public readonly int InputSize, HiddenSize, OutputSize;
	public readonly float[] OutputMean;
	private readonly float[] _inputMean, _inputStd, _outputStd;
	private readonly float[][][] _weights = new float[3][][], _biases = new float[3][][]; // [layer][slice][...]

	/// <summary>Per-character buffers, so predictions never allocate.</summary>
	public sealed class Scratch
	{
		internal readonly float[] X, H0, H1;
		public Scratch(PfnnNetwork n) => (X, H0, H1) = (new float[n.InputSize], new float[n.HiddenSize], new float[n.HiddenSize]);
	}

	public static PfnnNetwork Load(string resourcePath)
	{
		if (!Cache.TryGetValue(resourcePath, out var net))
			Cache[resourcePath] = net = new PfnnNetwork(Godot.FileAccess.GetFileAsBytes(resourcePath), resourcePath);
		return net;
	}

	private PfnnNetwork(byte[] file, string name)
	{
		if (file.Length < 20 || file[0] != 'P' || file[1] != 'F' || file[2] != 'N' || file[3] != 'N')
			throw new InvalidDataException($"{name} is missing or is not a PFNN weight file");
		var header = MemoryMarshal.Cast<byte, int>(file.AsSpan(4, 16));
		(InputSize, HiddenSize, OutputSize) = (header[0], header[1], header[2]);
		int offset = 20;
		float[] Read(int count)
		{
			var values = MemoryMarshal.Cast<byte, float>(file.AsSpan(offset, count * 4)).ToArray();
			offset += count * 4;
			return values;
		}
		_inputMean = Read(InputSize);
		_inputStd = Read(InputSize);
		OutputMean = Read(OutputSize);
		_outputStd = Read(OutputSize);
		int[] sizes = { InputSize, HiddenSize, HiddenSize, OutputSize };
		for (int l = 0; l < 3; l++) _weights[l] = Slice(Read(ControlPoints * sizes[l + 1] * sizes[l]));
		for (int l = 0; l < 3; l++) _biases[l] = Slice(Read(ControlPoints * sizes[l + 1]));
		if (offset != file.Length) throw new InvalidDataException($"{name}: unexpected size");
	}

	/// <summary>Evaluates the phase function for every slice.</summary>
	private static float[][] Slice(float[] control)
	{
		int n = control.Length / ControlPoints;
		var slices = new float[Slices][];
		System.Threading.Tasks.Parallel.For(0, Slices, s =>
		{
			float p = ControlPoints * s / (float)Slices;
			int k = (int)p;
			float m = p - k, m2 = m * m, m3 = m2 * m;
			int o0 = (k + 3) % 4 * n, o1 = k % 4 * n, o2 = (k + 1) % 4 * n, o3 = (k + 2) % 4 * n;
			float c0 = -0.5f * m3 + m2 - 0.5f * m, c1 = 1.5f * m3 - 2.5f * m2 + 1f;
			float c2 = -1.5f * m3 + 2f * m2 + 0.5f * m, c3 = 0.5f * m3 - 0.5f * m2;
			var w = slices[s] = new float[n];
			for (int i = 0; i < n; i++) w[i] = c0 * control[o0 + i] + c1 * control[o1 + i] + c2 * control[o2 + i] + c3 * control[o3 + i];
		});
		return slices;
	}

	/// <param name="phase">Gait phase in [0, 1).</param>
	public void Predict(float[] input, float phase, float[] output, Scratch s)
	{
		for (int i = 0; i < InputSize; i++) s.X[i] = (input[i] - _inputMean[i]) / _inputStd[i];
		int slice = Math.Clamp((int)(phase * Slices), 0, Slices - 1);
		Layer(_weights[0][slice], _biases[0][slice], s.X, s.H0, true);
		Layer(_weights[1][slice], _biases[1][slice], s.H0, s.H1, true);
		Layer(_weights[2][slice], _biases[2][slice], s.H1, output, false);
		for (int i = 0; i < OutputSize; i++) output[i] = output[i] * _outputStd[i] + OutputMean[i];
	}

	private static void Layer(float[] w, float[] b, float[] x, float[] y, bool elu)
	{
		int cols = x.Length, simd = Vector<float>.Count, unrolled = cols - cols % (4 * simd);
		for (int r = 0; r < y.Length; r++)
		{
			int o = r * cols;
			Vector<float> s0 = Vector<float>.Zero, s1 = s0, s2 = s0, s3 = s0;
			for (int i = 0; i < unrolled; i += 4 * simd)
			{
				s0 += new Vector<float>(x, i) * new Vector<float>(w, o + i);
				s1 += new Vector<float>(x, i + simd) * new Vector<float>(w, o + i + simd);
				s2 += new Vector<float>(x, i + 2 * simd) * new Vector<float>(w, o + i + 2 * simd);
				s3 += new Vector<float>(x, i + 3 * simd) * new Vector<float>(w, o + i + 3 * simd);
			}
			float v = b[r] + Vector.Dot(s0 + s1 + s2 + s3, Vector<float>.One);
			for (int i = unrolled; i < cols; i++) v += w[o + i] * x[i];
			y[r] = elu && v < 0f ? MathF.Exp(v) - 1f : v;
		}
	}
}
