using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ConsumerVtcdFreq.Shared
{
    // ============================
    // LOADER
    // ============================
    public static class ConfigLoader
    {
        public static void Load(string path = "config.json")
        {
            if (!File.Exists(path))
                throw new FileNotFoundException(
                    $"Arquivo de configuração não encontrado: '{path}'\n" +
                    $"Diretório atual: {Directory.GetCurrentDirectory()}");

            string json = File.ReadAllText(path);

            var opts = new JsonSerializerOptions
            {
                PropertyNamingPolicy        = JsonNamingPolicy.SnakeCaseLower,
                PropertyNameCaseInsensitive = true
            };

            var cfg = JsonSerializer.Deserialize<AppConfig>(json, opts)
                ?? throw new Exception("Falha ao deserializar config.json");

            // ── RabbitMQ ──────────────────────────────────────────────
            Config.Rabbit.Host      = cfg.Rabbitmq.Host;
            Config.Rabbit.User      = cfg.Rabbitmq.User;
            Config.Rabbit.Password  = cfg.Rabbitmq.Password;
            Config.Stream.Port       = cfg.Rabbitmq.Port;
            Config.Stream.StreamName = cfg.Rabbitmq.Stream;

            // ── PostgreSQL ────────────────────────────────────────────
            var pg = cfg.Postgresql;
            Config.PG_CONNECTION_STRING =
                $"Host={pg.Host};Port={pg.Port};Database={pg.Database};" +
                $"Username={pg.User};Password={pg.Password}";

            // ── Output ────────────────────────────────────────────────
            Config.BDED_DIR          = cfg.Output.BdedDir;
            Config.ENABLE_CSV        = cfg.Output.EnableCsv;
            Config.ENABLE_POSTGRESQL = cfg.Output.EnablePostgresql;
            Config.DEBUG_PMU         = cfg.Output.DebugPmu;
            Config.ENABLE_VTCD       = cfg.Output.EnableVtcd;
            Config.ENABLE_FREQUENCY  = cfg.Output.EnableFrequency;

            // ── Status ────────────────────────────────────────────────
            Config.STATUS_ENABLED          = cfg.Status.Enabled;
            Config.STATUS_INTERVAL_MINUTES = cfg.Status.IntervalMinutes;

            // ── VTCD ──────────────────────────────────────────────────
            Config.TIMEOUT_MS   = cfg.Detectors.Vtcd.TimeoutMs;
            Config.DEFAULT_BAND = (cfg.Detectors.Vtcd.Bands.Default.LowerPu,
                                   cfg.Detectors.Vtcd.Bands.Default.UpperPu);
            Config.BAND_500KV   = (cfg.Detectors.Vtcd.Bands.Kv500.LowerPu,
                                   cfg.Detectors.Vtcd.Bands.Kv500.UpperPu);

            // ── Frequência ────────────────────────────────────────────
            var fq = cfg.Detectors.Frequency;
            Config.FREQ_EMA_ALPHA  = fq.EmaAlpha;
            Config.FREQ_ENTRY_LOW  = fq.EntryLowHz;
            Config.FREQ_ENTRY_HIGH = fq.EntryHighHz;
            Config.FREQ_EXIT_LOW   = fq.ExitLowHz;
            Config.FREQ_EXIT_HIGH  = fq.ExitHighHz;
            Config.FREQ_MIN_MS     = fq.MinDurationMs;
            Config.FREQ_TIMEOUT_MS = fq.TimeoutMs;

            // ── PMUs ──────────────────────────────────────────────────
            Config.PMU_DEFS = new Dictionary<string, Config.PmuSpec>();

            foreach (var p in cfg.Pmus)
            {
                if (!p.Active) continue;

                Config.PMU_DEFS[p.Id] = new Config.PmuSpec
                {
                    Label     = p.Label,
                    KvLl      = p.KvLl,
                    Latitude  = p.Latitude,
                    Longitude = p.Longitude,
                    Bindings  = p.Bindings
                };
            }

            // ── Índices derivados ─────────────────────────────────────
            Config.ROUTE_INDEX = Config.BuildRouteIndex();

            Config.ROUTING_KEYS = Config.PMU_DEFS.Values
                .SelectMany(s => s.Bindings.Values)
                .Distinct()
                .OrderBy(x => x)
                .ToList();

            Console.WriteLine($"[config] {Config.PMU_DEFS.Count} PMUs carregadas de '{path}'");
        }
    }

    // ============================
    // DTOs (só usados na leitura)
    // ============================
    internal class AppConfig
    {
        public RabbitmqDto   Rabbitmq   { get; set; } = new();
        public PostgresqlDto Postgresql { get; set; } = new();
        public OutputDto     Output     { get; set; } = new();
        public StatusDto     Status     { get; set; } = new();
        public DetectorsDto  Detectors  { get; set; } = new();
        public List<PmuDto>  Pmus       { get; set; } = new();
    }

    internal class StatusDto
    {
        public bool Enabled         { get; set; } = true;
        public int  IntervalMinutes { get; set; } = 5;
    }

    internal class RabbitmqDto
    {
        public string Host     { get; set; } = "";
        public int    Port     { get; set; } = 5552;
        public string User     { get; set; } = "";
        public string Password { get; set; } = "";
        public string Stream   { get; set; } = "";
    }

    internal class PostgresqlDto
    {
        public string Host     { get; set; } = "localhost";
        public int    Port     { get; set; } = 5432;
        public string Database { get; set; } = "";
        public string User     { get; set; } = "";
        public string Password { get; set; } = "";
    }

    internal class OutputDto
    {
        public string BdedDir          { get; set; } = "bded";
        public bool   EnableCsv        { get; set; } = true;
        public bool   EnablePostgresql { get; set; } = false;
        public string DebugPmu         { get; set; } = "";
        public bool   EnableVtcd       { get; set; } = true;
        public bool   EnableFrequency  { get; set; } = true;
    }

    internal class DetectorsDto
    {
        public VtcdDto      Vtcd      { get; set; } = new();
        public FrequencyDto Frequency { get; set; } = new();
    }

    internal class VtcdDto
    {
        public double   TimeoutMs { get; set; } = 60000;
        public BandsDto Bands     { get; set; } = new();
    }

    internal class BandsDto
    {
        public BandDto Default { get; set; } = new() { LowerPu = 0.90,  UpperPu = 1.10  };

        [JsonPropertyName("kv500")]
        public BandDto Kv500   { get; set; } = new() { LowerPu = 0.945, UpperPu = 1.155 };
    }

    internal class BandDto
    {
        public double LowerPu { get; set; }
        public double UpperPu { get; set; }
    }

    internal class FrequencyDto
    {
        public double EmaAlpha      { get; set; } = 0.095;
        public double EntryLowHz    { get; set; } = 59.8;
        public double EntryHighHz   { get; set; } = 60.2;
        public double ExitLowHz     { get; set; } = 59.9;
        public double ExitHighHz    { get; set; } = 60.1;
        public double MinDurationMs { get; set; } = 100;
        public double TimeoutMs     { get; set; } = 60000;
    }

    internal class PmuDto
    {
        public string  Id        { get; set; } = "";
        public bool    Active    { get; set; } = true;
        public string  Label     { get; set; } = "";
        public double  KvLl      { get; set; }
        public double? Latitude  { get; set; }
        public double? Longitude { get; set; }
        public Dictionary<string, string> Bindings { get; set; } = new();
    }
}
