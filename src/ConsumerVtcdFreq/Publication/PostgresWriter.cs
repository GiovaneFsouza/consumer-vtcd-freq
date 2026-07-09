using System;
using System.Threading.Tasks;
using Npgsql;
using ConsumerVtcdFreq.Shared;

namespace ConsumerVtcdFreq.Publication
{
    public static class PostgresWriter
    {
        private static NpgsqlDataSource? _dataSource;

        // ============================
        // INICIALIZAÇÃO
        // ============================
        public static void Initialize()
        {
            if (!Config.ENABLE_POSTGRESQL) return;

            try
            {
                _dataSource = NpgsqlDataSource.Create(Config.PG_CONNECTION_STRING);
                CreateTableIfNotExists();
                Console.WriteLine("[postgres] conexão estabelecida e tabela verificada.");
            }
            catch (Exception e)
            {
                Console.WriteLine($"[postgres] erro ao inicializar: {e.Message}");
                _dataSource = null;
            }
        }

        // ============================
        // CRIAÇÃO DA TABELA
        // ============================
        private static void CreateTableIfNotExists()
        {
            using var conn = _dataSource!.OpenConnection();
            using var cmd  = conn.CreateCommand();

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS events (
                    id            BIGSERIAL        PRIMARY KEY,
                    pmu_id        TEXT             NOT NULL,
                    source_id     SMALLINT         NOT NULL,
                    event_type    TEXT             NOT NULL,
                    date          DATE             NOT NULL,
                    start_time    TIMESTAMPTZ      NOT NULL,
                    end_time      TIMESTAMPTZ      NOT NULL,
                    extreme_value DOUBLE PRECISION,
                    quality       SMALLINT         NOT NULL,
                    latitude      DOUBLE PRECISION,
                    longitude     DOUBLE PRECISION,
                    created_at    TIMESTAMPTZ      NOT NULL DEFAULT NOW()
                );

                CREATE INDEX IF NOT EXISTS idx_events_pmu_id     ON events(pmu_id);
                CREATE INDEX IF NOT EXISTS idx_events_start_time ON events(start_time);
                CREATE INDEX IF NOT EXISTS idx_events_event_type ON events(event_type);
            ";

            cmd.ExecuteNonQuery();
        }

        // ============================
        // INSERÇÃO (async, não bloqueia o detector)
        // ============================
        public static void InsertEvent(
            string   pmuId,
            int      sourceId,
            string   eventType,
            DateTime startTime,
            DateTime endTime,
            double?  extremeValue,
            byte     quality)
        {
            if (_dataSource == null) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    await using var conn = await _dataSource.OpenConnectionAsync();
                    await using var cmd  = conn.CreateCommand();

                    cmd.CommandText = @"
                        INSERT INTO events
                            (pmu_id, source_id, event_type, date,
                             start_time, end_time, extreme_value, quality,
                             latitude, longitude)
                        VALUES
                            (@pmu, @src, @type, @date,
                             @start, @end, @ext, @qual,
                             @lat, @lon)
                    ";

                    var spec = Config.PMU_DEFS.ContainsKey(pmuId) ? Config.PMU_DEFS[pmuId] : null;

                    cmd.Parameters.AddWithValue("pmu",   pmuId);
                    cmd.Parameters.AddWithValue("src",   (short)sourceId);
                    cmd.Parameters.AddWithValue("type",  eventType);
                    cmd.Parameters.AddWithValue("date",  startTime.Date);
                    cmd.Parameters.AddWithValue("start", startTime);
                    cmd.Parameters.AddWithValue("end",   endTime);
                    cmd.Parameters.AddWithValue("ext",   extremeValue.HasValue
                                                            ? (object)extremeValue.Value
                                                            : DBNull.Value);
                    cmd.Parameters.AddWithValue("qual",  (short)quality);
                    cmd.Parameters.AddWithValue("lat",   spec?.Latitude  != null ? (object)spec.Latitude.Value  : DBNull.Value);
                    cmd.Parameters.AddWithValue("lon",   spec?.Longitude != null ? (object)spec.Longitude.Value : DBNull.Value);

                    await cmd.ExecuteNonQueryAsync();
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[postgres] erro ao inserir evento: {e.Message}");
                }
            });
        }
    }
}
