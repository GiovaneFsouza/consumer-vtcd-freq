using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using RabbitMQ.Stream.Client;
using RabbitMQ.Stream.Client.Reliable;
using StreamConsumer = RabbitMQ.Stream.Client.Reliable.Consumer;

namespace StreamProcessing.Core
{
    // ============================
    // LAG MONITOR
    // ============================
    internal static class LagMonitor
    {
        private static readonly object _lock = new();
        private static readonly string _path = Path.Combine(
            AppContext.BaseDirectory, $"lag_{DateTime.UtcNow:yyyyMMdd_HHmmss}.csv");

        private static DateTime _currentSecond = DateTime.MinValue;
        private static double   _sumLag  = 0;
        private static double   _maxLag  = 0;
        private static int      _count   = 0;
        private static bool     _headerWritten = false;

        public static void Record(double lagS)
        {
            DateTime now    = DateTime.UtcNow;
            DateTime second = new DateTime(now.Year, now.Month, now.Day,
                                           now.Hour, now.Minute, now.Second, DateTimeKind.Utc);
            lock (_lock)
            {
                if (second != _currentSecond && _count > 0)
                    Flush(_currentSecond);

                _currentSecond = second;
                _sumLag += lagS;
                if (lagS > _maxLag) _maxLag = lagS;
                _count++;
            }
        }

        private static void Flush(DateTime second)
        {
            double mean = _sumLag / _count;
            string line = $"{second:yyyy-MM-dd HH:mm:ss},{mean.ToString("F3", CultureInfo.InvariantCulture)},{_maxLag.ToString("F3", CultureInfo.InvariantCulture)},{_count}";

            using var w = new StreamWriter(_path, append: true);
            if (!_headerWritten)
            {
                w.WriteLine("second,lag_mean_s,lag_max_s,msg_count");
                _headerWritten = true;
            }
            w.WriteLine(line);

            _sumLag = 0;
            _maxLag = 0;
            _count  = 0;
        }
    }

    /// <summary>
    /// Generic RabbitMQ Streams consumer: routes messages by a caller-supplied point-tag
    /// index, hands each parsed update to a <see cref="FrameAssembler"/>, and takes care of
    /// parallel processing, periodic hooks, silence detection and reconnection. Has no
    /// knowledge of any specific message schema beyond "PointTag" + a timestamp field, and
    /// no dependency on any domain/application code — connection settings and timestamp
    /// parsing are injected explicitly so this class can be reused for any RabbitMQ Streams
    /// based ingestion pipeline.
    /// </summary>
    public class AmqpConsumerBase
    {
        private readonly string _host;
        private readonly string _user;
        private readonly string _password;
        private readonly int    _port;
        private readonly string _streamName;
        private readonly ulong  _maxLengthBytes;
        private readonly Func<string, DateTime> _parseTimestamp;

        // Delegate retorna tupla em vez de Dictionary — elimina alocação por mensagem
        private readonly Func<string, (string pmuId, string kind)?>                            _routeIndex;
        private readonly Func<string, Dictionary<string, object>, Dictionary<string, object>> _mapUpdate;
        private readonly FrameAssembler                                                        _assembler;
        private readonly List<Action>                                                          _periodicHooks;
        private readonly string                                                                _name;

        // Canal de trabalho para processamento paralelo (C4)
        private readonly Channel<WorkItem> _channel = Channel.CreateBounded<WorkItem>(
            new BoundedChannelOptions(50_000) { FullMode = BoundedChannelFullMode.Wait });

        private record WorkItem(string PmuId, DateTime Ts, Dictionary<string, object> Update);

        public AmqpConsumerBase(
            string host,
            string user,
            string password,
            int port,
            string streamName,
            ulong maxLengthBytes,
            Func<string, (string pmuId, string kind)?> routeIndex,
            Func<string, Dictionary<string, object>, Dictionary<string, object>> mapUpdate,
            Func<string, DateTime> parseTimestamp,
            FrameAssembler assembler,
            IEnumerable<Action>? periodicHooks = null,
            string name = "consumer")
        {
            _host           = host;
            _user           = user;
            _password       = password;
            _port           = port;
            _streamName     = streamName;
            _maxLengthBytes = maxLengthBytes;
            _parseTimestamp = parseTimestamp;
            _routeIndex     = routeIndex;
            _mapUpdate      = mapUpdate;
            _assembler      = assembler;
            _periodicHooks  = periodicHooks != null ? new List<Action>(periodicHooks) : new List<Action>();
            _name           = name;
        }

