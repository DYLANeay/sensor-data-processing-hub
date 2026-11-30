# Sensor Data Processing Hub - Component-and-Connector View

This document describes the component-and-connector (C&C) view of the Sensor Data Processing Hub: the runtime components, the connectors between them, how the system behaves at runtime, and why it is built this way. The module view (`SensorHub_Module_View.md`) shows how the code is organised. This view shows what exists and interacts **while the hub runs**.

In the UML model, the view is the diagram **C&C View - Runtime** in the package `SensorHub / Runtime (C&C)`.

![C&C View - Runtime](../uml/diagrams/cnc-view/CnC.png)

## 1. Overview

- **Style:** call-return with a central mediator. `hub` is the only component that calls the sources, the chain and the sinks; they never call each other. Inside the chain, the steps form a **pipe-and-filter** sequence: the readings returned by one step are the input of the next. The chain realises it by calling the steps one after the other.
- **Concurrency:** the processing loop runs in a single thread, the main thread. `startup` builds everything, starts `reloader`, calls `hub.Run()` and waits until it returns. `reloader` reacts to changes of `config.json` on a thread-pool thread; the only thing it touches is the thresholds of the two alerters.
- **Configuration:** all components are created and wired once, at startup, from `config.json`. Only the threshold values can change afterwards: `reloader` copies them into the running alerters when the file is saved. The diagram shows an example configuration: one CSV source, one random source, five steps and three sinks. The temperature and CO2 alerts are two instances of the same class, `ThresholdAlerter`.
- **Boundary:** the large `SensorHub` component is the hub process. The components inside it are its runtime parts (`name : Type`). The files, the console and Discord are outside: the process only reads or writes the files and the console, and calls Discord over HTTPS.

## 2. Element catalog

### 2.1 Components

| Component | Type (module view) | Responsibility | Interfaces |
|---|---|---|---|
| `SensorHub` | - (the whole executable) | The hub process. Contains every component below except `Console` and `Discord` | - |
| `startup` | `Program`, `ConfigLoader`, `SourceFactory`, `TransformationFactory`, `SinkFactory` | Reads `config.json`, creates every component and wires them, then calls `hub.Run()` | - |
| `csv` | `CsvSensorSource` | Streams readings from a CSV file | provides `ISensorSource` |
| `random` | `RandomSensorSource` | Generates simulated readings | provides `ISensorSource` |
| `hub` | `Hub` | Runs the processing loop | requires `ISensorSource`, `ITransformation`, `IOutputSink` |
| `chain` | `TransformationChain` | Calls its steps in the configured order | provides and requires `ITransformation` |
| `converter` | `UnitConverter` | Linear unit conversion (e.g. °C to °F) | provides `ITransformation` |
| `smoother` | `MovingAverageSmoother` | Moving average per (sensor, type) | provides `ITransformation` |
| `aggregator` | `SensorAggregator` | Next to each temperature reading, adds a reading `all-rooms` with the average of the latest temperature of every sensor | provides `ITransformation` |
| `tempAlerter` | `ThresholdAlerter` | Adds Warning or Critical alerts on temperature (thresholds in °F, after the conversion) | provides `ITransformation` |
| `co2Alerter` | `ThresholdAlerter` | Adds Warning or Critical alerts on CO2 | provides `ITransformation` |
| `reloader` | `ThresholdReloader` | Watches `config.json` while the hub runs and copies new threshold values into `tempAlerter` and `co2Alerter` | requires `UpdateThresholds()` of `ThresholdAlerter` |
| `dashboard` | `ConsoleDashboardSink` | Shows the latest value and alerts per (sensor, type), and the last 5 alerts raised | provides `IOutputSink` |
| `log` | `LogFileSink` | Appends each processed reading and its alerts to a file | provides `IOutputSink` |
| `discord` | `DiscordWebhookSink` | Posts each alert to a Discord channel through a webhook (HTTPS POST). A failure is reported on the error output, never fatal | provides `IOutputSink` |
| `Console` «external» | - | Standard output of the process | - |
| `Discord` «external» | - | Discord's webhook service, outside the process | - |

The steps are drawn next to `chain`, not inside it. In the module view, `TransformationChain` holds its steps by **aggregation** (a step can exist without the chain), not by composition. They are inside `SensorHub`, because every component lives exactly as long as the process.

