using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace StreamProcessing.Core
{
    public class FrameAssembler
    {
        private readonly int    _graceMs;
        private readonly Func<Dictionary<string, object>, bool>                         _isComplete;
        private readonly Action<string, DateTime, Dictionary<string, object>>           _emit;
        private readonly string _name;
        private readonly bool   _emitIncompleteOnTimeout;

        // pending[pmu][ts] = pack  — SortedDictionary garante ordem e Min() em O(log n)
        private readonly ConcurrentDictionary<string,
            SortedDictionary<DateTime, Dictionary<string, object>>> _pending = new();

        private readonly ConcurrentDictionary<string,
            SortedDictionary<DateTime, DateTime>> _deadlines = new();

        // lock por PMU — ConcurrentDictionary elimina a race condition na criação
        private readonly ConcurrentDictionary<string, object> _locks = new();

        public FrameAssembler(
            int graceMs,
            Func<Dictionary<string, object>, bool> isComplete,
            Action<string, DateTime, Dictionary<string, object>> emit,
            string name = "assembler",
            bool emitIncompleteOnTimeout = false)
        {
            _graceMs                 = graceMs;
            _isComplete              = isComplete;
            _emit                    = emit;
            _name                    = name;
            _emitIncompleteOnTimeout = emitIncompleteOnTimeout;
        }

        private object GetLock(string pmuId) =>
            _locks.GetOrAdd(pmuId, _ => new object());

        // ============================
        // ADD UPDATE
        // ============================
        public void AddUpdate(string pmuId, DateTime ts, Dictionary<string, object> update)
        {
            var lockObj = GetLock(pmuId);

            lock (lockObj)
            {
                var table     = _pending.GetOrAdd(pmuId,  _ => new SortedDictionary<DateTime, Dictionary<string, object>>());
                var deadlines = _deadlines.GetOrAdd(pmuId, _ => new SortedDictionary<DateTime, DateTime>());

                if (!table.ContainsKey(ts))
                    table[ts] = new Dictionary<string, object>();

                var pack = table[ts];

                foreach (var kv in update)
                    pack[kv.Key] = kv.Value;

                var dl = ts.AddMilliseconds(_graceMs);
                if (!deadlines.ContainsKey(ts) || dl > deadlines[ts])
                    deadlines[ts] = dl;

                // Emissão imediata se for o frame mais antigo e estiver completo
                if (table.Count > 0 && table.Keys.First() == ts && _isComplete(pack))
                {
                    PopAndEmitLocked(pmuId, ts, table, deadlines);
                    EmitReadyInOrderLocked(pmuId, table, deadlines);
                }
            }
        }

        // ============================
        // EMIT (dentro do lock por PMU)
        // ============================
        private void PopAndEmitLocked(
            string pmuId, DateTime ts,
            SortedDictionary<DateTime, Dictionary<string, object>> table,
            SortedDictionary<DateTime, DateTime> deadlines)
        {
            var pack = table.ContainsKey(ts) ? table[ts] : new Dictionary<string, object>();
            table.Remove(ts);
            deadlines.Remove(ts);
            _emit(pmuId, ts, pack);
        }

        private void EmitReadyInOrderLocked(
            string pmuId,
            SortedDictionary<DateTime, Dictionary<string, object>> table,
            SortedDictionary<DateTime, DateTime> deadlines)
        {
            while (table.Count > 0)
            {
                var tsMin = table.Keys.First();
                var pack  = table[tsMin];

                if (!_isComplete(pack))
                    break;

                PopAndEmitLocked(pmuId, tsMin, table, deadlines);
            }
        }

        // ============================
        // TIMEOUTS
        // ============================
        public void FinalizeTimeouts()
        {
            var now = DateTime.UtcNow;

            foreach (var pmuId in _deadlines.Keys.ToList())
            {
                var lockObj = GetLock(pmuId);

                lock (lockObj)
                {
                    if (!_deadlines.TryGetValue(pmuId, out var deadlines)) continue;
                    if (!_pending.TryGetValue(pmuId,   out var table))     continue;

                    var vencidos = deadlines
                        .Where(kv => kv.Value <= now)
                        .Select(kv => kv.Key)
                        .ToList(); // já ordenado pois SortedDictionary

                    foreach (var ts in vencidos)
                    {
                        var pack = table.ContainsKey(ts) ? table[ts] : new Dictionary<string, object>();
                        table.Remove(ts);
                        deadlines.Remove(ts);

                        if (_isComplete(pack) || _emitIncompleteOnTimeout)
                            _emit(pmuId, ts, pack);
                    }

                    if (vencidos.Count > 0)
                        EmitReadyInOrderLocked(pmuId, table, deadlines);
                }
            }
        }
    }
}
