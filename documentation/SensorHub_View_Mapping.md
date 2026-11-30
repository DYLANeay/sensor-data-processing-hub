# Sensor Data Processing Hub - Mapping Between Views

The architecture is documented in three views:

- the **module view** (`SensorHub_Module_View.md`): how the code is decomposed, which module uses which, the classes;
- the **component-and-connector view** (`SensorHub_CnC_View.md`): what runs and how it interacts;
- the **allocation view** (`SensorHub_Allocation_View.md`): where the code is built and where it runs.

This document shows how an element of one view corresponds to the elements of the other two, and how this mapping is kept consistent. The mapping is not only written here: it is stored in the UML model (`uml/SensorHub.qea`) as relationships, and it was checked against the model (section 5).

In the UML model, the mapping is drawn in the diagram **View Mapping** (package `SensorHub`):

![View Mapping](../uml/diagrams/view-mapping/ViewMapping.png)

Each horizontal band is one module. Left: its C&C components inside the `SensorHub` process. Middle: the module (package) and its classes, with the classes that become components on the left and the interfaces and data types on the right. Right: the assembly built from the module, deployed in the .NET 8 runtime on the laptop. `«trace»` arrows go from a component to its class, `«manifest»` arrows from an assembly to its module; the entry assembly also manifests the `SensorHub` process (arrow along the top).

## 1. How the views are linked in the model

| Link in the model | From | To | Meaning |
|---|---|---|---|
| `«trace»` dependency | C&C component | Class (module view) | The component is a runtime instance of that class |
| `«manifest»` dependency | Assembly (allocation view) | Module package (module view) | The assembly contains the code of that module |
| `«manifest»` dependency | `SensorHub.Application.dll` | `SensorHub` boundary (C&C view) | Running the entry assembly creates the hub process |
| `«reference»` dependency | Assembly | Assembly | A `<ProjectReference>`. Same graph as the `«use»` dependencies between modules |
| Nesting | Assembly / file | .NET runtime / laptop node | The assembly or file is deployed there |
| Shared element | `config.json`, `data/room-a.csv`, `hub.log` | - | The same artifacts appear in the C&C view («read» / «write») and in the deployment diagram |

## 2. Element mapping

One row per element of the module view. The **C&C** column says what the element becomes at runtime, the **Allocation** columns say where it is built and where it runs.

| Module | Element | C&C view | Assembly | Runs in |
|---|---|---|---|---|
| Application | `Program` | `startup` (with the classes of Configuration below) | `SensorHub.Application.dll` | .NET 8 runtime, laptop |
| Application | `Hub` | `hub` | `SensorHub.Application.dll` | idem |
| Configuration | `ConfigLoader`, `SourceFactory`, `TransformationFactory`, `SinkFactory` | `startup` | `SensorHub.Configuration.dll` | idem |
| Configuration | `HubConfig`, `ComponentConfig` | Data held by `startup` while it builds the components (not a component) | `SensorHub.Configuration.dll` | idem |
| Configuration | `ConfigSettings` (internal helper) | Called by the factories inside `startup` (not a component of its own) | `SensorHub.Configuration.dll` | idem |
| Configuration | `ThresholdReloader` | `reloader` | `SensorHub.Configuration.dll` | idem |
| Ingestion | `ISensorSource` «interface» | Connector `ISensorSource` (`hub` → sources) | `SensorHub.Ingestion.dll` | idem |
| Ingestion | `CsvSensorSource` | `csv` | `SensorHub.Ingestion.dll` | idem |
| Ingestion | `RandomSensorSource` | `random` | `SensorHub.Ingestion.dll` | idem |
| Processing | `ITransformation` «interface» | Connectors `ITransformation` (`hub` → `chain`) and `ITransformation {1..5}` (`chain` → steps) | `SensorHub.Processing.dll` | idem |
| Processing | `TransformationChain` | `chain` | `SensorHub.Processing.dll` | idem |
| Processing | `UnitConverter` | `converter` | `SensorHub.Processing.dll` | idem |
| Processing | `MovingAverageSmoother` | `smoother` | `SensorHub.Processing.dll` | idem |
| Processing | `SensorAggregator` | `aggregator` | `SensorHub.Processing.dll` | idem |
| Processing | `ThresholdAlerter` (with its nested record `Limits`) | `tempAlerter` and `co2Alerter` (two instances); `Limits` is data inside each of them | `SensorHub.Processing.dll` | idem |
| Output | `IOutputSink` «interface» | Connector `IOutputSink` (`hub` → sinks) | `SensorHub.Output.dll` | idem |
| Output | `ConsoleDashboardSink` | `dashboard` | `SensorHub.Output.dll` | idem |
| Output | `LogFileSink` | `log` | `SensorHub.Output.dll` | idem |
| Output | `DiscordWebhookSink` | `discord` | `SensorHub.Output.dll` | idem; it calls Discord's servers over HTTPS |
| Core | `SensorReading`, `Alert` | Data carried by the call connectors (not components) | `SensorHub.Core.dll` | idem |
| Core | `SensorType`, `AlertSeverity` «enumeration» | Values inside the data | `SensorHub.Core.dll` | idem |
| (all modules) | - | `SensorHub` boundary: the whole process | `SensorHub.Application.dll` loads the five other assemblies | idem |

