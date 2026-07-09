using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Applications.VTCD
{
    // ============================
    // EVENTO
    // ============================
    public class EventVTCD
    {
        public string Pmu { get; set; } = "";
        public string Phase { get; set; } = "";
        public string Kind { get; set; } = ""; // AFUNDAMENTO | ELEVACAO
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public double DurationMs { get; set; }
        public double? Vmin { get; set; }
        public double? Vmax { get; set; }
        public double Lower { get; set; }
        public double Upper { get; set; }

        // ============================
        // QUALIDADE
        // ============================
        public bool StartUncertain { get; set; }   // bit 0
        public bool EndUncertain { get; set; }     // bit 1
        public bool HadInvalidFrames { get; set; } // bit 2
        public bool HadLostFrames { get; set; }    // bit 3
        public bool TimedOut { get; set; }         // bit 4

        public byte Quality => (byte)(
            (StartUncertain   ? (1 << 0) : 0) |
            (EndUncertain     ? (1 << 1) : 0) |
            (HadInvalidFrames ? (1 << 2) : 0) |
            (HadLostFrames    ? (1 << 3) : 0) |
            (TimedOut         ? (1 << 4) : 0)
        );
    }

    // ============================
    // PHASE STATE
    // ============================
    public class PhaseState
    {
        public string Phase;

        private bool _inEvent = false;
        private string? _kind = null;

        private DateTime? _tPrev = null;
        private double? _vPrev = null;

        private DateTime? _tEntry = null;
        private double? _vmin = null;
        private double? _vmax = null;

        private double _lower;
        private double _upper;

        // quality tracking
        private bool _startUncertain = false;
        private bool _hadInvalidFrames = false;
        private bool _hadLostFrames = false;

        // gap > 1.5 frame periods → lost frame
        private static readonly double _gapToleranceMs = Config.FRAME_MS * 1.5;

        public PhaseState(string phase)
        {
            Phase = phase;
        }

        private static bool IsGood(double? v) => v.HasValue && !double.IsNaN(v.Value);

        private static DateTime InterpTime(DateTime t0, double v0, DateTime t1, double v1, double vth)
        {
            if (v1 == v0) return t1;

            double frac = (vth - v0) / (v1 - v0);
            frac = Math.Max(0, Math.Min(1, frac));

            return t0 + TimeSpan.FromTicks((long)((t1 - t0).Ticks * frac));
        }

        private void ResetEventState()
        {
            _inEvent = false;
            _kind = null;
            _tEntry = null;
            _vmin = null;
            _vmax = null;
            _startUncertain = false;
            _hadInvalidFrames = false;
            _hadLostFrames = false;
        }

        public EventVTCD? Update(DateTime ts, double? v, double lower, double upper, string pmuId)
        {
            EventVTCD? ev = null;
            _lower = lower;
            _upper = upper;

            bool vGood = IsGood(v);
            bool prevGood = IsGood(_vPrev);

            // Frame gap detection (only matters during events)
            if (_tPrev != null && _inEvent)
            {
                double gapMs = (ts - _tPrev.Value).TotalMilliseconds;
                if (gapMs > _gapToleranceMs)
                    _hadLostFrames = true;
            }

            // First frame
            if (_tPrev == null)
            {
                _tPrev = ts;
                _vPrev = v;
                return null;
            }

            // NaN/null frame during event → invalid data
            if (_inEvent && !vGood)
                _hadInvalidFrames = true;

            // ============================
            // TIMEOUT
            // ============================
            if (_inEvent && _tEntry != null)
            {
                double eventMs = (ts - _tEntry.Value).TotalMilliseconds;

                if (eventMs >= Config.TIMEOUT_MS)
                {
                    ev = new EventVTCD
                    {
                        Pmu = pmuId,
                        Phase = Phase,
                        Kind = _kind!,
                        Start = _tEntry.Value,
                        End = ts,
                        DurationMs = eventMs,
                        Vmin = _vmin,
                        Vmax = _vmax,
                        Lower = lower,
                        Upper = upper,
                        StartUncertain = _startUncertain,
                        EndUncertain = true,
                        HadInvalidFrames = _hadInvalidFrames,
                        HadLostFrames = _hadLostFrames,
                        TimedOut = true
                    };

                    ResetEventState();
                    _tPrev = ts;
                    _vPrev = v;
                    return ev;
                }
            }

            // ============================
            // ENTRADA NO EVENTO
            // ============================
            if (!_inEvent && vGood)
            {
                bool nowOut = v!.Value < lower || v.Value > upper;

                if (nowOut)
                {
                    _inEvent = true;
                    _kind = (v.Value < lower) ? "AFUNDAMENTO" : "ELEVACAO";
                    double vth = (_kind == "AFUNDAMENTO") ? lower : upper;

                    bool prevIn = prevGood && (_vPrev!.Value >= lower && _vPrev.Value <= upper);

                    if (prevIn)
                    {
                        _startUncertain = false;
                        _tEntry = InterpTime(_tPrev!.Value, _vPrev!.Value, ts, v.Value, vth);
                    }
                    else
                    {
                        // Previous was NaN or already out-of-band — uncertain start
                        _startUncertain = true;
                        _tEntry = ts;
                    }

                    _vmin = (_kind == "AFUNDAMENTO") ? (double?)v.Value : null;
                    _vmax = (_kind == "ELEVACAO")    ? (double?)v.Value : null;

                    if (Config.DEBUG)
                        Console.WriteLine($"[vtcd] {pmuId} {Phase} entrou {_kind}");
                }
            }

            // ============================
            // ATUALIZA DURANTE EVENTO
            // ============================
            if (_inEvent && vGood)
            {
                if (_kind == "AFUNDAMENTO")
                {
                    if (_vmin == null || v!.Value < _vmin) _vmin = v!.Value;
                }
                else
                {
                    if (_vmax == null || v!.Value > _vmax) _vmax = v!.Value;
                }
            }

            // ============================
            // SAÍDA DO EVENTO
            // ============================
            if (_inEvent && vGood)
            {
                bool nowIn = v!.Value >= lower && v.Value <= upper;

                if (nowIn)
                {
                    bool endUncertain;
                    DateTime tExit;

                    bool prevOut = prevGood && (_vPrev!.Value < lower || _vPrev.Value > upper);

                    if (prevOut)
                    {
                        endUncertain = false;
                        double vth = (_kind == "AFUNDAMENTO") ? lower : upper;
                        tExit = InterpTime(_tPrev!.Value, _vPrev!.Value, ts, v.Value, vth);
                    }
                    else
                    {
                        // Previous was NaN — uncertain end
                        endUncertain = true;
                        tExit = ts;
                    }

                    double durationMs = (tExit - _tEntry!.Value).TotalMilliseconds;

                    ev = new EventVTCD
                    {
                        Pmu = pmuId,
                        Phase = Phase,
                        Kind = _kind!,
                        Start = _tEntry.Value,
                        End = tExit,
                        DurationMs = durationMs,
                        Vmin = _vmin,
                        Vmax = _vmax,
                        Lower = lower,
                        Upper = upper,
                        StartUncertain = _startUncertain,
                        EndUncertain = endUncertain,
                        HadInvalidFrames = _hadInvalidFrames,
                        HadLostFrames = _hadLostFrames,
                        TimedOut = false
                    };

                    if (Config.DEBUG)
                        Console.WriteLine($"[vtcd] {pmuId} {Phase} saiu {_kind}");

                    ResetEventState();
                }
            }

            _tPrev = ts;
            _vPrev = v;

            return ev;
        }
    }

    // ============================
    // DETECTOR
    // ============================
    public class VTCDDetector
    {
        private Dictionary<string, PhaseState> _states = new()
        {
            {"VA", new PhaseState("VA")},
            {"VB", new PhaseState("VB")},
            {"VC", new PhaseState("VC")}
        };

        public List<EventVTCD> Feed(string pmuId, DateTime ts, Dictionary<string, double> values)
        {
            var (lower, upper) = Config.BandForPmu(pmuId);

            var events = new List<EventVTCD>();

            foreach (var ph in new[] { "VA", "VB", "VC" })
            {
                double raw = values.ContainsKey(ph) ? values[ph] : double.NaN;
                double? v = double.IsNaN(raw) ? (double?)null : raw;

                var ev = _states[ph].Update(ts, v, lower, upper, pmuId);

                if (ev != null)
                    events.Add(ev);
            }

            return events;
        }
    }

    // ============================
    // GERENCIADOR GLOBAL
    // ============================
    public static class Detector
    {
        private static readonly ConcurrentDictionary<string, VTCDDetector> _detectors = new();

        public static VTCDDetector Get(string pmuId) =>
            _detectors.GetOrAdd(pmuId, _ => new VTCDDetector());
    }
}