### 2.2 Data stores

| Artifact | Used by | Content |
|---|---|---|
| `config.json` | `startup` (read), `reloader` (read again at each save) | Sources, transformation chain (steps, order, conversions, thresholds), sinks |
| `data/room-a.csv` | `csv` (read) | `timestamp,sensor_id,type,value,unit` |
| `hub.log` | `log` (write) | One line per processed reading, with its alerts |

The three files are owned by the allocation view (they are deployed next to the executable), which is why the diagram shows them as `Allocation::config.json`, and so on. The C&C view and the allocation view use the same model elements.

### 2.3 Connectors

| Connector | Between | Kind | Semantics |
|---|---|---|---|
| `Run()` «call» | `startup` → `hub` | Synchronous call | Starts the loop. Returns when every source is exhausted |
| «create» | `startup` → `hub` | Creation (startup only) | `startup` creates `hub` and every component it is wired to |
| «create», `Start()` «call» | `startup` → `reloader` | Creation and call (startup only) | `startup` creates `reloader` with the chain, starts it before `hub.Run()` and disposes it when `Run()` returns |
| `UpdateThresholds()` «call» | `reloader` → `tempAlerter`, `co2Alerter` | Synchronous call, from the watcher thread, asynchronous to `hub` | Replaces the warning and critical thresholds of one alerter in one step. The next reading checked by that alerter uses them |
| `ISensorSource` (assembly) | `hub` → `csv`, `random` | Synchronous call, pull | `hub` asks a source for its next `SensorReading` |
| `ITransformation` (assembly) | `hub` → `chain` | Synchronous call | `hub` passes a reading and gets back the transformed readings (usually one, two when the aggregator adds the average), with their alerts |
| `ITransformation {1}` to `{5}` (assembly) | `chain` → `converter`, `smoother`, `aggregator`, `tempAlerter`, `co2Alerter` | Synchronous call, ordered | `chain` calls each step in config order and passes every reading returned by step n to step n+1 |
| `IOutputSink` (assembly) | `hub` → `dashboard`, `log`, `discord` | Synchronous call, push | `Write()` for each reading returned by the chain, `Close()` once at the end |
| `HTTPS POST` «call» | `discord` → `Discord` | Remote synchronous call (HTTPS, 5 s timeout) | One POST per alert. A non-2xx status or a network error is reported on the error output and the hub goes on |
| «read» / «write» | components → artifacts, `Console` | File / stream I/O | Configuration, input data and outputs |

In an assembly connector, the ball is on the side that **provides** the interface and the socket on the side that **requires** it. The call goes from the socket to the ball. The data travelling on every call is a `SensorReading`, which carries its alerts.

## 3. Behavior

1. **Startup.** `startup` reads `config.json`. The factories create the sources, the steps (added to `chain` in the configured order) and the sinks. `startup` creates `hub` with them and calls `hub.Run()`.
2. **Loop.** `hub` repeats: take the next reading from a source, call `chain.Apply(reading)`, then call `Write()` on each sink for every reading the chain returns. `chain.Apply` calls `converter`, `smoother`, `aggregator`, `tempAlerter` and `co2Alerter` in turn. For a temperature reading, `aggregator` returns the reading and a new `all-rooms` reading with the average, and both go through the two alerters, so the average can raise alerts too. `discord` only posts the alerts; the other sinks show or log every reading. Sources are read round-robin: one reading from each source in turn, and a source that is exhausted is dropped from the rotation. After each reading `hub` waits `delayMs` (from `config.json`, 0 = no pause), so the dashboard visibly updates during the demo.
3. **Live threshold change.** When `config.json` is saved, `reloader` waits until the file has been quiet for 300 ms (editors save in several writes), reads it again and checks it the same way as at startup. If the file is valid and has the same threshold rules (same count, same sensor types, same order), it calls `UpdateThresholds()` on each alerter whose values changed and reports `Thresholds reloaded: ...`. Otherwise no alerter changes and it reports why (invalid file, or rules added, removed or retyped, which need a restart). Reports go to the error output.
4. **End.** When every source is exhausted, `hub` calls `Close()` on every sink, so the log file is flushed and closed, and `Run()` returns. `startup` then stops `reloader`.

