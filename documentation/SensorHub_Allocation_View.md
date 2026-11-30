# Sensor Data Processing Hub - Allocation View

This document describes the allocation view of the Sensor Data Processing Hub: how the software maps to things outside the software. The module view shows how the code is organised and the C&C view shows what runs. This view shows **where the code is built** (projects and assemblies) and **where it runs** (machine, runtime, files).

The view is written to show modifiability: for each likely change, it tells which project is edited, which assemblies are rebuilt and what is redeployed.

In the UML model, the view is made of three diagrams. The two last ones are in the package `SensorHub / Allocation`; the first one is in the package `SensorHub`, next to the module packages it shows (this way EA does not print "(from SensorHub)" under each package):

| Diagram | Style | Shows |
|---|---|---|
| Allocation View - Implementation (modules) | Implementation | Each module and the assembly built from it |
| Allocation View - Implementation (references) | Implementation | The project references between the assemblies |
| Allocation View - Deployment | Deployment | The machine, the .NET runtime, the assemblies and the files |

A work assignment view is not included: it brings little for a project of this size.

## 1. Implementation: modules to assemblies

![Allocation View - Implementation (modules)](../uml/diagrams/allocation-view/Modules.png)

Each module of the module view is one C# project, built into one assembly. The `«manifest»` dependency says that the assembly contains the code of the module.

| Module | Project folder | Assembly | Namespace |
|---|---|---|---|
| Application | `code/src/SensorHub.Application/` | `SensorHub.Application.dll` (entry assembly) | `SensorHub.Application` |
| Configuration | `code/src/SensorHub.Configuration/` | `SensorHub.Configuration.dll` | `SensorHub.Configuration` |
| Ingestion | `code/src/SensorHub.Ingestion/` | `SensorHub.Ingestion.dll` | `SensorHub.Ingestion` |
| Processing | `code/src/SensorHub.Processing/` | `SensorHub.Processing.dll` | `SensorHub.Processing` |
| Output | `code/src/SensorHub.Output/` | `SensorHub.Output.dll` | `SensorHub.Output` |
| Core | `code/src/SensorHub.Core/` | `SensorHub.Core.dll` | `SensorHub.Core` |

Other files in the source tree:

| File | Role |
|---|---|
| `code/config.json` | Configuration of the hub (sources, chain, sinks, `delayMs`). Read where it is, not copied by the build. Its Discord webhook URL is a placeholder |
| `code/config.local.json` | Optional local copy of `config.json` with the real Discord webhook URL, passed as argument. Listed in `.gitignore`, never committed |
| `code/data/*.csv` | Input data. `config.json` uses `data/room-a.csv`; `data/room-b.csv` is a second room that can be added as one more source; `data/sample.csv` is not used by the shipped configuration |
| `code/tools/generate_sensor_csv.py` | Generates the CSV input files. Not part of the build |
| `code/SensorHub.sln` | Solution that builds every project, the six modules and the test project |
| `code/tests/SensorHub.Tests/` | xUnit test project. References the six module projects and is built with them, but it is not a module and is not deployed, so it is not drawn in the allocation diagrams (its six references would only test the code, not change the uses view) |
| `code/src/SensorHub.Application/Properties/launchSettings.json` | Visual Studio launch profile (working folder `code/`). IDE tooling, not deployed |

In .NET 8 every project, including the entry project, is built into a `.dll`. The build also creates a small launcher next to the entry assembly (`SensorHub.Application.exe` on Windows); it only starts `SensorHub.Application.dll` and is not a separate module.

## 2. Implementation: project references

![Allocation View - Implementation (references)](../uml/diagrams/allocation-view/References.png)

A `«reference»` dependency is a `<ProjectReference>` in the `.csproj` file. The references are **exactly the dependencies of the uses view**, drawn in the same layout:

| Project | References |
|---|---|
| `SensorHub.Application` | Configuration, Ingestion, Processing, Output, Core |
| `SensorHub.Configuration` | Ingestion, Processing, Output, Core |
| `SensorHub.Ingestion` | Core |
| `SensorHub.Processing` | Core |
| `SensorHub.Output` | Core |
| `SensorHub.Core` | none |

Because a project can only use the types of the projects it references, a forbidden dependency does not compile. For example, `SensorHub.Processing` has no reference to `SensorHub.Output`, so a `using SensorHub.Output;` in a transformation is a build error. The rules of the uses view are checked by the compiler on every build, not only by code review.

