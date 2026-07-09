using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using ConsumerVtcdFreq.Shared;
using ConsumerVtcdFreq.Publication;
using ConsumerVtcdFreq.Applications.VTCD;
using ConsumerVtcdFreq.Applications.FreqDetector;

namespace ConsumerVtcdFreq.Preprocessing
{
    // ============================
    // FLAG DIAGNOSTICS
    // Agrega flags inválidos por PMU e salva CSV a cada minuto
    // ============================
    internal static class FlagDiag
    {
        private static readonly object _lock = new();
        private static readonly string _path = Path.Combine(
            AppContext.BaseDirectory, $"flag_diag_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv");

        // pmuId → (flagValue → contagem)
        private static readonly ConcurrentDictionary<string, ConcurrentDictionary<int, int>> _counts = new();
        private static DateTime _lastFlush = DateTime.UtcNow;
        private static bool _headerWritten = false;

        public static void Record(string pmuId, int flagValue)
        {
            var pmuCounts = _counts.GetOrAdd(pmuId, _ => new ConcurrentDictionary<int, int>());
            pmuCounts.AddOrUpdate(flagValue, 1, (_, old) => old + 1);

            if ((DateTime.UtcNow - _lastFlush).TotalMinutes >= 1)
                Flush();
        }

        private static void Flush()
        {
            lock (_lock)
            {
                if ((DateTime.UtcNow - _lastFlush).TotalMinutes < 1) return;
                _lastFlush = DateTime.UtcNow;

                using var w = new StreamWriter(_path, append: true);
                if (!_headerWritten)
                {
                    w.WriteLine("timestamp,pmu,flag_value,count");
                    _headerWritten = true;
                }

                string ts = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
                foreach (var (pmuId, flags) in _counts)
                    foreach (var (flag, count) in flags)
                        w.WriteLine($"{ts},{pmuId},{flag},{count}");
            }
        }
    }

    public static class FrameBuilder
    {
        // ============================
        // CONVERSÃO ROBUSTA
        // ============================

        private static double ToDouble(object? x)
        {
            if (x == null)
                return double.NaN;

            try
            {
                if (x is double d)   return d;
                if (x is float f)    return f;
                if (x is int i)      return i;
                if (x is long l)     return l;
                if (x is decimal dec) return (double)dec;

                if (x is IConvertible)
                    return Convert.ToDouble(x, CultureInfo.InvariantCulture);

                var s = x.ToString();

                if (string.IsNullOrWhiteSpace(s))
                    return double.NaN;

                s = s.Replace(",", ".");

                if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double result))
                    return result;

