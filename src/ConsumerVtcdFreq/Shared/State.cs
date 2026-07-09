using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Shared
{
    // ============================
    // ESTATÍSTICAS ONLINE (Welford)
    // Mantém média e desvio padrão com custo O(1) por frame,
    // sem alocar arrays nem iterar o histórico inteiro.
    // ============================
    public class RunningStats
    {
        private readonly Queue<double> _values;
        private readonly int           _maxSize;
        private double _sum   = 0;
        private double _sumSq = 0;

        public int Count => _values.Count;

        public RunningStats(int maxSize)
        {
            _maxSize = maxSize;
            _values  = new Queue<double>(maxSize + 1);
        }

        public void Push(double v)
        {
            if (_values.Count >= _maxSize)
            {
                double old = _values.Dequeue();
                _sum   -= old;
                _sumSq -= old * old;
            }
            _values.Enqueue(v);
            _sum   += v;
            _sumSq += v * v;
        }

        public (double mean, double std) MeanStd()
        {
            int n = _values.Count;
            if (n < 2) return (double.NaN, double.NaN);

            double mean     = _sum / n;
            double variance = (_sumSq / n) - (mean * mean);
            if (variance < 0) variance = 0; // estabilidade numérica
            return (mean, Math.Sqrt(variance));
        }
    }

    // ============================
    // STATE GLOBAL POR PMU
    // ============================
    public static class State
    {
        // ────────── Locks por PMU ──────────
        private static readonly ConcurrentDictionary<string, object> _locks = new();

        public static object GetLock(string pmuId) =>
            _locks.GetOrAdd(pmuId, _ => new object());

        // ────────── Últimos valores válidos (para política "hold") ──────────
        private static readonly ConcurrentDictionary<string, Dictionary<string, double>> _lastValue = new();

        public static Dictionary<string, double> GetLastValue(string pmuId) =>
            _lastValue.GetOrAdd(pmuId, _ => new Dictionary<string, double>
            {
                {"VA", double.NaN},
                {"VB", double.NaN},
                {"VC", double.NaN}
            });

        // ────────── Estatísticas online por fase (Welford) ──────────
        private static readonly ConcurrentDictionary<string, Dictionary<string, RunningStats>> _stats = new();

        public static Dictionary<string, RunningStats> GetStats(string pmuId) =>
            _stats.GetOrAdd(pmuId, _ => new Dictionary<string, RunningStats>
            {
                {"VA", new RunningStats(Config.ROLL_N)},
                {"VB", new RunningStats(Config.ROLL_N)},
                {"VC", new RunningStats(Config.ROLL_N)}
            });

        public static void PushStats(string pmuId, string phase, double value) =>
            GetStats(pmuId)[phase].Push(value);
    }
}