What the mapping shows:

- **Classes become components, interfaces become connectors, Core types become data.** Every class with behavior has its component(s): one each, except `ThresholdAlerter`, which runs as two instances (temperature and CO2), and the startup classes, which share `startup` (the internal helper `ConfigSettings` runs inside it); every interface is the type of a connector; the Core types travel on the connectors. `HubConfig` and `ComponentConfig` are data used by `startup`, not components.
- **One module, one assembly.** Each column "Assembly" value is the module of the row.
- **`startup` is the only component that spans two modules** (Application and Configuration). It is the startup phase as a whole: `Program` drives it, the classes of Configuration do the work. Its two connectors to `hub` (`«create»` and `Run()`) are issued by `Program`, so they stay inside Application. This is written in the notes of those connectors.

## 3. Relationship mapping

Each `«use»` dependency of the uses view, the C&C connectors it allows, and the project reference that implements it.

| Uses view (module → module) | C&C view | Allocation view (`«reference»`) |
|---|---|---|
| Application → Configuration | inside `startup`: `Program` calls `ConfigLoader` and the factories (not drawn, same component); `startup` → `reloader` («create», `Start()`) | Application → Configuration |
| Application → Ingestion | `hub` → `csv`, `random` (`ISensorSource`) | Application → Ingestion |
| Application → Processing | `hub` → `chain` (`ITransformation`) | Application → Processing |
| Application → Output | `hub` → `dashboard`, `log`, `discord` (`IOutputSink`) | Application → Output |
| Application → Core | `SensorReading` passed on every call of `hub` | Application → Core |
| Configuration → Ingestion | the factories create `csv` and `random` at startup (inside `startup`, not drawn) | Configuration → Ingestion |
| Configuration → Processing | the factories create `chain` and its steps at startup; `reloader` → `tempAlerter`, `co2Alerter` (`UpdateThresholds()`) while the hub runs | Configuration → Processing |
| Configuration → Output | the factories create `dashboard`, `log` and `discord` at startup | Configuration → Output |
| Configuration → Core | the factories turn the sensor type of `config.json` into a `SensorType` | Configuration → Core |
| Ingestion → Core | the sources produce `SensorReading` | Ingestion → Core |
| Processing → Core | the steps read and change `SensorReading`, add `Alert` | Processing → Core |
| Output → Core | the sinks show and write `SensorReading` and `Alert` | Output → Core |
| (Processing → Processing) | `chain` → `converter`, `smoother`, `aggregator`, `tempAlerter`, `co2Alerter` (`ITransformation {1..5}`) | inside `SensorHub.Processing.dll` |

The three columns have the same dependencies. No C&C connector links two components whose modules may not use each other, and no project reference exists without a `«use»` dependency.

## 4. Files

| File | Module view | C&C view | Allocation view |
|---|---|---|---|
| `config.json` | Read by `ConfigLoader`, parsed into `HubConfig` (Configuration); watched by `ThresholdReloader` | `startup` «read», `reloader` «read» (at each save) | Artifact on the laptop; its folder is the working folder of the hub |
| `data/room-a.csv` | Read by `CsvSensorSource` (Ingestion) | `csv` «read» | Artifact in `data/`, next to `config.json` |
| `hub.log` | Written by `LogFileSink` (Output) | `log` «write» | Artifact next to `config.json` (path from `config.json`) |
| Console | Written by `ConsoleDashboardSink` (Output) | `Console` «external», `dashboard` «write» | The terminal where the hub is started |
| Discord channel (not a file) | Posted to by `DiscordWebhookSink` (Output), URL from `config.json` | `Discord` «external», `discord` → `Discord` (`HTTPS POST` «call») | `Discord` node «external», reached from the laptop by HTTPS (443). The real webhook URL is only in a local, gitignored `config.local.json` |