                return double.NaN;
            }
            catch
            {
                return double.NaN;
            }
        }

        // ============================
        // CONVERSÃO PU
        // ============================

        private static double RawToPu(double raw, double? vbaseKv)
        {
            if (double.IsNaN(raw) || vbaseKv == null || vbaseKv <= 0)
                return double.NaN;

            double vKv = raw * Config.RAW_SCALE_TO_KV;
            return vKv / vbaseKv.Value;
        }

        // ============================
        // MAIN
        // ============================

        public static void EmitFrame(string pmuId, DateTime ts, Dictionary<string, object> pack)
        {
            double vaRaw = ToDouble(pack.ContainsKey("VA") ? pack["VA"] : null);
            double vbRaw = ToDouble(pack.ContainsKey("VB") ? pack["VB"] : null);
            double vcRaw = ToDouble(pack.ContainsKey("VC") ? pack["VC"] : null);

            object? flagRaw = pack.ContainsKey("FLAG") ? pack["FLAG"] : null;

            int flagInt = -1;
            if (flagRaw != null)
            {
                double flagDouble = ToDouble(flagRaw);
                if (!double.IsNaN(flagDouble))
                    flagInt = (int)flagDouble;
            }

            double Fill(string ph, double val)
            {
                if (!double.IsNaN(val)) return val;

                if (Config.EMIT_POLICY == "hold")
                    return State.GetLastValue(pmuId)[ph];

                return double.NaN;
            }

            vaRaw = Fill("VA", vaRaw);
            vbRaw = Fill("VB", vbRaw);
            vcRaw = Fill("VC", vcRaw);

            if (Config.EMIT_POLICY == "skip" &&
                (double.IsNaN(vaRaw) || double.IsNaN(vbRaw) || double.IsNaN(vcRaw) || flagInt == -1))
                return;

            var vbase = Config.VBaseKvByPmu(pmuId);

            double vaPu = RawToPu(vaRaw, vbase);
            double vbPu = RawToPu(vbRaw, vbase);
            double vcPu = RawToPu(vcRaw, vbase);

            if (flagInt != -1 && !Config.FLAG_OK.Contains(flagInt))
            {
                if (Config.EMIT_POLICY == "skip")
                    return;

                FlagDiag.Record(pmuId, flagInt);
                vaPu = vbPu = vcPu = double.NaN;
            }

            double vaUse = vaPu;
            double vbUse = vbPu;
            double vcUse = vcPu;

            var last = State.GetLastValue(pmuId);

            if (!double.IsNaN(vaUse)) last["VA"] = vaUse;
            if (!double.IsNaN(vbUse)) last["VB"] = vbUse;
            if (!double.IsNaN(vcUse)) last["VC"] = vcUse;

            StatusReporter.MarkActive(pmuId);

            if (!double.IsNaN(vaUse) || !double.IsNaN(vbUse) || !double.IsNaN(vcUse))
                StatusReporter.MarkValidData(pmuId, vaUse, vbUse, vcUse);

            if (Config.PRINT_EACH_FRAME)
                Console.WriteLine($"[{pmuId}] {Utils.FormatTs(ts)} | VA={vaUse:F4} VB={vbUse:F4} VC={vcUse:F4} pu");

            // Debug de PMU específica — tensão
            if (!string.IsNullOrEmpty(Config.DEBUG_PMU) && pmuId == Config.DEBUG_PMU)
            {
                Console.WriteLine(
                    $"[debug] {pmuId} {Utils.FormatTs(ts)} | " +
                    $"VA={vaUse.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)} " +
                    $"VB={vbUse.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)} " +
                    $"VC={vcUse.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)} pu");
            }

            // ============================
            // VTCD
            // ============================
            if (Config.ENABLE_VTCD)
            {
                var detector = Detector.Get(pmuId);

                var values = new Dictionary<string, double>
                {
                    {"VA", vaUse},
                    {"VB", vbUse},
                    {"VC", vcUse}
                };

                var events = detector.Feed(pmuId, ts, values);

                foreach (var ev in events)
                    EventRecorder.AppendEvent(ev);
            }

            // ============================
            // FREQUÊNCIA (opcional por PMU)
            // ============================
            if (Config.ENABLE_FREQUENCY && pack.ContainsKey("FREQ"))
            {
                double rawFreq = ToDouble(pack["FREQ"]);

                // Invalida frequência se o FLAG não estiver OK
                if (flagInt != -1 && !Config.FLAG_OK.Contains(flagInt))
                    rawFreq = double.NaN;

                // Sanidade: frequência fora de 45–65 Hz é dado inválido do producer
                if (!double.IsNaN(rawFreq) && (rawFreq < 45.0 || rawFreq > 65.0))
                    rawFreq = double.NaN;

                if (!string.IsNullOrEmpty(Config.DEBUG_PMU) && pmuId == Config.DEBUG_PMU)
                    Console.WriteLine($"[debug] {pmuId} {Utils.FormatTs(ts)} | F={rawFreq.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)} Hz");

                double? freq = double.IsNaN(rawFreq) ? (double?)null : rawFreq;

                var freqEv = FreqDetector.Get(pmuId).Update(pmuId, ts, freq);

                if (freq.HasValue)
                    StatusReporter.MarkValidFreq(pmuId, freq.Value);

                if (freqEv != null)
                    EventRecorder.AppendFreqEvent(freqEv);
            }
        }
    }
}
