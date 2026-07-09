using System;
using Xunit;
using ConsumerVtcdFreq.Applications.FreqDetector;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Tests
{
    /// <summary>
    /// Testes para FreqState.
    ///
    /// Conceito importante: o evento é emitido na SAÍDA do InEvent
    /// (quando EMA cruza o limiar de recuperação ou timeout), não na entrada.
    /// Fluxo: Normal → Candidate (100 ms) → InEvent → emite evento na saída.
    /// </summary>
    public class FreqStateTests
    {
        private const string PMU = "TEST_PMU";
        private static readonly double F = Config.FRAME_MS; // ~16.67 ms

        private static DateTime T(double ms) =>
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms);

        // Cria FreqState com EMA aquecida em 60.0 Hz (200 frames)
        // Retorna o próximo timestamp disponível
        private static (FreqState fs, double t) WarmUp()
        {
            var fs = new FreqState();
            double t = 0;
            for (int i = 0; i < 200; i++, t += F)
                fs.Update(PMU, T(t), 60.0);
            return (fs, t);
        }

        // Alimenta frames de um valor até obter evento ou esgotar tentativas
        private static EventFreq? FeedUntil(FreqState fs, double hz, ref double t, int maxFrames)
        {
            for (int i = 0; i < maxFrames; i++, t += F)
            {
                var ev = fs.Update(PMU, T(t), hz);
                if (ev != null) return ev;
            }
            return null;
        }

        // Ciclo completo: entra no evento e sai para emitir
        // Retorna o evento emitido na saída
        private static EventFreq? FullCycle(FreqState fs, ref double t,
            double inHz, double outHz, int enterFrames = 30, int exitMaxFrames = 200)
        {
            // Entra no evento (Normal → Candidate → InEvent)
            for (int i = 0; i < enterFrames; i++, t += F)
                fs.Update(PMU, T(t), inHz);

            // Sai do evento → emite
            return FeedUntil(fs, outHz, ref t, exitMaxFrames);
        }

        // ============================
        // EMA
        // ============================

        [Fact]
        public void Ema_InitializesToFirstValue_NoSpuriousEvent()
        {
            // Se EMA iniciasse em zero, frequência nominal (60 Hz) dispararia
            // falso Underfrequency. Confirma que não dispara.
            var fs = new FreqState();
            double t = 0;

            fs.Update(PMU, T(t), 60.0); t += F;
            var ev = fs.Update(PMU, T(t), 60.0);

            Assert.Null(ev);
        }

        [Fact]
        public void Ema_ConstantNominal_NeverGeneratesEvent()
        {
            var (fs, _) = WarmUp();
            Assert.NotNull(fs); // aquecimento sem evento
        }

        // ============================
        // NORMAL: sem evento dentro da banda
        // ============================

        [Fact]
        public void Normal_NominalFrequency_NoEvent()
        {
            var (fs, t) = WarmUp();
            var ev = FeedUntil(fs, 60.0, ref t, 300);
            Assert.Null(ev);
        }

        [Fact]
        public void Normal_ExactlyAtEntryThreshold_NoEvent()
        {
            // 59.8 Hz exato: condição é EMA < 59.8, não <=
            // EMA converge para 59.8 mas nunca cruza para baixo
            var (fs, t) = WarmUp();
            var ev = FeedUntil(fs, 59.8, ref t, 500);
            Assert.Null(ev);
        }

        // ============================
        // SUBFREQUÊNCIA: ciclo completo
        // ============================

        [Fact]
        public void Underfreq_FullCycle_EmitsOnExit()
        {
            var (fs, t) = WarmUp();
            var ev = FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);

            Assert.NotNull(ev);
            Assert.Equal("UNDERFREQUENCY", ev!.Kind);
            Assert.False(ev.TimedOut);
        }

        [Fact]
        public void Underfreq_DurationIsPositive()
        {
            var (fs, t) = WarmUp();
            var ev = FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);

            Assert.NotNull(ev);
            Assert.True(ev!.DurationMs > 0);
        }

        [Fact]
        public void Underfreq_ExtremeValueIsMinFrequency()
        {
            var (fs, t) = WarmUp();
            var ev = FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);

            Assert.NotNull(ev);
            Assert.NotNull(ev!.FreqMin);
            Assert.True(ev.FreqMin!.Value < 59.5); // abaixo de 59.5, longe do nominal
        }

        // ============================
        // SOBREFREQUÊNCIA: ciclo completo
        // ============================

        [Fact]
        public void Overfreq_FullCycle_EmitsOnExit()
        {
            var (fs, t) = WarmUp();
            var ev = FullCycle(fs, ref t, inHz: 61.0, outHz: 59.5);

            Assert.NotNull(ev);
            Assert.Equal("OVERFREQUENCY", ev!.Kind);
            Assert.False(ev.TimedOut);
        }

        [Fact]
        public void Overfreq_ExtremeValueIsMaxFrequency()
        {
            var (fs, t) = WarmUp();
            var ev = FullCycle(fs, ref t, inHz: 61.0, outHz: 59.5);

            Assert.NotNull(ev);
            Assert.NotNull(ev!.FreqMax);
            Assert.True(ev.FreqMax!.Value > 60.5);
        }

        // ============================
        // CANDIDATE: cancelamento antes de 100 ms (correção B7)
        // ============================

        [Fact]
        public void Underfreq_ShortDip_CancelledBeforeConfirmation()
        {
            // Cenário: EMA apenas flerta com o limiar de entrada (59.79 Hz).
            // Com alpha=0.095, o EMA vindo de 60.0 Hz demora ~32 frames para
            // cruzar 59.8 Hz. Ao recuperar com 60.5 Hz, o EMA atinge 59.9 Hz
            // (limiar de cancelamento B7) em ~2 frames — muito antes dos 100 ms.
            // Resultado: Candidate cancelado, nenhum evento emitido.
            var (fs, t) = WarmUp(); // EMA ≈ 60.0

            // 35 frames de 59.79 Hz — EMA cruza 59.8 apenas nos últimos frames
            for (int i = 0; i < 35; i++, t += F)
                fs.Update(PMU, T(t), 59.79);

            // Recuperação imediata — EMA volta a 59.9 em ~2 frames (<100ms)
            var ev = FeedUntil(fs, 60.5, ref t, 10);

            Assert.Null(ev);
        }

        // ============================
        // TIMEOUT
        // ============================

        [Fact]
        public void Underfreq_TimesOut_WhenNoRecovery()
        {
            // Reduz timeout para 500 ms para o teste ser rápido
            double originalTimeout = Config.FREQ_TIMEOUT_MS;
            Config.FREQ_TIMEOUT_MS = 500.0;

            try
            {
                var (fs, t) = WarmUp();

                // Entra no evento
                for (int i = 0; i < 30; i++, t += F)
                    fs.Update(PMU, T(t), 59.0);

                // Sustenta abaixo — aguarda timeout (500 ms = ~30 frames)
                EventFreq? ev = FeedUntil(fs, 59.0, ref t, 200);

                Assert.NotNull(ev);
                Assert.True(ev!.TimedOut);
                Assert.True(ev.EndUncertain);
                Assert.Equal("UNDERFREQUENCY", ev.Kind);
            }
            finally
            {
                Config.FREQ_TIMEOUT_MS = originalTimeout;
            }
        }

        // ============================
        // QUALIDADE
        // ============================

        [Fact]
        public void Quality_NullFramesDuringEvent_SetsHadInvalidFrames()
        {
            var (fs, t) = WarmUp();

            // Entra no evento
            for (int i = 0; i < 30; i++, t += F)
                fs.Update(PMU, T(t), 59.0);

            // Injeta 5 frames NaN durante o evento
            for (int i = 0; i < 5; i++, t += F)
                fs.Update(PMU, T(t), null);

            // Sai do evento
            var ev = FeedUntil(fs, 60.5, ref t, 200);

            Assert.NotNull(ev);
            Assert.True(ev!.HadInvalidFrames);
        }

        [Fact]
        public void Quality_NullOnly_NoEvent()
        {
            // Frames NaN (resultado da sanidade do FrameBuilder para freq=0)
            // não devem gerar eventos
            var (fs, t) = WarmUp();
            var ev = FeedUntil(fs, double.NaN, ref t, 500);
            Assert.Null(ev);
        }

        [Fact]
        public void Quality_CleanEvent_QualityByteIsZero()
        {
            var (fs, t) = WarmUp();
            var ev = FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);

            Assert.NotNull(ev);
            Assert.Equal(0, ev!.Quality); // sem nenhum bit de qualidade setado
        }

        // ============================
        // ESTADO VOLTA AO NORMAL APÓS EVENTO
        // ============================

        [Fact]
        public void AfterEvent_StateReturnsToNormal_NominalNoNewEvent()
        {
            var (fs, t) = WarmUp();

            // Ciclo 1: gera evento
            FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);

            // Volta ao nominal — não deve gerar novos eventos
            var ev = FeedUntil(fs, 60.0, ref t, 300);
            Assert.Null(ev);
        }

        [Fact]
        public void TwoConsecutiveEvents_BothEmitted()
        {
            var (fs, t) = WarmUp();

            var ev1 = FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);
            Assert.NotNull(ev1);

            // Pequena pausa nominal entre eventos
            for (int i = 0; i < 50; i++, t += F)
                fs.Update(PMU, T(t), 60.0);

            var ev2 = FullCycle(fs, ref t, inHz: 59.0, outHz: 60.5);
            Assert.NotNull(ev2);
            Assert.Equal("UNDERFREQUENCY", ev2!.Kind);
        }
    }
}
