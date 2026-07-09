using System;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Applications.VTCD
{
    public class EventClassification
    {
        public string Tipo { get; set; } = "";
        public string Faixa { get; set; } = "";
        public double DurMs { get; set; }

        public double? VminPu { get; set; }
        public double? VmaxPu { get; set; }

        public double LowerPu { get; set; }
        public double UpperPu { get; set; }

        public DateTime Inicio { get; set; }
        public DateTime Fim { get; set; }

        public string Pmu { get; set; } = "";
        public string Phase { get; set; } = "";
        public string Kind { get; set; } = "";
    }

    public static class Classify
    {
        public static EventClassification? ClassifyEventOns97(EventVTCD ev)
        {
            double d = ev.DurationMs;

            // ============================
            // DURAÇÃO
            // ============================
            if (d < Config.CYCLE_MS)
                return null;

            string faixa;

            if (d <= Config.MOMENTARY_MAX_MS)
                faixa = "MOMENTÂNEA";
            else if (d <= Config.TEMPORARY_MAX_MS)
                faixa = "TEMPORÁRIA";
            else
                return null;

            string tipo;

            // ============================
            // AFUNDAMENTO
            // ============================
            if (ev.Kind == "AFUNDAMENTO")
            {
                if (!ev.Vmin.HasValue)
                    return null;

                double v = ev.Vmin.Value;

                if (v < Config.INTERRUPTION_PU)
                {
                    tipo = (faixa == "MOMENTÂNEA") ? "IMT" : "ITT";
                }
                else if (v >= Config.SAG_MIN_PU && v < Config.SAG_MAX_PU)
                {
                    tipo = (faixa == "MOMENTÂNEA") ? "AMT" : "ATT";
                }
                else
                {
                    return null;
                }
            }
            // ============================
            // ELEVAÇÃO
            // ============================
            else if (ev.Kind == "ELEVACAO")
            {
                if (!ev.Vmax.HasValue)
                    return null;

                double v = ev.Vmax.Value;

                if (v > Config.SWELL_MIN_PU)
                {
                    tipo = (faixa == "MOMENTÂNEA") ? "EMT" : "ETT";
                }
                else
                {
                    return null;
                }
            }
            else
            {
                return null;
            }

            // ============================
            // RESULTADO
            // ============================
            return new EventClassification
            {
                Tipo = tipo,
                Faixa = faixa,
                DurMs = d,

                VminPu = ev.Vmin,
                VmaxPu = ev.Vmax,

                LowerPu = ev.Lower,
                UpperPu = ev.Upper,

                Inicio = ev.Start,
                Fim = ev.End,

                Pmu = ev.Pmu,
                Phase = ev.Phase,
                Kind = ev.Kind
            };
        }
    }
}