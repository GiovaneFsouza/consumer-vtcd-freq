using System;
using Xunit;
using ConsumerVtcdFreq.Applications.VTCD;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Tests
{
    public class PhaseStateTests
    {
        private const string PMU = "RSSPA2_525_PM_02";
        private const double Lower = 0.90;
        private const double Upper = 1.10;

        private static readonly double FrameMs = Config.FRAME_MS; // ~16.67ms

        private static DateTime T(double offsetMs = 0) =>
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                .AddMilliseconds(offsetMs);

        private EventVTCD? Feed(PhaseState ps, double v, double offsetMs) =>
            ps.Update(T(offsetMs), double.IsNaN(v) ? null : (double?)v, Lower, Upper, PMU);

        // ============================
        // ENTRADA E SAÍDA NORMAIS
        // ============================

        [Fact]
        public void NormalSag_DetectsEntryAndExit()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);          // in-band
            Feed(ps, 0.80, FrameMs);    // out → entry

            EventVTCD? ev = null;
            for (int i = 2; i < 32; i++)
                ev = Feed(ps, 0.80, i * FrameMs);

            ev = Feed(ps, 1.00, 32 * FrameMs); // in → exit

            Assert.NotNull(ev);
            Assert.Equal("AFUNDAMENTO", ev!.Kind);
            Assert.False(ev.StartUncertain);
            Assert.False(ev.EndUncertain);
            Assert.False(ev.TimedOut);
            Assert.Equal(0, ev.Quality);
        }

        [Fact]
        public void NormalSwell_DetectsEntryAndExit()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 1.20, FrameMs);

            EventVTCD? ev = null;
            for (int i = 2; i < 32; i++)
                ev = Feed(ps, 1.20, i * FrameMs);

            ev = Feed(ps, 1.00, 32 * FrameMs);

            Assert.NotNull(ev);
            Assert.Equal("ELEVACAO", ev!.Kind);
            Assert.False(ev.StartUncertain);
            Assert.False(ev.EndUncertain);
            Assert.Equal(0, ev.Quality);
        }

        [Fact]
        public void Sag_TracksVmin()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 0.80, FrameMs);
            Feed(ps, 0.70, 2 * FrameMs); // novo mínimo
            Feed(ps, 0.75, 3 * FrameMs);

            var ev = Feed(ps, 1.00, 4 * FrameMs);

            Assert.NotNull(ev);
            Assert.Equal(0.70, ev!.Vmin!.Value, precision: 6);
        }

        // ============================
        // ENTRADA A PARTIR DE NaN
        // ============================

        [Fact]
        public void EntryFromNaN_SetsStartUncertain()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, double.NaN, FrameMs);  // frame inválido
            Feed(ps, 0.80, 2 * FrameMs);    // entry — prev era NaN

            var ev = Feed(ps, 1.00, 3 * FrameMs);

            Assert.NotNull(ev);
            Assert.True(ev!.StartUncertain);
            Assert.True((ev.Quality & 0b00000001) != 0);
        }

        // ============================
        // SAÍDA A PARTIR DE NaN
        // ============================

        [Fact]
        public void ExitFromNaN_SetsEndUncertain()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 0.80, FrameMs);        // entry normal
            Feed(ps, double.NaN, 2 * FrameMs); // frame inválido durante evento
            var ev = Feed(ps, 1.00, 3 * FrameMs); // exit — prev era NaN

            Assert.NotNull(ev);
            Assert.False(ev!.StartUncertain);
            Assert.True(ev.EndUncertain);
            Assert.True((ev.Quality & 0b00000010) != 0);
        }

        // ============================
        // NaN DURANTE EVENTO
        // ============================

        [Fact]
        public void NaNDuringEvent_SetsHadInvalidFrames()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 0.80, FrameMs);
            Feed(ps, double.NaN, 2 * FrameMs); // inválido durante evento
            Feed(ps, 0.80, 3 * FrameMs);
            var ev = Feed(ps, 1.00, 4 * FrameMs);

            Assert.NotNull(ev);
            Assert.True(ev!.HadInvalidFrames);
            Assert.True((ev.Quality & 0b00000100) != 0);
        }

        // ============================
        // GAP DE FRAMES (frame perdido)
        // ============================

        [Fact]
        public void FrameGapDuringEvent_SetsHadLostFrames()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 0.80, FrameMs);
            // gap de 3 frames (50ms) durante o evento
            Feed(ps, 0.80, FrameMs + 50);
            var ev = Feed(ps, 1.00, FrameMs + 66);

            Assert.NotNull(ev);
            Assert.True(ev!.HadLostFrames);
            Assert.True((ev.Quality & 0b00001000) != 0);
        }

        // ============================
        // TIMEOUT
        // ============================

        [Fact]
        public void EventExceeding60s_TimesOut()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 0.80, FrameMs); // entry

            // avança 61 segundos dentro do evento
            var ev = Feed(ps, 0.80, 61_000);

            Assert.NotNull(ev);
            Assert.True(ev!.TimedOut);
            Assert.True(ev.EndUncertain);
            Assert.True((ev.Quality & 0b00010000) != 0);
            Assert.True((ev.Quality & 0b00000010) != 0);
        }

        [Fact]
        public void AfterTimeout_NewEventCanStart()
        {
            var ps = new PhaseState("VA");

            Feed(ps, 1.00, 0);
            Feed(ps, 0.80, FrameMs);
            Feed(ps, 0.80, 61_000);  // timeout, evento 1 fechado

            // ainda fora de banda → novo evento começa
            Feed(ps, 0.80, 61_000 + FrameMs);
            var ev = Feed(ps, 1.00, 61_000 + 2 * FrameMs);

            Assert.NotNull(ev);
            Assert.False(ev!.TimedOut);
        }

        // ============================
        // PRIMEIRO FRAME
        // ============================

        [Fact]
        public void FirstFrame_ReturnsNull()
        {
            var ps = new PhaseState("VA");
            var ev = Feed(ps, 1.00, 0);
            Assert.Null(ev);
        }

        [Fact]
        public void InBandFrames_ReturnNull()
        {
            var ps = new PhaseState("VA");
            Feed(ps, 1.00, 0);

            for (int i = 1; i <= 10; i++)
                Assert.Null(Feed(ps, 1.00, i * FrameMs));
        }
    }
}
