using System;
using System.Collections.Generic;
using System.Linq;

namespace ConsumerVtcdFreq.Shared
{
    public static class Config
    {
        // ========== RabbitMQ (preenchido pelo ConfigLoader) ==========
        public static class Rabbit
        {
            public static string Host     = "localhost";
            public static string User     = "guest";
            public static string Password = "guest";
        }

        // ========== Stream (preenchido pelo ConfigLoader) ==========
        public static class Stream
        {
            public static int    Port           = 5552;
            public static string StreamName     = "stream_gen";
            public static ulong  MaxLengthBytes = 30_000_000_000;
        }

        // ========== Clock (imutáveis) ==========
        public const int    FPS      = 60;
        public const double FRAME_MS = 1000.0 / FPS;
        public const int    GRACE_MS = 2000;

        public static readonly string       EMIT_POLICY = "nan"; // "nan" | "hold" | "skip"
        public static readonly HashSet<int> FLAG_OK     = new() { 0, 64 };

        // ========== Outlier (imutáveis) ==========
        public const int    ROLL_SECS = 3;
        public const int    ROLL_N    = FPS * ROLL_SECS;
        public const double ALPHA     = 10000000.0;

        // ========== Conversão (imutável) ==========
        public const double RAW_SCALE_TO_KV = 1e-3;

        // ========== VTCD (preenchido pelo ConfigLoader) ==========
        public static double TIMEOUT_MS = 60_000.0;

        // ========== Bandas de tensão (preenchidas pelo ConfigLoader) ==========
        public static (double lower, double upper) DEFAULT_BAND = (0.90,  1.10 );
        public static (double lower, double upper) BAND_500KV   = (0.945, 1.155);

        // ========== Frequência (preenchidas pelo ConfigLoader) ==========
        public static double FREQ_EMA_ALPHA  = 0.095;
        public static double FREQ_ENTRY_LOW  = 59.8;
        public static double FREQ_ENTRY_HIGH = 60.2;
        public static double FREQ_EXIT_LOW   = 59.9;
        public static double FREQ_EXIT_HIGH  = 60.1;
        public static double FREQ_MIN_MS     = 100.0;
        public static double FREQ_TIMEOUT_MS = 60_000.0;

        // ========== Output (preenchido pelo ConfigLoader) ==========
        public static string BDED_DIR             = "bded";
        public static bool   ENABLE_CSV           = true;
        public static bool   ENABLE_POSTGRESQL    = false;
        public static string PG_CONNECTION_STRING = "";
        public static bool   ENABLE_VTCD          = true;
        public static bool   ENABLE_FREQUENCY     = true;

        // ========== PMUs (preenchidas pelo ConfigLoader) ==========
        public class PmuSpec
        {
            public string  Label     { get; set; } = "";
            public double  KvLl      { get; set; }
            public bool    InputIsLn { get; set; } = true;
            public double? Latitude  { get; set; }
            public double? Longitude { get; set; }
            public Dictionary<string, string> Bindings { get; set; } = new();
        }

        public static Dictionary<string, PmuSpec> PMU_DEFS = new();

        // ========== Índices derivados (reconstruídos pelo ConfigLoader) ==========
        public static Dictionary<string, (string pmuId, string kind)> ROUTE_INDEX = new();
        public static List<string> ROUTING_KEYS = new();

        public static Dictionary<string, (string pmuId, string kind)> BuildRouteIndex()
        {
            var idx = new Dictionary<string, (string, string)>();

            foreach (var (pmuId, spec) in PMU_DEFS)
                foreach (var (kind, rk) in spec.Bindings)
                    idx[rk] = (pmuId, kind);

            return idx;
        }

        // ========== Helpers ==========
        public static double? VBaseKvByPmu(string pmuId)
        {
            if (!PMU_DEFS.TryGetValue(pmuId, out var spec))
                return null;

            return spec.InputIsLn ? spec.KvLl / Math.Sqrt(3.0) : spec.KvLl;
        }

        public static (double lower, double upper) BandForPmu(string pmuId)
        {
            if (!PMU_DEFS.TryGetValue(pmuId, out var spec))
                return DEFAULT_BAND;

            return Math.Abs(spec.KvLl - 500.0) < 1e-6 ? BAND_500KV : DEFAULT_BAND;
        }

        // ========== ONS (imutáveis) ==========
        public const double CYCLE_MS         = 1000.0 / 60.0;
        public const double MOMENTARY_MAX_MS = 3000.0;
        public const double TEMPORARY_MAX_MS = 60000.0;
        public const double INTERRUPTION_PU  = 0.10;
        public const double SAG_MIN_PU       = 0.10;
        public const double SAG_MAX_PU       = 0.90;
        public const double SWELL_MIN_PU     = 1.10;

        // ========== Status ==========
        public static bool STATUS_ENABLED          = true;
        public static int  STATUS_INTERVAL_MINUTES = 5;

        // ========== Logs ==========
        public static bool   PRINT_EACH_FRAME = false;
        public static string DEBUG_PMU        = "";
        public static bool   DEBUG            = false;
    }
}