        // ============================
        // CALLBACK — só roteia e enfileira, sem processar
        // ============================
        private async ValueTask HandleMessage(Message message)
        {
            try
            {
                var seq = message.Data.Contents;
                byte[] bodyBytes = System.Buffers.BuffersExtensions.ToArray(in seq);
                string body = Encoding.UTF8.GetString(bodyBytes);

                var dict = JsonSerializer.Deserialize<Dictionary<string, object>>(body);
                if (dict == null) return;

                string? rk = dict.ContainsKey("PointTag") ? dict["PointTag"]?.ToString() : null;
                if (rk == null) return;

                var meta = _routeIndex(rk);
                if (meta == null) return;

                var (pmuId, kind) = meta.Value;

                object? tsRaw =
                    dict.ContainsKey("Timestamp") ? dict["Timestamp"] :
                    dict.ContainsKey("timestamp") ? dict["timestamp"] :
                    dict.ContainsKey("time")      ? dict["time"]      :
                    dict.ContainsKey("Time")      ? dict["Time"]      : null;

                if (tsRaw == null) return;

                DateTime ts     = _parseTimestamp(tsRaw.ToString()!);
                double lagS = (DateTime.UtcNow - ts).TotalSeconds;
                LagMonitor.Record(lagS);

                var      update = _mapUpdate(kind, dict);
                if (update == null || update.Count == 0) return;

                // Enfileira para processamento paralelo
                await _channel.Writer.WriteAsync(new WorkItem(pmuId, ts, update));
            }
            catch (ChannelClosedException)
            {
                // Normal durante o desligamento — channel fechado pelo Ctrl+C
            }
            catch (Exception e)
            {
                Console.WriteLine($"[{_name}] erro mensagem: {e.Message}");
            }
        }

        // ============================
        // WORKER — processa frames em paralelo por PMU
        // ============================
        private async Task WorkerLoop()
        {
            await foreach (var item in _channel.Reader.ReadAllAsync())
            {
                try
                {
                    _assembler.AddUpdate(item.PmuId, item.Ts, item.Update);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[{_name}] worker erro: {e.Message}");
                }
            }
        }

        // ============================
        // CLOCK — timeouts e hooks periódicos
        // ============================
        private void ClockLoop()
        {
            while (true)
            {
                try
                {
                    _assembler.FinalizeTimeouts();

                    foreach (var hook in _periodicHooks)
                    {
                        try   { hook(); }
                        catch (Exception e) { Console.WriteLine($"[{_name}] hook erro: {e.Message}"); }
                    }

                    Thread.Sleep(100); // era 10ms — reduz 100K locks/s para 10K locks/s
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[{_name}] clock erro: {e.Message}");
                    Thread.Sleep(200);
                }
            }
        }

        // ============================
        // WATCHDOG — detecta silêncio e força reconexão
        // ============================
        private long _lastMessageTick = DateTime.UtcNow.Ticks;
        private static readonly TimeSpan _silenceThreshold = TimeSpan.FromSeconds(30);

        private void TouchWatchdog() =>
            Interlocked.Exchange(ref _lastMessageTick, DateTime.UtcNow.Ticks);

        private bool IsSilent() =>
            DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastMessageTick), DateTimeKind.Utc) > _silenceThreshold;

        // ============================
        // RUN
        // ============================
        public void Run() => RunAsync().GetAwaiter().GetResult();

        private async Task RunAsync()
        {
            // Inicia workers paralelos (um por core, mínimo 4) — sobrevivem a reconexões
            int workerCount = Math.Max(4, Environment.ProcessorCount);
            for (int i = 0; i < workerCount; i++)
                _ = Task.Run(WorkerLoop);

            // Inicia clock em background
            new Thread(ClockLoop) { IsBackground = true }.Start();

            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

            while (!cts.IsCancellationRequested)
            {
                StreamSystem? system = null;
                StreamConsumer? consumer = null;
                try
                {
                    system = await StreamSystem.Create(new StreamSystemConfig
                    {
                        UserName  = _user,
                        Password  = _password,
                        Endpoints = { new IPEndPoint(IPAddress.Parse(_host), _port) },
                        AddressResolver = new StreamAddressResolver(_host)
                    });

                    await system.CreateStream(new StreamSpec(_streamName)
                    {
                        MaxLengthBytes = _maxLengthBytes
                    });

                    Console.WriteLine($"[*] {_name}: consumindo stream '{_streamName}'...");

                    TouchWatchdog();

                    consumer = await StreamConsumer.Create(
                        new ConsumerConfig(system, _streamName)
                        {
                            OffsetSpec     = new OffsetTypeNext(),
                            MessageHandler = async (stream, cons, context, message) =>
                            {
                                TouchWatchdog();
                                await HandleMessage(message);
                            }
                        }
                    );

                    // Loop de monitoramento — verifica silêncio a cada 10s
                    while (!cts.IsCancellationRequested)
                    {
                        await Task.Delay(10_000, cts.Token).ContinueWith(_ => { });

                        if (IsSilent())
                        {
                            Console.WriteLine($"[{_name}] silêncio >{_silenceThreshold.TotalSeconds}s — reconectando...");
                            break; // sai do loop interno → reconecta
                        }
                    }
                }
                catch (Exception e) when (!cts.IsCancellationRequested)
                {
                    Console.WriteLine($"[{_name}] erro de conexão: {e.Message} — reconectando em 5s...");
                }
                finally
                {
                    try { if (consumer != null) await consumer.Close(); } catch { }
                    try { if (system   != null) await system.Close();   } catch { }
                }

                if (!cts.IsCancellationRequested)
                    await Task.Delay(5_000, cts.Token).ContinueWith(_ => { });
            }

            _channel.Writer.Complete();
        }
    }
}
