using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using StreamProcessing.Core;

// ============================================================
// MinimalStreamConsumer
//
// Smallest possible example of StreamProcessing.Core: no PMU
// domain logic, no VTCD/frequency detection, no CSV/Postgres
// output - just wiring a RabbitMQ Stream to a FrameAssembler
// and printing completed frames to the console. Use this as a
// starting point for any other RabbitMQ Streams based ingestion
// pipeline.
// ============================================================

string configPath = File.Exists("config.json") ? "config.json" : "config.example.json";
var doc = JsonDocument.Parse(File.ReadAllText(configPath));
var root = doc.RootElement;

var rabbit = root.GetProperty("rabbitmq");
string host = rabbit.GetProperty("host").GetString()!;
string user = rabbit.GetProperty("user").GetString()!;
string password = rabbit.GetProperty("password").GetString()!;
int port = rabbit.GetProperty("port").GetInt32();
string streamName = rabbit.GetProperty("stream").GetString()!;

// pointTag -> (pmuId, kind), built once from config
var routeIndex = new Dictionary<string, (string pmuId, string kind)>();
foreach (var pmu in root.GetProperty("pmus").EnumerateArray())
{
    if (!pmu.GetProperty("active").GetBoolean()) continue;

    string pmuId = pmu.GetProperty("id").GetString()!;
    foreach (var binding in pmu.GetProperty("bindings").EnumerateObject())
        routeIndex[binding.Value.GetString()!] = (pmuId, binding.Name);
}

(string pmuId, string kind)? RouteIndex(string pointTag) =>
    routeIndex.TryGetValue(pointTag, out var meta) ? meta : null;

Dictionary<string, object> MapUpdate(string kind, Dictionary<string, object> msg)
{
    object value = msg.TryGetValue("Value", out var v) ? v
                 : msg.TryGetValue("value", out var v2) ? v2
                 : double.NaN;

    return new Dictionary<string, object> { { kind, value } };
}

bool IsComplete(Dictionary<string, object> pack) =>
    new[] { "A", "B", "C", "FLAG" }.All(pack.ContainsKey);

void Emit(string pmuId, DateTime ts, Dictionary<string, object> pack)
{
    string values = string.Join(", ", pack.Select(kv => $"{kv.Key}={kv.Value}"));
    Console.WriteLine($"[{pmuId}] {ts:yyyy-MM-dd HH:mm:ss.fff} | {values}");
}

var assembler = new FrameAssembler(
    graceMs: 2000,
    isComplete: IsComplete,
    emit: Emit,
    name: "minimal-asm");

var consumer = new AmqpConsumerBase(
    host: host,
    user: user,
    password: password,
    port: port,
    streamName: streamName,
    maxLengthBytes: 5_000_000_000,
    routeIndex: RouteIndex,
    mapUpdate: MapUpdate,
    parseTimestamp: raw => DateTime.Parse(raw).ToUniversalTime(),
    assembler: assembler,
    name: "minimal-consumer");

Console.WriteLine("=== MinimalStreamConsumer (StreamProcessing.Core demo) ===");
consumer.Run();