The loop runs in one thread, so the state kept by `smoother` and `dashboard` needs no locking. The only state shared with another thread is the pair of thresholds in each alerter: it is replaced as one immutable object, so a reading is checked against the old pair or the new pair, never a mix.

## 4. Variability

The configuration file sets, without any code change:

- how many sources there are and of which kind (CSV file, random generator);
- which steps the chain contains, in which order, with which parameters (conversion factor and offset, window size, thresholds);
- while the hub runs: the warning and critical thresholds of the existing threshold rules (everything else needs a restart);
- which sinks are used, and their settings (log file path, Discord webhook URL);
- the pause after each reading (`delayMs`), for example 0 for a fast run and a few hundred milliseconds for the demo.

## 5. Rationale

| Decision | Tactic / pattern | Because |
|---|---|---|
| `hub` is the only component that calls sources, chain and sinks | Use an intermediary (mediator), restrict dependencies | Sources, steps and sinks are independent at runtime: a new sink never affects a source |
| Steps chained in a sequence, all behind `ITransformation` | Pipe-and-filter | A step can be added, removed or moved without changing the others |
| `hub` sees one `ITransformation`, not the steps | Encapsulate (Composite pattern) | `hub` does not change when the number or the order of the steps changes |
| Example order: convert, smooth, aggregate, then alert | Configuration choice | Thresholds are written in the converted unit, and alerting on smoothed values avoids alerts caused by a single noisy reading. The aggregator comes after the conversion (it only averages values in the same unit) and before the alerters, so the average is checked too. Another order only needs a change in `config.json` |
| A step returns a list of readings, and `chain` passes all of them on | Encapsulate (a more general contract) | A step can add readings (the average) without any change in `hub` or the sinks: they already handle any number of readings |
| `discord` catches every delivery error and reports it | Availability: handle the fault locally, degrade instead of failing | Discord is outside our control. If it is unreachable or rate-limits us, the console and the log still get every reading and the hub keeps running |
| Components created from `config.json` at startup | Defer binding (configuration-time binding) | The chain, the conversions and the sinks change by editing the file, without a rebuild |
| `reloader` watches `config.json` and updates the running alerters | Defer binding (runtime binding) | Thresholds are tuned while watching the data. Without a restart, the smoothing windows, the dashboard and the position in the sources are kept |
| Only threshold values are live; a changed rule set is rejected | Simplicity, limit the scope of runtime binding | Adding or removing a step at runtime would mean rebuilding the chain while `hub` uses it. Values only need one atomic swap per alerter |
| A bad file changes no alerter: the whole file is checked before any alerter is updated | Sanity checking (availability tactic, detect faults) | A typo during the demo cannot leave the hub half updated or stop it |
| One thread, `hub` pulls the readings | Simplicity over concurrency | Deterministic behavior, easy to test and to demo. Stateful steps need no locks |

The single-thread choice has a known cost: a source that blocks (for example a future socket feed waiting for data) stops the whole hub. The same holds for a sink: `discord` posts synchronously, so a slow webhook delays the loop by up to its 5 s timeout for each alert. The alternative is to run each source in its own task and let them fill a queue that `hub` consumes (producer/consumer, the *introduce concurrency* tactic). The interfaces would not change: only `hub` would gain a private queue. This is kept as a modifiability scenario rather than built now.

## 6. Modelling choices

These choices are about how the view is drawn in UML, not about the system itself. Each one was made so that the diagram says exactly what happens at runtime and agrees with the module view.

