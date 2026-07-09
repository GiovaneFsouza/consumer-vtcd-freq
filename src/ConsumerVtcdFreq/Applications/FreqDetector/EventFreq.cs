using System;

namespace ConsumerVtcdFreq.Applications.FreqDetector
{
    public class EventFreq
    {
        public string Pmu { get; set; } = "";
        public string Kind { get; set; } = ""; // UNDERFREQUENCY | OVERFREQUENCY
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public double DurationMs { get; set; }
        public double? FreqMin { get; set; }
        public double? FreqMax { get; set; }

        // ============================
        // QUALIDADE
        // ============================
        public bool StartUncertain   { get; set; } // bit 0
        public bool EndUncertain     { get; set; } // bit 1
        public bool HadInvalidFrames { get; set; } // bit 2
        public bool HadLostFrames    { get; set; } // bit 3
        public bool TimedOut         { get; set; } // bit 4

        public byte Quality => (byte)(
            (StartUncertain   ? (1 << 0) : 0) |
            (EndUncertain     ? (1 << 1) : 0) |
            (HadInvalidFrames ? (1 << 2) : 0) |
            (HadLostFrames    ? (1 << 3) : 0) |
            (TimedOut         ? (1 << 4) : 0)
        );
    }
}