## 3. Deployment

![Allocation View - Deployment](../uml/diagrams/allocation-view/Deployment.png)

| Element | Type | Content |
|---|---|---|
| Presentation laptop | Node «device» | Any machine with the .NET 8 SDK (Windows, Linux or macOS) |
| .NET 8 runtime | Execution environment | Installed with the SDK. Runs the hub as one process |
| `SensorHub.Application.dll` and the five module assemblies | Artifacts «assembly» | The build output. The entry assembly manifests the `SensorHub` process of the C&C view |
| `config.json` | Artifact | Read at startup, and read again each time it is saved (threshold values only). Its folder is the working folder of the hub |
| `data/room-a.csv` | Artifact | Input data of the CSV source, in `data/` next to `config.json` |
| `hub.log` | Artifact | Written by the log sink, next to `config.json` (path set in `config.json`) |
| Terminal | (not drawn) | The console dashboard is shown in the terminal where the hub is started, on the same laptop. It is the `Console` of the C&C view |
| Discord | Node «external» | Discord's servers, not deployed by us. The hub process posts alerts to the webhook over the Internet. It is the `Discord` of the C&C view |
| `HTTPS (443)` | Communication path | Between the laptop and Discord. The only network link of the system |

Everything we deploy is on one machine: the assemblies in the build output, the data and configuration files in `code/`. The only other node is Discord's service, which the hub calls but does not deploy anything on. **Path rule:** the first program argument is the path of the configuration file; without an argument, `config.json` in the current folder is used. At startup the hub moves to the folder of `config.json`, so every relative path written in it (CSV files, log file) is relative to `config.json`, whatever folder the build output is in.

Running the hub from the `code/` folder (the SDK builds it first):

```
dotnet run --project src/SensorHub.Application
dotnet run --project src/SensorHub.Application -- path/to/other-config.json
```

`dotnet run` needs the SDK. An already built output only needs the runtime: `dotnet SensorHub.Application.dll path/to/config.json`.

## 4. Modifiability: impact of likely changes

The response measure of a change is what has to be edited, recompiled and redeployed. The table uses the project references above: when a project changes, the projects that reference it are recompiled too.

| Change | Edited | Assemblies recompiled | Redeployed |
|---|---|---|---|
| Change a warning or critical threshold | `config.json` (the file the hub was started with) | none | nothing, no restart: applied on the next reading after the file is saved |
| Change the chain order, a conversion, a window size or the delay, or add or remove a threshold rule | `config.json` (or another file passed as argument) | none | nothing, restart the hub |
| Use another input file | a CSV file and `config.json` | none | the CSV file, placed in `data/` |
| Use another Discord channel | the webhook URL in `config.local.json` (the file passed as argument) | none | nothing, restart the hub |
| Add a transformation (e.g. a median filter) | one class in Processing, one entry in `TransformationFactory`, `config.json` | Processing, Configuration, Application | the build output |
| Add a source (e.g. a socket feed) | one class in Ingestion, one entry in `SourceFactory`, `config.json` | Ingestion, Configuration, Application | the build output |
| Add a sink (e.g. CSV export; done for Discord) | one class in Output, one entry in `SinkFactory`, `config.json` | Output, Configuration, Application | the build output |
| Change a shared data type in Core | Core and every module that uses the changed member | all six | the build output |

What the table shows:

- **The most frequent changes need no compilation.** Conversions, thresholds and the chain are in `config.json`, a file next to the binaries, not compiled into them. Threshold values do not even need a restart. Editing `code/config.json` in the source tree only needs a build to copy it, or the file can be passed directly as argument.
- **A new source, transformation or sink never touches the other two kinds.** Adding a sink does not rebuild `SensorHub.Ingestion.dll` or `SensorHub.Processing.dll`, because neither references `SensorHub.Output`.
- **Core is the expensive one.** It is referenced by every project, so the module view keeps it to plain data types that should rarely change.

## 5. Rationale

