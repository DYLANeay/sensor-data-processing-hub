# Sensor Data Processing Hub

IKT300 Software Architecture and Design, final project (Group 2).

Reads environmental sensor readings (temperature, CO₂, humidity) from several sources, runs them through a configurable chain of transformations, and sends the results to a console dashboard, a log file and a Discord channel (alerts only). Everything is set in `config.json`.

```
sources (CSV file, random generator)
   → transformation chain (unit conversion → smoothing → aggregation → threshold alerts)
   → sinks (console dashboard, hub.log, Discord webhook)
```

## Repository

| Folder | Contents |
|---|---|
| `code/` | The C# solution (`SensorHub.sln`), `config.json`, the test data and the data generator |
| `documentation/` | The four architecture views as Markdown (module, C&C, allocation, mapping) and `explications-uml.pdf` |
| `uml/` | The Enterprise Architect model (`SensorHub.qea`) and the exported diagrams |
| `ASSIGNMENT.md` | The assignment |

The architecture report (PDF, LaTeX on Overleaf) lives in a separate repo: [sensor-data-processing-hub-report](https://github.com/DYLANeay/sensor-data-processing-hub-report).

## Requirements

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`dotnet --version` should print 8.x)

## Build, test, run

All commands run from the `code/` folder:

```bash
cd code
dotnet build
dotnet test
dotnet run --project src/SensorHub.Application
```

- In Visual Studio, open `code/SensorHub.sln` and run `SensorHub.Application`: the launch profile starts it in `code/`, so it finds `config.json`.
- The app reads `config.json` from the current folder. Another file can be passed as argument:
  `dotnet run --project src/SensorHub.Application -- path/to/config.json`
- The dashboard redraws after every reading. Results are also appended to `hub.log` (next to `config.json`).
- With the default `delayMs` of 200 a full run takes several minutes. Stop it any time with **Ctrl+C**: every line already in `hub.log` is saved.
- A mistake in the config prints `Configuration error: ...` and the app exits with code 1.

## Configuration (`code/config.json`)

```jsonc
{
  "delayMs": 200,              // pause after each reading, in ms (0 = as fast as possible)
  "sources":         [ { "type": "...", "settings": { ... } } ],  // at least one
  "transformations": [ { "type": "...", "settings": { ... } } ],  // applied top to bottom
  "sinks":           [ { "type": "...", "settings": { ... } } ]   // at least one
}
```

Setting values are written **as text**: `"factor": "1.8"`, not `1.8`. Type names ignore case. Comments (`//`) are allowed. Paths are relative to `config.json`.

| Kind | `type` | Settings |
|---|---|---|
| Source | `csv` | `path` (CSV with header `timestamp,sensor_id,type,value,unit`) |
| Source | `random` | `sensorId`, `sensorType`, `unit`, `minValue`, `maxValue`, `count` |
| Transformation | `unitConverter` | `sensorType`, `fromUnit`, `toUnit`, `factor`, `offset` (optional, default 0): `new = value × factor + offset` |
| Transformation | `movingAverage` | `windowSize` (average of the last N values per sensor and type) |
| Transformation | `aggregator` | `sensorType`, `sensorId`: adds a reading `sensorId` with the average of the latest value of every sensor of that type, next to each sensor's own reading |
| Transformation | `threshold` | `sensorType`, `warningThreshold`, `criticalThreshold` (alert above each; can be changed while the hub runs, see below) |
| Sink | `console` | none |
| Sink | `logFile` | `path` |
| Sink | `discord` | `webhookUrl` |

`sensorType` is one of `Temperature`, `CO2`, `Humidity`. The `discord` sink sends a real POST to the webhook, but the shipped `config.json` carries a placeholder URL; to use a real webhook, copy `config.json` to a local `config.local.json` (gitignored), replace the `webhookUrl` value with your real webhook URL, and run it with `dotnet run --project src/SensorHub.Application -- config.local.json`. Only readings with alerts are posted, one message per alert. Failures (non-2xx, network errors, 5 s timeout) are reported on the error output and never stop the hub. Discord rate-limits webhooks, so a run with many alerts will produce `429` warnings that are reported and skipped.

**Order matters:** thresholds are compared to the value at that point of the chain. In the default config the temperature is converted to Fahrenheit first, so its thresholds are in °F (80.6 °F = 27 °C).

### Changing thresholds while the hub runs

Edit `warningThreshold` / `criticalThreshold` in the `config.json` the hub was started with and save: the next reading uses the new values, no restart needed. The alert text shows the threshold in use (`... is above warning ...`).

- Only the **values** are live. Adding or removing a `threshold` entry, changing its `sensorType` or reordering the entries needs a restart; so does any other setting (sources, conversions, smoothing, `delayMs`).
- A bad edit (broken JSON, `"abc"` instead of a number, warning above critical) changes nothing: the hub keeps all its current thresholds. Fix the file and save again.
- Each reload is reported on the error output: `Thresholds reloaded: CO2 warning 1000 -> 500, critical 1200 -> 600.` or `Thresholds not reloaded: <reason> Keeping the current thresholds.` The dashboard redraws over it quickly; to keep the messages, run with `2> reload.txt`.

### Examples of changes that need no code

- Kelvin instead of Fahrenheit: `unitConverter` with `"toUnit": "K", "factor": "1", "offset": "273.15"`.
- Add the second room: one more source `{ "type": "csv", "settings": { "path": "data/room-b.csv" } }`.
- Turn smoothing off: remove the `movingAverage` entry.
- Run instantly: `"delayMs": 0`.

## How it works

Sources are read **round-robin**: one reading from each source in turn, so every source appears on the dashboard from the start. Each reading goes through the transformation chain, then to every sink. When all sources are exhausted, the sinks are closed (the log file is flushed). Invalid CSV rows are reported on the error output and skipped.

| Project | Contents |
|---|---|
| `SensorHub.Core` | Shared data: `SensorReading`, `Alert`, `SensorType`, `AlertSeverity` |
| `SensorHub.Ingestion` | `ISensorSource`, `CsvSensorSource`, `RandomSensorSource` |
| `SensorHub.Processing` | `ITransformation`, `UnitConverter`, `MovingAverageSmoother`, `SensorAggregator`, `ThresholdAlerter`, `TransformationChain` |
| `SensorHub.Output` | `IOutputSink`, `ConsoleDashboardSink`, `LogFileSink`, `DiscordWebhookSink` (posts each alert to the webhook) |
| `SensorHub.Configuration` | `ConfigLoader`, `HubConfig`, `ComponentConfig`, `SourceFactory`, `TransformationFactory`, `SinkFactory`, `ThresholdReloader` (applies saved threshold values while the hub runs) |
| `SensorHub.Application` | `Program` (entry point), `Hub` (processing loop) |

`Hub` only knows the interfaces (`ISensorSource`, `ITransformation`, `IOutputSink`); the factories are the only place where concrete classes are named. Adding a source, transformation or sink means one new class, one line in its factory and one entry in `config.json`. The architecture is documented in [`documentation/`](documentation/) and the UML model in [`uml/`](uml/).

## Test data

`code/data/room-a.csv` and `code/data/room-b.csv` (2160 readings each) are generated by `code/tools/generate_sensor_csv.py`, with a few threshold spikes and malformed rows on purpose. From `code/`:

```bash
python tools/generate_sensor_csv.py --out data/room-a.csv --sensor-id room-a --seed 42
```
