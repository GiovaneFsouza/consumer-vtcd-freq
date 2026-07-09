using System;
using System.Collections.Generic;
using ConsumerVtcdFreq.Shared;
using StreamProcessing.Core;
using ConsumerVtcdFreq.Preprocessing;
using ConsumerVtcdFreq.Publication;

namespace ConsumerVtcdFreq.Consumer
{
    public static class AmqpConsumerVolt
    {
        // ============================
        // ROUTE INDEX
        // ============================
        private static (string pmuId, string kind)? RouteIndexFunc(string rk)
        {
            if (!Config.ROUTE_INDEX.ContainsKey(rk))
                return null;

            var (pmuId, kindRaw) = Config.ROUTE_INDEX[rk];
            string kind = kindRaw.ToUpper();

            if (kind != "A" && kind != "B" && kind != "C" && kind != "FLAG" && kind != "FREQ")
                return null;

            return (pmuId, kind);
        }

        // ============================
        // MAP UPDATE
        // ============================
        private static Dictionary<string, object> MapUpdate(string kind, Dictionary<string, object> msg)
        {
            if (kind == "A" || kind == "B" || kind == "C")
            {
                object val = msg.ContainsKey("Value") ? msg["Value"]
                             : msg.ContainsKey("value") ? msg["value"]
                             : double.NaN;

                var phaseMap = new Dictionary<string, string>
                {
                    {"A", "VA"},
                    {"B", "VB"},
                    {"C", "VC"}
                };

                return new Dictionary<string, object>
                {
                    {phaseMap[kind], val}
                };
            }

            if (kind == "FLAG")
            {
                object val = msg.ContainsKey("Value") ? msg["Value"]
                             : msg.ContainsKey("flag") ? msg["flag"]
                             : msg.ContainsKey("StatusFlag") ? msg["StatusFlag"]
                             : -1;

                return new Dictionary<string, object>
                {
                    {"FLAG", val}
                };
            }

            if (kind == "FREQ")
            {
                object val = msg.ContainsKey("Value") ? msg["Value"]
                             : msg.ContainsKey("value") ? msg["value"]
                             : double.NaN;

                return new Dictionary<string, object>
                {
                    {"FREQ", val}
                };
            }

            return new Dictionary<string, object>();
        }

        // ============================
        // COMPLETE
        // ============================
        private static bool IsComplete(Dictionary<string, object> pack)
        {
            return pack.ContainsKey("VA") &&
                   pack.ContainsKey("VB") &&
                   pack.ContainsKey("VC") &&
                   pack.ContainsKey("FLAG");
        }

        // ============================
        // EMIT
        // ============================
        private static void Emit(string pmuId, DateTime ts, Dictionary<string, object> pack)
        {
            FrameBuilder.EmitFrame(pmuId, ts, pack);
        }

        // ============================
        // RUN
        // ============================
        public static void Run()
        {
            var assembler = new FrameAssembler(
                graceMs: Config.GRACE_MS,
                isComplete: IsComplete,
                emit: Emit,
                name: "volt-asm",
                emitIncompleteOnTimeout: true
            );

            var consumer = new AmqpConsumerBase(
                host: Config.Rabbit.Host,
                user: Config.Rabbit.User,
                password: Config.Rabbit.Password,
                port: Config.Stream.Port,
                streamName: Config.Stream.StreamName,
                maxLengthBytes: Config.Stream.MaxLengthBytes,
                routeIndex: RouteIndexFunc,
                mapUpdate: MapUpdate,
                parseTimestamp: Utils.ParseTs,
                assembler: assembler,
                periodicHooks: new List<Action> { StatusReporter.PollAndPrint },
                name: "volt-consumer"
            );

            consumer.Run();
        }
    }
}