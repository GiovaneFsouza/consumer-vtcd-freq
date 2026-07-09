using System;
using Xunit;
using ConsumerVtcdFreq.Applications.VTCD;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Tests
{
    public class ClassifyTests
    {
        private static readonly double Lower = Config.BAND_500KV.Item1; // 0.945
        private static readonly double Upper = Config.BAND_500KV.Item2; // 1.155

        private static EventVTCD Sag(double vmin, double durationMs) => new EventVTCD
        {
            Pmu = "RSSPA2_525_PM_02",
            Phase = "VA",
            Kind = "AFUNDAMENTO",
            Start = DateTime.UtcNow,
            End = DateTime.UtcNow.AddMilliseconds(durationMs),
            DurationMs = durationMs,
            Vmin = vmin,
            Lower = Lower,
            Upper = Upper
        };

        private static EventVTCD Swell(double vmax, double durationMs) => new EventVTCD
        {
            Pmu = "RSSPA2_525_PM_02",
            Phase = "VA",
            Kind = "ELEVACAO",
            Start = DateTime.UtcNow,
            End = DateTime.UtcNow.AddMilliseconds(durationMs),
            DurationMs = durationMs,
            Vmax = vmax,
            Lower = Lower,
            Upper = Upper
        };

        // ============================
        // DURAÇÃO
        // ============================

        [Fact]
        public void Classify_DurationBelowOneCycle_ReturnsNull()
        {
            var ev = Sag(0.5, Config.CYCLE_MS - 1);
            Assert.Null(Classify.ClassifyEventOns97(ev));
        }

        [Fact]
        public void Classify_DurationAboveTemporary_ReturnsNull()
        {
            var ev = Sag(0.5, Config.TEMPORARY_MAX_MS + 1);
            Assert.Null(Classify.ClassifyEventOns97(ev));
        }

        // ============================
        // INTERRUPÇÃO (Vmin < 0.10)
        // ============================

        [Fact]
        public void Classify_Interruption_Momentary_IsIMT()
        {
            var ev = Sag(0.05, 500);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.NotNull(info);
            Assert.Equal("IMT", info!.Tipo);
            Assert.Equal("MOMENTÂNEA", info.Faixa);
        }

        [Fact]
        public void Classify_Interruption_Temporary_IsITT()
        {
            var ev = Sag(0.05, 5000);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.NotNull(info);
            Assert.Equal("ITT", info!.Tipo);
            Assert.Equal("TEMPORÁRIA", info.Faixa);
        }

        // ============================
        // AFUNDAMENTO (0.10 <= Vmin < 0.90)
        // ============================

        [Fact]
        public void Classify_Sag_Momentary_IsAMT()
        {
            var ev = Sag(0.50, 500);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.NotNull(info);
            Assert.Equal("AMT", info!.Tipo);
            Assert.Equal("MOMENTÂNEA", info.Faixa);
        }

        [Fact]
        public void Classify_Sag_Temporary_IsATT()
        {
            var ev = Sag(0.50, 5000);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.NotNull(info);
            Assert.Equal("ATT", info!.Tipo);
            Assert.Equal("TEMPORÁRIA", info.Faixa);
        }

        [Fact]
        public void Classify_Sag_VminAboveSagMax_ReturnsNull()
        {
            // Vmin entre a banda da PMU (0.945) e 0.90 → não classifica
            var ev = Sag(0.92, 500);
            Assert.Null(Classify.ClassifyEventOns97(ev));
        }

        // ============================
        // ELEVAÇÃO (Vmax > 1.10)
        // ============================

        [Fact]
        public void Classify_Swell_Momentary_IsEMT()
        {
            var ev = Swell(1.20, 500);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.NotNull(info);
            Assert.Equal("EMT", info!.Tipo);
            Assert.Equal("MOMENTÂNEA", info.Faixa);
        }

        [Fact]
        public void Classify_Swell_Temporary_IsETT()
        {
            var ev = Swell(1.20, 5000);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.NotNull(info);
            Assert.Equal("ETT", info!.Tipo);
            Assert.Equal("TEMPORÁRIA", info.Faixa);
        }

        [Fact]
        public void Classify_Swell_VmaxBelowSwellMin_ReturnsNull()
        {
            var ev = Swell(1.05, 500);
            Assert.Null(Classify.ClassifyEventOns97(ev));
        }

        // ============================
        // LIMITES EXATOS
        // ============================

        [Fact]
        public void Classify_Duration_ExactlyOneCycle_Classifies()
        {
            var ev = Sag(0.5, Config.CYCLE_MS);
            Assert.NotNull(Classify.ClassifyEventOns97(ev));
        }

        [Fact]
        public void Classify_Duration_ExactlyMomentaryMax_IsMomentary()
        {
            var ev = Sag(0.5, Config.MOMENTARY_MAX_MS);
            var info = Classify.ClassifyEventOns97(ev);
            Assert.Equal("MOMENTÂNEA", info!.Faixa);
        }
    }
}
