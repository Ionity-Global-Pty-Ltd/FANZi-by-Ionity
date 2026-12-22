using System;
using System.Collections.Generic;
using System.Linq;

namespace Fanzi.FanControl.AI.Watcher;

/// <summary>
/// Watcher's small native "neuro" half — a Neumathway-style Graph Attention + GRU cell written by hand in C#
/// (no NuGet packages, no Python runtime, no network, no model downloads). It is deliberately tiny: fixed
/// deterministic weights, 8 telemetry signals, 8 recurrent units. It only produces an anomaly score and
/// attention weights over the relation graph; the symbolic verifier is what Watcher is allowed to SAY.
/// This is NOT the 2.47M-parameter pretrained Neumathway checkpoint.
/// </summary>
public sealed class WatcherAttentionGru
{
    public const int SignalCount = 8;
    public const int HiddenSize = 8;
    private const int InputSize = SignalCount * 2; // raw signal vector + attention message vector

    /// <summary>Names of the 8 signals, in vector order.</summary>
    public static readonly string[] SignalNames = { "CPU temp", "CPU load", "CPU fan", "GPU temp", "GPU load", "VRAM", "RAM", "Health pressure" };

    // Relation graph: (source index, target index, relation kind).
    private static readonly (int From, int To, string Kind)[] Edges =
    {
        (1, 0, "heats"),      // CPU load -> CPU temp
        (2, 0, "cools"),      // CPU fan -> CPU temp
        (4, 3, "heats"),      // GPU load -> GPU temp
        (5, 3, "pressures"),  // VRAM -> GPU temp
        (5, 7, "pressures"),  // VRAM -> health pressure
        (3, 7, "threatens"),  // GPU temp -> health pressure
        (0, 7, "threatens"),  // CPU temp -> health pressure
        (6, 7, "pressures"),  // RAM -> health pressure
    };

    private readonly double[] _attSrc = new double[SignalCount];
    private readonly double[] _attDst = new double[SignalCount];
    private readonly double[] _edgeBias = new double[Edges.Length];

    private readonly double[,] _wz = new double[HiddenSize, InputSize];
    private readonly double[,] _uz = new double[HiddenSize, HiddenSize];
    private readonly double[,] _wr = new double[HiddenSize, InputSize];
    private readonly double[,] _ur = new double[HiddenSize, HiddenSize];
    private readonly double[,] _wh = new double[HiddenSize, InputSize];
    private readonly double[,] _uh = new double[HiddenSize, HiddenSize];
    private readonly double[] _bz = new double[HiddenSize];
    private readonly double[] _br = new double[HiddenSize];
    private readonly double[] _bh = new double[HiddenSize];
    private readonly double[] _out = new double[HiddenSize];
    private readonly double[] _hidden = new double[HiddenSize];

    public WatcherAttentionGru(int seed = 1515)
    {
        // Tiny deterministic LCG -> weights in [-0.9, 0.9] scaled by fan-in. Same weights on every run / machine.
        uint state = (uint)seed;
        double Next()
        {
            state = state * 1664525u + 1013904223u;
            return ((state >> 8) & 0xFFFF) / 32767.5 - 1.0;
        }
        double[,] Matrix(int rows, int cols, double scale)
        {
            var m = new double[rows, cols];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    m[r, c] = Next() * scale;
            return m;
        }

        for (int i = 0; i < SignalCount; i++) { _attSrc[i] = 0.6 + Next() * 0.25; _attDst[i] = Next() * 0.3; }
        for (int e = 0; e < Edges.Length; e++) _edgeBias[e] = 0.35 + Next() * 0.2;

        _wz = Matrix(HiddenSize, InputSize, 0.45); _uz = Matrix(HiddenSize, HiddenSize, 0.30);
        _wr = Matrix(HiddenSize, InputSize, 0.45); _ur = Matrix(HiddenSize, HiddenSize, 0.30);
        _wh = Matrix(HiddenSize, InputSize, 0.45); _uh = Matrix(HiddenSize, HiddenSize, 0.30);
        for (int i = 0; i < HiddenSize; i++)
        {
            _bz[i] = -0.1 + Next() * 0.2;
            _br[i] = 0.2 + Next() * 0.2;
            _bh[i] = Next() * 0.2;
            _out[i] = (0.9 + Next() * 0.4) / HiddenSize;
        }
    }

    public sealed record Result(double AnomalyScore, IReadOnlyList<WatcherRelation> Relations);