| Decision | Tactic | Because |
|---|---|---|
| One project and one assembly per module | Encapsulate | The assembly boundary makes the interface of a module explicit: other modules see only its `public` types, helpers can stay `internal`. A change inside a module is compiled into one assembly |
| Project references = uses view | Restrict dependencies | The compiler rejects a forbidden dependency, so the module structure cannot erode silently |
| `config.json` and data files outside the binaries | Defer binding (configuration-time binding) | The chain, the conversions, the thresholds and the input change by editing files, without rebuilding or redeploying |
| `config.json` watched while the hub runs, threshold values reloaded | Defer binding (runtime binding) | The most tuned setting changes without stopping the demo; the file stays the single place where thresholds are written |
| Path of `config.json` given as a program argument | Defer binding (startup-time binding) | Several configurations can be kept side by side and chosen at launch, for example one per demo |
| Relative paths resolved against the folder of `config.json` | - | A configuration and its data files form one self-contained folder: the hub finds them whatever folder it is started from, which avoids "file not found" during the demo |
| One machine, one process | Simplicity | Nothing to install or connect for the demo. The single node keeps the deployment trivial. Discord is an external service, not a node we deploy |
| Real webhook URL only in a local, gitignored `config.local.json`; the shipped `config.json` keeps a placeholder | Defer binding (startup-time binding); security: keep secrets out of the repository | Anyone with the URL can post to the channel, so it must not be committed. The same build runs with either file |

**Future socket feed.** A socket source would add a second node (a sensor gateway) connected to the laptop over TCP. On the laptop, only `SensorHub.Ingestion.dll` (new source class), `SensorHub.Configuration.dll` (factory entry) and `SensorHub.Application.dll` (recompiled because it references them) change; Processing, Output and Core are unchanged. Because `hub` reads its sources in a single thread, a blocking socket would also require the concurrent variant described in the C&C view. This is a candidate modifiability scenario.

## 6. Modelling choices

| Choice | Alternative considered | Because |
|---|---|---|
| The implementation part is split into two diagrams: modules → assemblies, and references between assemblies | One diagram with packages, assemblies, manifests and references | With both, the 12 `«use»` arrows of the packages and the 12 `«reference»` arrows of the assemblies crossed each other and the diagram was unreadable |
| The references diagram uses the same layout as the uses view | Any layout | Putting the two diagrams side by side shows at a glance that the graphs are the same |
| `«reference»` stereotype on the dependencies between assemblies | Plain `«use»` | It names the C# mechanism (`<ProjectReference>`) and keeps it apart from the `«use»` relation between modules |
| The assemblies are nested in the .NET runtime node, the files in the laptop node | `«deploy»` arrows from each artifact to the node | Nesting is the UML notation for "deployed on". Seven `«deploy»` arrows would only add lines |
| `config.json`, `data/room-a.csv` and `hub.log` are the same model elements as in the C&C view | Separate artifacts for each view | One element per file, so the two views cannot disagree. In the C&C diagram, they appear as `Allocation::config.json` because they are owned by this view |
| The entry assembly `SensorHub.Application.dll` `«manifest»` the C&C `SensorHub` component | No link between deployment and C&C | It is the mapping between the two views: running this artifact creates that process |
| Discord is a node «external», linked to the laptop by a communication path `HTTPS (443)` | Leaving it out, as the terminal is | Unlike the terminal, Discord runs on other machines and is reached over the network. The view must show this dependency on a remote service and the protocol it uses |

## 7. Mapping to the other views

Summary below. The complete mapping between the three views, and how its consistency was checked, are in `SensorHub_View_Mapping.md`.

| Allocation element | Module view | C&C view |
|---|---|---|
| `SensorHub.<Module>.dll` | Module `<Module>` (`«manifest»`) | The components whose classes are in that module |
| `«reference»` between assemblies | `«use»` between modules | Every connector between components of two modules |
| `SensorHub.Application.dll` (entry assembly) | Application | The `SensorHub` process (`«manifest»`) |
| `config.json`, `data/room-a.csv`, `hub.log` | Read and written by Configuration, Ingestion, Output | Same elements, `«read»` / `«write»` |
| Terminal of the laptop | Written by `ConsoleDashboardSink` (Output) | `Console` «external» |
| `Discord` node «external» | Called by `DiscordWebhookSink` (Output) | `Discord` «external», `HTTPS POST` «call» from `discord` |

## 8. Status of the code

The code on `main` implements this view: one project per module, the twelve project references of the uses view, `config.json` with its data files read relative to its own folder, and the configuration path as program argument.
