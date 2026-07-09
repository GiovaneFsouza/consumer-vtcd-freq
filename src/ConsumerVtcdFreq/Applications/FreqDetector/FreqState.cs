using System;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Applications.FreqDetector
{
    /// <summary>
    /// Máquina de estados para detecção de eventos de frequência de uma PMU.
    ///
    /// Fluxo:
    ///   Normal → Candidate  (EMA cruza limiar de entrada: &lt;59.8 ou &gt;60.2 Hz)
    ///   Candidate → Normal  (EMA se recupera antes de 100 ms → falso alarme)
    ///   Candidate → InEvent (EMA se mantém fora da banda por ≥100 ms → evento confirmado)
    ///   InEvent → Normal    (EMA cruza 60.1 Hz na direção de recuperação, ou timeout 60 s)
    /// </summary>
    public class FreqState
    {
        // ============================
        // ESTADOS
        // ============================
        private enum State { Normal, Candidate, InEvent }

        private State  _state = State.Normal;
        private string? _kind = null; // "UNDERFREQUENCY" | "OVERFREQUENCY"

        // EMA
        private double _ema     = double.NaN;
        private double _emaPrev = double.NaN;

        // Timestamps
        private DateTime? _tPrev      = null;
        private DateTime? _tCandidate = null; // instante da primeira travessia do limiar (interpolado)
        private DateTime? _tEvent     = null; // mesmo que _tCandidate, registrado ao confirmar

        // Extremos (valor bruto, não EMA)
        private double? _freqMin = null;
        private double? _freqMax = null;

        // Quality flags
        private bool _startUncertain   = false;
        private bool _hadInvalidFrames = false;
        private bool _hadLostFrames    = false;

        private static readonly double _gapToleranceMs = Config.FRAME_MS * 1.5;

        // ============================
        // HELPERS
        // ============================
        private static DateTime InterpTime(DateTime t0, double v0, DateTime t1, double v1, double vth)
        {
            if (Math.Abs(v1 - v0) < 1e-12) return t1;
            double frac = (vth - v0) / (v1 - v0);
            frac = Math.Max(0, Math.Min(1, frac));
            return t0 + TimeSpan.FromTicks((long)((t1 - t0).Ticks * frac));
        }

        private void UpdateExtremes(double raw)
        {
            if (_freqMin == null || raw < _freqMin) _freqMin = raw;
            if (_freqMax == null || raw > _freqMax) _freqMax = raw;
        }

        private EventFreq BuildEvent(string pmuId, DateTime end, bool endUncertain, bool timedOut)
        {
            double durMs = (end - _tEvent!.Value).TotalMilliseconds;
            return new EventFreq
            {
                Pmu              = pmuId,
                Kind             = _kind!,
                Start            = _tEvent.Value,
                End              = end,
                DurationMs       = durMs,
                FreqMin          = _freqMin,
                FreqMax          = _freqMax,
                StartUncertain   = _startUncertain,
                EndUncertain     = endUncertain,
                HadInvalidFrames = _hadInvalidFrames,
                HadLostFrames    = _hadLostFrames,
                TimedOut         = timedOut
            };
        }

        private void ResetEvent()
        {
            _state           = State.Normal;
            _kind            = null;
            _tCandidate      = null;
            _tEvent          = null;
            _freqMin         = null;
            _freqMax         = null;
            _startUncertain  = false;
            _hadInvalidFrames = false;
            _hadLostFrames    = false;
        }

        // ============================
        // UPDATE PRINCIPAL
        // ============================
        public EventFreq? Update(string pmuId, DateTime ts, double? rawFreq)
        {
            bool freqGood = rawFreq.HasValue && !double.IsNaN(rawFreq.Value);

            // Frame inválido / NaN
            if (!freqGood)
            {
                if (_state != State.Normal)
                    _hadInvalidFrames = true;

                _tPrev   = ts;
                return null;
            }

            double raw = rawFreq!.Value;

            // ============================
            // DETECÇÃO DE GAP
            // ============================
            if (_tPrev != null && _state != State.Normal)
            {
                double gapMs = (ts - _tPrev.Value).TotalMilliseconds;
                if (gapMs > _gapToleranceMs)
                    _hadLostFrames = true;
            }

            // ============================
            // ATUALIZA EMA
            // ============================
            _emaPrev = _ema;

            if (double.IsNaN(_ema))
                _ema = raw;   // inicialização
            else
                _ema = Config.FREQ_EMA_ALPHA * raw + (1.0 - Config.FREQ_EMA_ALPHA) * _ema;

            // Primeiro frame — só inicializa
            if (_tPrev == null)
            {
                _tPrev = ts;
                return null;
            }

            EventFreq? ev = null;

            switch (_state)
            {
                // ============================
                // NORMAL
                // ============================
                case State.Normal:
                {
                    bool outLow  = _ema < Config.FREQ_ENTRY_LOW;
                    bool outHigh = _ema > Config.FREQ_ENTRY_HIGH;

                    if (outLow || outHigh)
                    {
                        _kind  = outLow ? "UNDERFREQUENCY" : "OVERFREQUENCY";
                        _state = State.Candidate;

                        double vth = outLow ? Config.FREQ_ENTRY_LOW : Config.FREQ_ENTRY_HIGH;

                        // Interpola instante de travessia usando EMA anterior e atual
                        bool prevEmaGood = !double.IsNaN(_emaPrev);
                        bool prevInBand  = prevEmaGood &&
                                           _emaPrev >= Config.FREQ_ENTRY_LOW &&
                                           _emaPrev <= Config.FREQ_ENTRY_HIGH;

                        if (prevInBand)
                        {
                            _startUncertain = false;
                            _tCandidate = InterpTime(_tPrev!.Value, _emaPrev, ts, _ema, vth);
                        }
                        else
                        {
                            _startUncertain = true;
                            _tCandidate = ts;
                        }

                        _freqMin = raw;
                        _freqMax = raw;
                    }
                    break;
                }

                // ============================
                // CANDIDATE (aguardando 100 ms)
                // ============================
                case State.Candidate:
                {
                    UpdateExtremes(raw);

                    // Recuperação antes dos 100 ms → falso alarme
                    // Usa threshold de SAÍDA para evitar oscilação na borda de entrada
                    bool recoveredEarly = _kind == "UNDERFREQUENCY"
                        ? _ema >= Config.FREQ_EXIT_LOW    // 59.9 Hz
                        : _ema <= Config.FREQ_EXIT_HIGH;  // 60.1 Hz

                    if (recoveredEarly)
                    {
                        ResetEvent();
                        break;
                    }

                    // Confirmação após 100 ms → evento oficial
                    double candidateMs = (ts - _tCandidate!.Value).TotalMilliseconds;
                    if (candidateMs >= Config.FREQ_MIN_MS)
                    {
                        _state  = State.InEvent;
                        _tEvent = _tCandidate;
                    }
                    break;
                }

                // ============================
                // IN EVENT
                // ============================
                case State.InEvent:
                {
                    UpdateExtremes(raw);

                    // Timeout
                    double eventMs = (ts - _tEvent!.Value).TotalMilliseconds;
                    if (eventMs >= Config.FREQ_TIMEOUT_MS)
                    {
                        ev = BuildEvent(pmuId, ts, endUncertain: true, timedOut: true);
                        ResetEvent();
                        break;
                    }

                    // Saída: EMA cruza o limiar de recuperação na direção correta
                    bool exited = _kind == "UNDERFREQUENCY"
                        ? _ema >= Config.FREQ_EXIT_LOW     // subfreq: recupera acima de 59.9
                        : _ema <= Config.FREQ_EXIT_HIGH;   // sobrefreq: recupera abaixo de 60.1

                    if (exited)
                    {
                        DateTime tExit;
                        bool endUncertain;

                        bool prevEmaGood = !double.IsNaN(_emaPrev);
                        double vthExit   = _kind == "UNDERFREQUENCY"
                            ? Config.FREQ_EXIT_LOW
                            : Config.FREQ_EXIT_HIGH;

                        if (prevEmaGood)
                        {
                            tExit = InterpTime(_tPrev!.Value, _emaPrev, ts, _ema, vthExit);
                            endUncertain = false;
                        }
                        else
                        {
                            tExit = ts;
                            endUncertain = true;
                        }

                        ev = BuildEvent(pmuId, tExit, endUncertain: endUncertain, timedOut: false);
                        ResetEvent();
                    }
                    break;
                }
            }

            _tPrev = ts;
            return ev;
        }
    }
}