    /// <summary>Runs attention over the relation graph + one GRU step and returns the anomaly score and edges.</summary>
    public Result Evaluate(WatcherObservation obs)
    {
        // 1) Normalise signals into [0,1]; missing readings are neutral (0.25, not alarming).
        double N(double? v, double min, double max, double missing = 0.25)
        {
            if (v is not double d || !double.IsFinite(d)) return missing;
            return Math.Clamp((d - min) / (max - min), 0.0, 1.0);
        }

        var x = new double[SignalCount];
        x[0] = N(obs.CpuTempC, 30, 100);
        x[1] = N(obs.CpuLoadPercent, 0, 100);
        x[2] = N(obs.CpuFanRpm, 0, 2000);
        x[3] = N(obs.GpuTempC, 30, 100);
        x[4] = N(obs.GpuLoadPercent, 0, 100);
        x[5] = obs.VramUsedMb is double u && obs.VramTotalMb is double t && t > 0 ? Math.Clamp(u / t, 0, 1) : 0.25;
        x[6] = N(obs.RamUsedPercent, 0, 100);
        x[7] = obs.HealthScore is double h ? Math.Clamp(1.0 - h / 100.0, 0, 1) : 0.25;

        // 2) Graph attention: softmax per target node over incoming relation edges.
        var message = new double[SignalCount];
        var relations = new List<WatcherRelation>();
        foreach (var group in Edges.Select((e, idx) => (Edge: e, Index: idx)).GroupBy(t => t.Edge.To))
        {
            int target = group.Key;
            var items = group.Select(t =>
            {
                double weight = Math.Max(0.05, x[t.Edge.From] * 0.9 + 0.1);
                double logit = _attSrc[t.Edge.From] * x[t.Edge.From] + _attDst[target] * x[target] + _edgeBias[t.Index] * weight;
                return (t.Edge, weight, logit);
            }).ToList();
            double maxLogit = items.Max(i => i.logit);
            double sumExp = items.Sum(i => Math.Exp(i.logit - maxLogit));
            double agg = 0;
            foreach (var (edge, weight, logit) in items)
            {
                double alpha = Math.Exp(logit - maxLogit) / sumExp;
                agg += alpha * weight * x[edge.From];
                relations.Add(new WatcherRelation(SignalNames[edge.From], SignalNames[edge.To], edge.Kind, weight, alpha));
            }
            message[target] = Math.Clamp(agg, 0, 1);
        }

        // 3) Input vector = [signals, attention messages].
        var input = new double[InputSize];
        Array.Copy(x, 0, input, 0, SignalCount);
        Array.Copy(message, 0, input, SignalCount, SignalCount);

        // 4) One GRU step: z = sigmoid(Wz x + Uz h + bz), r = sigmoid(Wr x + Ur h + br),
        //    h~ = tanh(Wh x + Uh (r * h) + bh), h = (1 - z) * h + z * h~.
        var hNext = new double[HiddenSize];
        for (int i = 0; i < HiddenSize; i++)
        {
            double z = Sigmoid(Row(_wz, i, input) + Row(_uz, i, _hidden) + _bz[i]);
            double r = Sigmoid(Row(_wr, i, input) + Row(_ur, i, _hidden) + _br[i]);
            double rh = 0;
            for (int j = 0; j < HiddenSize; j++) rh += _uh[i, j] * (r * _hidden[j]);
            double hTilde = Math.Tanh(Row(_wh, i, input) + rh + _bh[i]);
            hNext[i] = (1 - z) * _hidden[i] + z * hTilde;
        }
        Array.Copy(hNext, _hidden, HiddenSize);

        double score = 0;
        for (int i = 0; i < HiddenSize; i++) score += _out[i] * _hidden[i];
        double anomaly = Math.Clamp(Sigmoid(score - 0.55) * 1.15, 0, 1);

        return new Result(anomaly, relations.OrderByDescending(r => r.Weight * x[Array.IndexOf(SignalNames, r.From)]).ToList());
    }

    private static double Row(double[,] m, int row, double[] v)
    {
        double sum = 0;
        for (int j = 0; j < v.Length; j++) sum += m[row, j] * v[j];
        return sum;
    }

    private static double Sigmoid(double v)
    {
        if (v >= 0) { double e = Math.Exp(-v); return 1.0 / (1.0 + e); }
        double e2 = Math.Exp(v);
        return e2 / (1.0 + e2);
    }

    /// <summary>Resets the recurrent state (called when Watcher is restarted / tests need a clean slate).</summary>
    public void Reset() => Array.Clear(_hidden, 0, _hidden.Length);
}
