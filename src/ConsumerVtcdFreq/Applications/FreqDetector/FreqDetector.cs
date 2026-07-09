using System.Collections.Concurrent;

namespace ConsumerVtcdFreq.Applications.FreqDetector
{
    public static class FreqDetector
    {
        private static readonly ConcurrentDictionary<string, FreqState> _states = new();

        public static FreqState Get(string pmuId) =>
            _states.GetOrAdd(pmuId, _ => new FreqState());
    }
}
