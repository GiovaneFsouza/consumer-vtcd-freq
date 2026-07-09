using Xunit;
using ConsumerVtcdFreq.Applications.VTCD;

namespace ConsumerVtcdFreq.Tests
{
    public class QualityTests
    {
        private static EventVTCD Make(
            bool startUncertain   = false,
            bool endUncertain     = false,
            bool hadInvalidFrames = false,
            bool hadLostFrames    = false,
            bool timedOut         = false) => new EventVTCD
        {
            StartUncertain   = startUncertain,
            EndUncertain     = endUncertain,
            HadInvalidFrames = hadInvalidFrames,
            HadLostFrames    = hadLostFrames,
            TimedOut         = timedOut
        };

        [Fact]
        public void Quality_AllFalse_IsZero()
        {
            var ev = Make();
            Assert.Equal(0, ev.Quality);
        }

        [Fact]
        public void Quality_StartUncertain_Bit0()
        {
            var ev = Make(startUncertain: true);
            Assert.Equal(0b00000001, ev.Quality);
        }

        [Fact]
        public void Quality_EndUncertain_Bit1()
        {
            var ev = Make(endUncertain: true);
            Assert.Equal(0b00000010, ev.Quality);
        }

        [Fact]
        public void Quality_HadInvalidFrames_Bit2()
        {
            var ev = Make(hadInvalidFrames: true);
            Assert.Equal(0b00000100, ev.Quality);
        }

        [Fact]
        public void Quality_HadLostFrames_Bit3()
        {
            var ev = Make(hadLostFrames: true);
            Assert.Equal(0b00001000, ev.Quality);
        }

        [Fact]
        public void Quality_TimedOut_Bit4()
        {
            var ev = Make(timedOut: true);
            Assert.Equal(0b00010000, ev.Quality);
        }

        [Fact]
        public void Quality_MultipleFlags_CombineCorrectly()
        {
            // TimedOut sempre implica EndUncertain na prática
            var ev = Make(endUncertain: true, timedOut: true);
            Assert.Equal(0b00010010, ev.Quality);
        }

        [Fact]
        public void Quality_AllFlags_Is31()
        {
            var ev = Make(true, true, true, true, true);
            Assert.Equal(31, ev.Quality);
        }

        [Fact]
        public void Quality_IsByte_MaxIs255()
        {
            var ev = Make(true, true, true, true, true);
            Assert.IsType<byte>(ev.Quality);
            Assert.True(ev.Quality <= 255);
        }
    }
}
