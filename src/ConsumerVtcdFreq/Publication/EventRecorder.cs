using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using ConsumerVtcdFreq.Shared;
using ConsumerVtcdFreq.Applications.VTCD;
using ConsumerVtcdFreq.Applications.FreqDetector;

namespace ConsumerVtcdFreq.Publication
{
    public static class EventRecorder
    {
        private static readonly ConcurrentDictionary<string, object> _fileLocks    = new();
        private static readonly ConcurrentDictionary<string, bool>   _createdDirs  = new();

        private static readonly string[] _header = {
            "pmu_id", "source_id", "event_type",
            "date", "start_time", "end_time", "extreme_value", "quality"
        };

        // ============================
        // APPEND EVENT (BDED row)
        // ============================
        public static void AppendEvent(EventVTCD ev)
        {
            if (ev.DurationMs < Config.CYCLE_MS)
                return;

            string eventType;
            double? extreme;

            if (ev.StartUncertain || ev.EndUncertain)
            {
                eventType = "UNDEFINED";
                extreme = ev.Kind == "AFUNDAMENTO" ? ev.Vmin : ev.Vmax;
            }
            else
            {
                var info = Classify.ClassifyEventOns97(ev);
                if (info == null)
                    return;

                eventType = info.Tipo;
                extreme = ev.Kind == "AFUNDAMENTO" ? ev.Vmin : ev.Vmax;
            }

            int sourceId = ev.Phase switch
            {
                "VA" => 2,
                "VB" => 3,
                "VC" => 4,
                _ => 0
            };

            string date = ev.Start.ToString("yyyy-MM-dd");
            string startTime = ev.Start.ToString("HH:mm:ss.fff");
            string endTime = ev.End.ToString("HH:mm:ss.fff");
            string extremeStr = extreme.HasValue ? extreme.Value.ToString("F4", CultureInfo.InvariantCulture) : "";
            string qualityStr = Convert.ToString(ev.Quality, 2).PadLeft(8, '0');

            string line = $"{ev.Pmu},{sourceId},{eventType}," +
                          $"{date},{startTime},{endTime},{extremeStr},{qualityStr}";

            Console.WriteLine($"[bded] {line}");

            if (Config.ENABLE_CSV)
            {
                string path = CsvPath(ev.Pmu, ev.Start);
                var fileLock = _fileLocks.GetOrAdd(path, _ => new object());
                lock (fileLock)
                {
                    bool needsHeader = !File.Exists(path);
                    using var writer = new StreamWriter(path, append: true);
                    if (needsHeader) writer.WriteLine(string.Join(",", _header));
                    writer.WriteLine(line);
                }
            }

            PostgresWriter.InsertEvent(
                ev.Pmu, sourceId, eventType,
                ev.Start, ev.End,
                extreme, ev.Quality);
        }

        // ============================
        // APPEND FREQ EVENT (BDED row)
        // ============================
        public static void AppendFreqEvent(EventFreq ev)
        {
            string eventType;
            double? extreme;

            if (ev.StartUncertain || ev.EndUncertain)
            {
                eventType = "UNDEFINED";
                extreme = ev.Kind == "UNDERFREQUENCY" ? ev.FreqMin : ev.FreqMax;
            }
            else
            {
                eventType = ev.Kind == "UNDERFREQUENCY" ? "Underfrequency" : "Overfrequency";
                extreme = ev.Kind == "UNDERFREQUENCY" ? ev.FreqMin : ev.FreqMax;
            }

            const int sourceId = 1; // frequência do sistema

            string date      = ev.Start.ToString("yyyy-MM-dd");
            string startTime = ev.Start.ToString("HH:mm:ss.fff");
            string endTime   = ev.End.ToString("HH:mm:ss.fff");
            string extremeStr = extreme.HasValue
                ? extreme.Value.ToString("F4", CultureInfo.InvariantCulture) : "";
            string qualityStr = Convert.ToString(ev.Quality, 2).PadLeft(8, '0');

            string line = $"{ev.Pmu},{sourceId},{eventType}," +
                          $"{date},{startTime},{endTime},{extremeStr},{qualityStr}";

            Console.WriteLine($"[bded-freq] {line}");

            if (Config.ENABLE_CSV)
            {
                string path = CsvPath(ev.Pmu, ev.Start);
                var fileLock = _fileLocks.GetOrAdd(path, _ => new object());
                lock (fileLock)
                {
                    bool needsHeader = !File.Exists(path);
                    using var writer = new StreamWriter(path, append: true);
                    if (needsHeader) writer.WriteLine(string.Join(",", _header));
                    writer.WriteLine(line);
                }
            }

            PostgresWriter.InsertEvent(
                ev.Pmu, sourceId, eventType,
                ev.Start, ev.End,
                extreme, ev.Quality);
        }

        // ============================
        // HELPERS
        // ============================
        private static string CsvPath(string pmuId, DateTime ts)
        {
            string dir = Path.Combine(Config.BDED_DIR, pmuId, ts.ToString("yyyy"));
            _createdDirs.GetOrAdd(dir, d => { Directory.CreateDirectory(d); return true; });
            return Path.Combine(dir, $"{ts:MM}.csv");
        }
    }
}