## 5. Consistency checks

The mapping was checked by querying the relationships stored in the UML model against five rules:

| # | Rule | Result (30.11.2026) |
|---|---|---|
| 1 | Each module package is manifested by exactly one assembly | 6 / 6 |
| 2 | Each C&C component (except the boundary and the «external» `Console` and `Discord`) traces to at least one class | 14 / 14 |
| 3 | Each connector between C&C components is allowed by the uses view (same module, or a `«use»` dependency; for `startup`, one of its modules must be allowed) | 17 / 17 |
| 4 | The `«reference»` dependencies are exactly the `«use»` dependencies | 12 = 12, identical |
| 5 | Each deployed assembly is nested in the .NET runtime | 6 / 6 |

All five rules hold. Rule 3 is the one that ties the C&C view to the module view: no component calls a component whose module it is not allowed to use. Rule 4 ties the allocation view to the module view: the build cannot contain a dependency that the uses view forbids. These rules should be checked again after any change to the model, so that the views cannot drift apart.

## 6. Following a change through the views

The mapping is what makes the modifiability scenarios measurable: a change is located in one view and its cost is read in the others.

**Add a sink (e.g. CSV export).**

- Module view: one new class `CsvExportSink` in Output, realising `IOutputSink`; one entry in `SinkFactory`. No other module changes.
- C&C view: one new component `export` on the existing `IOutputSink` connector of `hub`, and one new file «write». No other connector changes.
- Allocation view: `SensorHub.Output.dll`, `SensorHub.Configuration.dll` and `SensorHub.Application.dll` are recompiled; Ingestion, Processing and Core are not. One new artifact `export.csv` on the laptop.

**Done: the Discord sink (#25, #29).** This scenario was carried out, and the cost matched the prediction above.

- Module view: one new class `DiscordWebhookSink` in Output; one entry `"discord"` in `SinkFactory`. No other class changed.
- C&C view: one new component `discord` on the `IOutputSink` connector of `hub`, and one new external element `Discord` with an `HTTPS POST «call»` instead of a file.
- Allocation view: Output, Configuration and Application recompiled. Instead of a new file, a new external node `Discord`, reached by HTTPS.

**Done: the aggregator (#30, #27).** A transformation that adds readings did not fit the old contract (`Apply` returned one reading), so it was done in two steps.

- Module view: first the contract of `ITransformation` changed to return a list. That touched every step and `TransformationChain` (Processing) and one loop in `Hub` (Application), but no behavior. Then one new class `SensorAggregator` and one entry `"aggregator"` in `TransformationFactory`.
- C&C view: one new step `aggregator` (`ITransformation {3}`); the alerters move to `{4}` and `{5}`. `hub` now writes every reading returned by `chain`.
- Allocation view: Processing, Configuration and Application recompiled; Ingestion, Output and Core are not. One new entry in `config.json`.

Changing an interface is the expensive case in this architecture: every implementation and every caller is touched. Doing it alone, before the new class, kept each change small and easy to check.

**Change a threshold.**

- Module view: nothing.
- C&C view: same components and connectors. `reloader` sees the saved file and calls `UpdateThresholds()` on the alerter: the parameter changes while the hub runs.
- Allocation view: only `config.json` changes. No assembly is recompiled and the hub is not restarted.

**Change the smoothing window.**

- Module view: nothing.
- C&C view: same components and connectors, one parameter of `smoother` changes.
- Allocation view: only `config.json` changes. No assembly is recompiled; the hub is restarted.

**Add a socket feed source.**

- Module view: one new class in Ingestion realising `ISensorSource`; one entry in `SourceFactory`.
- C&C view: one new source component on the `ISensorSource` connector of `hub`. Because `hub` reads in a single thread, a blocking socket would stop the loop: see the rationale of the C&C view.
- Allocation view: a second node (sensor gateway) connected over TCP; `SensorHub.Ingestion.dll`, `SensorHub.Configuration.dll` and `SensorHub.Application.dll` are recompiled.