| Choice | Alternative considered | Because |
|---|---|---|
| The runtime components are parts (`name : Type`) inside a `SensorHub` boundary that stands for the process | Free-standing components on the diagram | Without a boundary, nothing shows what runs in the process and what is external. `Console` was only told apart by its stereotype. The boundary is also the element the allocation view places on the machine |
| Assembly connectors drawn directly between components, named after the interface (`ISensorSource`, `ITransformation`, `IOutputSink`). The ball is on the provider, the socket on the requirer | Provided and required interfaces drawn on each component, then linked by assembly connectors | With interfaces on the components, the tool draws the ball and socket twice (once on each component, once on the connector), which is hard to read. Naming the connector after the interface keeps the link with the module view |
| `chain` is linked to each step by an ordered connector `ITransformation {1}` to `{5}` | Data-flow arrows `SensorReading` from one step to the next | A C&C connector is a runtime interaction. The steps never call each other: `chain` calls each one in turn and passes the result on. Flow arrows between steps would show an interaction that does not exist. The pipe-and-filter idea is kept in the text and in a note, as the logical sequence of the data |
| The steps are drawn next to `chain`, not inside it | Steps nested inside `chain` | Nesting reads as composition, but the module view says aggregation (`0..1`): a step can exist without a chain. The two views would contradict each other |
| `startup` → `hub` has two connectors: `«create»` and `Run() «call»` | Only `«create»` | `startup` (the main thread) does not stop after building the components: it calls `hub.Run()` and waits for it. Creation happens once at startup, the call is the runtime entry point, so they are kept apart |
| The startup phase is in the same diagram as the processing loop | A runtime-only diagram, with startup left out | Creating the components from `config.json` is the *defer binding* tactic, one of the main decisions of the architecture. Leaving it out would hide where the configuration comes in |
| Files are artifacts and the console is an «external» component, linked by `«read»` and `«write»` | Leaving the files out, or drawing them as components | They are not part of the system, but the view must show what it reads and writes. Artifacts are the UML element for files |
| Discord is an «external» component, linked to `discord` by `HTTPS POST «call»` | An artifact with `«write»`, like `hub.log` | Discord is a remote service that answers each request (it can refuse it), not a file. A call connector shows that interaction |
| `reloader` is drawn next to `startup`, and its two `UpdateThresholds()` connectors run along the left edge of the boundary and under the steps | Straight lines from `reloader` to the alerters | Straight lines would cross `hub`, `chain` and the step connectors. Next to `startup`, the `«create»`, `Start()` and `«read»` connectors stay short |
| The configuration of `config.json` (2 sources, 5 steps, 3 sinks), stated in a note | Showing multiplicities instead of instances | A C&C view shows instances. The general multiplicities (`1..*` sources and sinks, `0..*` steps) are in the module view, so the note only says that this is one possible configuration |
| Each component is linked to its class by a `«trace»` dependency that is not drawn | Drawing the classes in the C&C diagram | The classes would double the size of the diagram. The `«trace»` links keep the mapping in the model (§7) without cluttering the view |
| The two notes are not attached to an element | Notes linked to `hub` and `chain` | Their links crossed the boundary and other components. The text names the element it talks about |

## 7. Mapping to the module view

Each component is linked to the class it instantiates by a `«trace»` dependency in the UML model. The complete mapping between the three views, and how it is checked, is in `SensorHub_View_Mapping.md`.

| C&C element | Module view element | Module |
|---|---|---|
| `startup` | `Program`, `ConfigLoader`, the three factories | Application, Configuration |
| `hub` | `Hub` | Application |
| `csv`, `random` | `CsvSensorSource`, `RandomSensorSource` | Ingestion |
| `chain`, `converter`, `smoother`, `aggregator`, `tempAlerter`, `co2Alerter` | `TransformationChain`, `UnitConverter`, `MovingAverageSmoother`, `SensorAggregator`, `ThresholdAlerter` | Processing |
| `dashboard`, `log`, `discord` | `ConsoleDashboardSink`, `LogFileSink`, `DiscordWebhookSink` | Output |
| `reloader` | `ThresholdReloader` | Configuration |
| Connector `UpdateThresholds()` | Operation `ThresholdAlerter.UpdateThresholds()` | Processing |
| Connectors `ISensorSource`, `ITransformation`, `IOutputSink` | Interfaces of the same name | Ingestion, Processing, Output |
| Connector `Run()` | Operation `Hub.Run()` | Application |
| Data on the call connectors (`ISensorSource`, `ITransformation`, `IOutputSink`) | `SensorReading`, `Alert` | Core |
| `SensorHub` boundary | The whole solution, built as one executable | All (the entry assembly `SensorHub.Application.dll` manifests it, see `SensorHub_Allocation_View.md`) |

Every connector corresponds to a dependency allowed by the uses view: `Application` uses `Ingestion`, `Processing` and `Output` through their interfaces, and `chain` → steps stays inside `Processing`. `reloader` → alerters goes from `Configuration` to `Processing`, which the uses view allows. No connector links two components whose modules are not allowed to use each other.
