using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Publication
{
    public static class StatusReporter
    {
        private static readonly ConcurrentDictionary<string, DateTime> _lastSeen  = new();
        private static readonly ConcurrentDictionary<string, DateTime> _lastValid = new();
        private static readonly ConcurrentDictionary<string, double>   _lastV     = new();
        private static readonly ConcurrentDictionary<string, double>   _lastF     = new();

        private static DateTime _lastPrint = DateTime.UtcNow;

        // Chamado a cada frame recebido
        public static void MarkActive(string pmuId)
        {
            _lastSeen[pmuId] = DateTime.UtcNow;
        }

        // Chamado quando ao menos uma fase tem valor válido
        public static void MarkValidData(string pmuId, double va, double vb, double vc)
        {
            _lastValid[pmuId] = DateTime.UtcNow;

            // Média das fases disponíveis
            var vals = new[] { va, vb, vc }.Where(v => !double.IsNaN(v)).ToList();
            if (vals.Count > 0)
                _lastV[pmuId] = vals.Average();
        }

        // Chamado quando chega frequência válida
        public static void MarkValidFreq(string pmuId, double freq)
        {
            if (!double.IsNaN(freq))
                _lastF[pmuId] = freq;
        }

        // Imprime a cada 5 minutos
        public static void PollAndPrint()
        {
            if (!Config.STATUS_ENABLED) return;

            var now      = DateTime.UtcNow;
            var interval = TimeSpan.FromMinutes(Config.STATUS_INTERVAL_MINUTES);

            if ((now - _lastPrint) < interval)
                return;

            _lastPrint = now;

            var cutoff   = now.AddMinutes(-5);
            var active   = new List<string>();
            var nanOnly  = new List<string>();
            var inactive = new List<string>();

            foreach (var pmuId in Config.PMU_DEFS.Keys.OrderBy(x => x))
            {
                bool hasFrames = _lastSeen.TryGetValue(pmuId, out var lastFrame) && lastFrame >= cutoff;
                bool hasValid  = _lastValid.TryGetValue(pmuId, out var lastValid) && lastValid >= cutoff;

                if (!hasFrames)      inactive.Add(pmuId);
                else if (!hasValid)  nanOnly.Add(pmuId);
                else                 active.Add(pmuId);
            }

            Console.WriteLine($"\n[status {now:HH:mm:ss} UTC] PMUs ativas: {active.Count}/{Config.PMU_DEFS.Count}");
            Console.WriteLine($"  [OK]  ao menos 1 valor válido recebido nos últimos 5 min");
            Console.WriteLine($"  [NaN] frames chegando mas todos os valores inválidos (possível problema na PMU)");
            Console.WriteLine($"  [--]  nenhum frame recebido nos últimos 5 min (possível problema no producer)");

            foreach (var id in active)
            {
                string v = _lastV.TryGetValue(id, out var vv) ? $"V1={vv.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)} pu" : "V1=--";
                string f = _lastF.TryGetValue(id, out var ff) ? $"F={ff.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} Hz"   : "F=--";
                Console.WriteLine($"  [OK]  {id,-22} | {v}  {f}");
            }

            foreach (var id in nanOnly)
                Console.WriteLine($"  [NaN] {id}");

            foreach (var id in inactive)
                Console.WriteLine($"  [--]  {id}");

            Console.WriteLine();
        }
    }
}
