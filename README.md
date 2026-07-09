# Consumer VTCD + FREQ

Real-time power-quality event detector for electrical grid PMU (Phasor Measurement
Unit) data. It consumes voltage/frequency measurements from a RabbitMQ Stream,
detects short-duration voltage variations ("VTCD" — *Variação de Tensão de Curta
Duração*) and frequency deviation events following the Brazilian grid code (ONS
Módulo 8), classifies them, and records the results to CSV and/or PostgreSQL.

Built in C# / .NET 10.

## Why this project

Power quality monitoring for a transmission/distribution grid means ingesting a
continuous, high-rate stream of per-phase voltage and frequency samples from
many measurement points, detecting events with millisecond-level timing
precision (sag/swell entry and exit interpolated between samples), classifying
them against a regulatory standard, and never losing data even through network
hiccups or producer restarts.

## Architecture

The codebase is split so the generic streaming plumbing is reusable on its own,
independent of the power-quality domain logic:

```
src/
├── StreamProcessing.Core/     Generic, reusable RabbitMQ Streams consumer.
│                              No knowledge of PMUs, voltage bands or anything
│                              domain-specific. Handles routing, parallel
│                              frame assembly, reconnection/watchdog and lag
│                              monitoring. Usable as-is for any other
│                              RabbitMQ Streams ingestion pipeline.
│
├── ConsumerVtcdFreq/          The domain application. Wires PMU-specific
│                              routing/parsing on top of StreamProcessing.Core,
│                              runs the VTCD and frequency detectors, and
│                              publishes events to CSV/PostgreSQL.
│
└── examples/
    └── MinimalStreamConsumer/ Smallest possible example of StreamProcessing.Core
                               usage: no domain logic at all, just prints
                               completed frames to the console. Good starting
                               point for adapting this to a different project.

test/
└── ConsumerVtcdFreq.Tests/    xUnit tests for the detection state machines,
                               ONS event classification, and quality-flag
                               encoding (48 tests).

tools/
└── plot_lag.py                Plots consumer lag / message-rate over time from
                               the CSV produced by StreamProcessing.Core's
                               built-in lag monitor (see screenshot below).
```

### Domain pipeline (`ConsumerVtcdFreq`)

```
RabbitMQ Stream ──▶ AmqpConsumerVolt (routing) ──▶ FrameAssembler (per-timestamp
assembly of VA/VB/VC/FLAG/FREQ) ──▶ FrameBuilder (raw → per-unit voltage)
        ├─▶ VTCD Detector ──▶ ONS classification ──▶ EventRecorder ──▶ CSV/Postgres
        └─▶ Frequency Detector ────────────────────▶ EventRecorder ──▶ CSV/Postgres
```

- **VTCD detection** (`Applications/VTCD`): a per-phase state machine tracks
  whether voltage is inside/outside the configured band (e.g. 0.90–1.10 p.u.),
  linearly interpolates the exact entry/exit instant between samples, and
  classifies the resulting event (interruption / sag / swell, momentary or
  temporary) per ONS Módulo 8 rules.
- **Frequency detection** (`Applications/FreqDetector`): an EMA-smoothed
  frequency state machine detects under/over-frequency excursions with a
  confirmation window, guarding against spurious single-sample glitches.
- Every event carries a quality byte (bitflags for uncertain boundaries,
  invalid/lost frames, timeouts) so downstream consumers know how much to
  trust each record.

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A RabbitMQ broker with the [Streams plugin](https://www.rabbitmq.com/docs/streams) enabled
- PostgreSQL (optional — only needed if `enable_postgresql` is turned on)

### Configure

Each runnable project ships a `config.example.json`. Copy it to `config.json`
in the same folder and fill in your broker/database details — `config.json` is
gitignored, so your real credentials never get committed:

```bash
cp src/ConsumerVtcdFreq/config.example.json src/ConsumerVtcdFreq/config.json
# edit config.json with your RabbitMQ/PostgreSQL connection details and PMU list
```

### Build & run

```bash
dotnet build ConsumerVtcdFreq.slnx

# full detection pipeline
dotnet run --project src/ConsumerVtcdFreq

# minimal example (just prints assembled frames, no detection)
dotnet run --project src/examples/MinimalStreamConsumer
```

### Run tests

```bash
dotnet test test/ConsumerVtcdFreq.Tests
```

### Lag monitoring

`StreamProcessing.Core` records per-second consumer lag and message rate to a
`lag_*.csv` file next to the executable. `tools/plot_lag.py` turns that into a
chart:

```bash
python tools/plot_lag.py path/to/lag_*.csv
```

![lag report example](docs/lag_report.png)

## License

MIT — see [LICENSE](LICENSE).
