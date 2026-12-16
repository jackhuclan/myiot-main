# VgAutoDrill.Infrastructure.Plugin

[简体中文](readme.zh-CN.md) | **English**

A plugin-based architecture framework for .NET (Generic Host) applications. It isolates customer-specific and feature-specific code into independently deployed plugins, keeping the host application stable while the business keeps evolving — all controlled by configuration, with zero `if-else` coupling in the host.

---

## Table of Contents

- [1. Overview](#1-overview)
- [2. Pain Points Solved](#2-pain-points-solved)
- [3. Benefits and Advantages](#3-benefits-and-advantages)
- [4. Core Principles](#4-core-principles)
- [5. Architecture Overview](#5-architecture-overview)
- [6. Core Components and Responsibilities](#6-core-components-and-responsibilities)
- [7. Plugin Extension Mechanism](#7-plugin-extension-mechanism)
- [8. Usage Guide](#8-usage-guide)
- [9. Applicable Scenarios](#9-applicable-scenarios)

---

## 1. Overview

VgAutoDrill.Infrastructure.Plugin is a lightweight plugin framework built on top of `Microsoft.Extensions.Hosting`. The host application keeps only the theme framework and core functional modules; every customer customization, custom feature and its configuration is packaged as a plugin. Plugins are discovered, loaded and installed into the DI container and configuration system automatically at startup — driven entirely by entries in `appsettings.json`.

The design follows the **Open-Closed Principle**:

- **Closed for modification** — the host program never changes when a new customer or feature arrives; customer logic is never bound to the host.
- **Open for extension** — add a new plugin and enable it in configuration. Multiple plugins can be combined: some are mandatory in every deployment, others act as "patches" on top of an existing plugin. Switching behavior only requires editing the configuration file.

## 2. Pain Points Solved

### 2.1 The multi-branch maintenance nightmare

Typical customer-customized projects evolve like this: one branch per customer, one branch per feature. When merging into main or cherry-picking into another customer branch, you constantly face "different situations need different features" — which inevitably produces `if-else`:

- The more the features diverge, the harder the `if-else` becomes to change;
- A change can accidentally break other customers' logic;
- Logic that only exists on some branches is painful to pick into new customer branches.

**The plugin approach**: one plugin per customer, and optionally one "plugin" per feature. `Enabled = true` turns it on; `Enabled = false` makes it completely invisible to the host. The whole product can live in **a single branch**: features that are not ready are simply not enabled (enable them only while testing).

### 2.2 Customer logic coupled into the host

Without plugins, every new customer means modifying the host program, and every customization means another branch of conditional logic inside the host. With plugins, the host is untouched: each plugin brings its own configuration and `ConfigureServices`, so customer logic never contaminates the host.

### 2.3 Hard-to-reuse shared features

When plugin B needs a feature inside plugin A, extract that feature into a new plugin C. Then the combinations A+C and B+C serve different customers. The more such extractions are done, the more reusable plugins exist — the software turns into flexible building blocks, and later development gets easier.

### 2.4 Hard-to-test tangled modules

Each plugin has a single responsibility and clear boundaries, which makes unit testing and integration testing straightforward and isolated.

## 3. Benefits and Advantages

| Dimension | Benefit |
|-----------|---------|
| **Host stability** | The host program is never modified; customer logic is not bound to it; no `if-else` accumulation |
| **Configuration-driven** | Enable/disable or combine plugins by editing `appsettings.json`; zero code change |
| **Single-branch development** | Customers and features become plugins instead of branches; one branch serves all customers |
| **Composability** | Mandatory plugins, patch-style plugins and shared plugins can be freely combined per deployment |
| **Reusability** | Shared features extracted into dedicated plugins accumulate into a reusable building-block library |
| **Testability** | Single-responsibility plugins are easy to test in isolation |
| **Independent versioning** | Host and plugins are versioned and released separately; a plugin fix ships without rebuilding the host |
| **Deployment flexibility** | Deliver different feature sets to different customers just by shipping different configurations |

## 4. Core Principles

### 4.1 The host owns the framework and core features

The host application is responsible only for the project theme framework and the main functional modules. It stays stable; all customer differences sink into plugins (closed for modification).

### 4.2 Plugins own customization and configuration

Customer-specific features, custom features and their configuration are fully encapsulated inside plugins. Each plugin brings its own JSON configuration and registers its services via `Install`.

### 4.3 Keep host-plugin interfaces minimal (1–2 interfaces)

The communication surface between the host and a plugin should be **one or two interfaces at most**. Multiple interfaces mean the plugin's responsibility is not singular — it faces multiple sources of change, and will eventually need to be split into multiple plugins. Interface count is an external measure of single responsibility: fewer interfaces, more cohesive plugins, more localized changes.

### 4.4 Promote shared features into standalone plugins

When a new plugin B needs a feature from an existing plugin A, do not reference A directly. Extract the shared feature into a new plugin C, so that combinations like A+C and B+C can satisfy different customers. Extractions accumulate into reusable building blocks.

### 4.5 Release the host and plugins with independent versions

The host and each plugin are independent release units with their own version numbers (separate assemblies / NuGet packages):

- Upgrading the host never forces a plugin upgrade, and a plugin fix ships on its own;
- Customers adopt updates on demand: replace the affected plugin and adjust configuration — no rebuild or redeployment of the host;
- Compatibility is guaranteed by the minimal interface contract from [4.3](#43-keep-host-plugin-interfaces-minimal-12-interfaces) — the more stable the interfaces, the looser the version coupling.

> **One-line summary**: the host owns the skeleton, plugins own the personality; at most two interfaces — more means split; promote shared features, reuse through composition; host and plugins release versions independently.

## 5. Architecture Overview

```mermaid
flowchart TB
    subgraph Host["Host Application (stable)"]
        HOST["Theme framework + core modules<br/>(zero customer logic, zero if-else)"]
        APPSETTINGS["appsettings.json: PluginSetupOptions entries<br/>(PluginDirectory / AssemblyFileName / PluginName / Enabled)"]
        USEPLUGINS["UsePlugins()<br/>(called just before Build())"]
    end

    subgraph Loader["Plugin Loading and Installation"]
        SELECTOR["PluginSetupSelector<br/>filter Enabled entries, load assemblies,<br/>discover IPluginSetupItem types"]
        DESCRIPTOR["PluginSetupDescriptor<br/>(path, name, assembly, setup type, entry)"]
        SETUP["IPluginSetupItem (per plugin)"]
        INSTALL["Install(services, configurationBuilder)<br/>add plugin JSON config, bind plugin options,<br/>register plugin services"]
    end

    subgraph Plugins["Plugin Assemblies (pluggable)"]
        P1["Customer A plugin"]
        P2["Customer B plugin"]
        P3["Shared / patch plugin C"]
    end

    subgraph Runtime["Runtime"]
        DI["DI Container<br/>(IServiceCollection)"]
        CONFIG["Merged IConfiguration<br/>(host config + plugin configs)"]
        APP["Host runs with the<br/>enabled feature set"]
    end

    APPSETTINGS --> USEPLUGINS
    USEPLUGINS --> SELECTOR
    P1 -->|LoadFrom| SELECTOR
    P2 -->|LoadFrom| SELECTOR
    P3 -->|LoadFrom| SELECTOR
    SELECTOR -->|Create| DESCRIPTOR
    DESCRIPTOR -->|Create| SETUP
    SETUP --> INSTALL
    INSTALL --> DI
    INSTALL --> CONFIG
    DI --> APP
    CONFIG --> APP
    HOST --> APP
```

The flow in one sentence: `UsePlugins()` reads the enabled plugin entries from configuration, `PluginSetupSelector` loads the assemblies and finds the matching `IPluginSetupItem` setup classes, each setup's `Install` merges its own configuration and registers its services into the DI container — then the host builds and runs.

## 6. Core Components and Responsibilities

| Component | Kind | Responsibility |
|-----------|------|----------------|
| `IHostBuilder.UsePlugins()` | Host extension | Entry point of the framework. Hooks a `ConfigureServices` callback that loads and installs all enabled plugins. Must be called **just before** `Build()`. An `IServiceCollection` overload is also available for scenarios without a `HostBuilder`. |
| `PluginSetupOptions` | Configuration model | The `List<PluginEntry>` bound from the `PluginSetupOptions` section of the host configuration. |
| `PluginEntry` | Configuration model | One plugin declaration: `Enabled` (on/off switch), `PluginDirectory` (plugin directory, defaults to the app base directory), `AssemblyFileName` (plugin assembly file, supports wildcards), `PluginName` (class name of the plugin's setup type), `LoadMode` (`Static` default / `Dynamic`). |
| `PluginSetupSelector` | Loader (internal) | Filters enabled entries with `LoadMode=Static`, loads the plugin assemblies via `Assembly.LoadFrom`, discovers non-abstract `IPluginSetupItem` implementations whose class name matches `PluginName`, and creates descriptors. |
| `PluginSetupDescriptor` | Descriptor | Immutable description of a plugin (file path, name, assembly, setup type, `PluginEntry`). Its `Create()` instantiates the setup class. |
| `IPluginSetupItem` | Plugin contract | The interface every plugin implements: exposes `PluginDescriptor` and performs `Install(IServiceCollection, IConfigurationBuilder)` — self-registration of configuration and services. |
| `IDynamicPluginSetup` | Optional lifecycle contract | Extends `IPluginSetupItem` with `OnLoaded(IServiceProvider)` / `OnUnloading()` callbacks; legacy plugins can still load in `Dynamic` mode without implementing it. |
| `IPluginManager` / `PluginHandle` | Dynamic runtime | Manages `LoadMode=Dynamic` plugins at runtime: `Load` / `UnloadAsync` / `ReloadAsync` / `LoadConfiguredPlugins` / `GetService<T>`; the handle resolves services from the plugin's isolated container. |
| `AddPluginRuntime()` | Host extension | Registers `IPluginManager` and a hosted startup loader for dynamic plugins; without it the host behaves exactly as in static mode. |

## 7. Plugin Extension Mechanism

### 7.1 Loading workflow

1. At startup, `UsePlugins()` reads the `PluginSetupOptions` section from the host configuration.
2. Disabled entries (`Enabled = false`) are collected into an exclusion list; only enabled entries proceed.
3. For each enabled entry, the assembly file is resolved from `PluginDirectory` + `AssemblyFileName` and loaded via `Assembly.LoadFrom` (missing files are skipped silently).
4. Types assignable to `IPluginSetupItem` (non-abstract) whose class name equals `PluginName` are selected, and a `PluginSetupDescriptor` is created for each.
5. Each descriptor's `Create()` instantiates the setup class, and `Install` is invoked with the shared `IServiceCollection` and a `ConfigurationBuilder` seeded with the host configuration.
6. Inside `Install`, the plugin adds its own JSON file to the configuration builder, binds its options section, registers its services, and marks `HasInstalled = true`.
7. After all plugins are installed, the merged configuration replaces the host context configuration and is registered as a singleton.

### 7.2 Conventions for writing a plugin

- Create a separate class library project for the plugin; it references only the framework package and the interfaces it needs.
- Implement one setup class per plugin, named exactly as the `PluginName` in configuration, taking a `PluginSetupDescriptor` in its constructor.
- Ship the plugin's own `*.json` configuration file alongside the assembly and load it inside `Install`.
- Keep the host-plugin surface to one or two interfaces; split plugins when responsibilities grow.

### 7.3 Composition patterns

- **Mandatory plugins**: features required by every deployment — always enabled in configuration.
- **Patch plugins**: a plugin that adjusts or extends the behavior of another plugin — enabled only for the customers that need the patch.
- **Shared plugins**: common features promoted into standalone plugins (see [Core Principles 4.4](#44-promote-shared-features-into-standalone-plugins)), combined as needed (A+C, B+C, ...).

## 8. Usage Guide

### 8.1 Install the package

```bash
dotnet add package VgAutoDrill.Infrastructure.Plugin
```

### 8.2 Declare plugins in the host's appsettings.json

```json
{
  "PluginSetupOptions": [
    {
      "PluginDirectory": ".",
      "AssemblyFileName": "yourPlugin.dll",
      "PluginName": "class name of YourPluginSetup",
      "Enabled": true
    }
  ]
}
```

### 8.3 Enable plugins in the host application

```csharp
var host = Host.CreateDefaultBuilder()
            .UsePlugins()
            .Build();
```

> Call `UsePlugins()` just before `Build()`.

### 8.4 Implement the plugin setup class in your plugin project

```csharp
internal class YourPluginSetup : IPluginSetupItem
{
    public YourPluginSetup(PluginSetupDescriptor pluginSetupDescriptor)
    {
        PluginDescriptor = pluginSetupDescriptor;
    }

    public PluginSetupDescriptor PluginDescriptor { get; }

    public bool HasInstalled { get; set; }
    public void Install(IServiceCollection services, IConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.AddJsonFile($"./YourPlugin.json", false);

        var configuration = configurationBuilder.Build();
        services.Configure<YourPluginSetupOptions>(configuration.GetSection(nameof(YourPluginSetupOptions)));

        HasInstalled = true;
        services.AddSingleton<IPlugin1, Plugin1>();
    }
}
```

### 8.5 Add the plugin's own configuration file

```json
{
  "YourPluginSetupOptions": {
    "Option1": "value1",
    "Option2": "value2"
  }
}
```

### 8.6 Enable / disable a plugin

Edit the host's `appsettings.json` only — set `"Enabled": true` to turn a plugin on, `"Enabled": false` to turn it off completely (the plugin stays invisible to the host). No recompile, no host change.

### 8.7 Dynamic loading (runtime hot-swap) and static-mode compatibility

Add `"LoadMode": "Dynamic"` to a plugin entry to opt into dynamic mode; when omitted it defaults to `Static`, so existing configuration and legacy plugins require no changes:

```json
{
  "PluginSetupOptions": [
    {
      "PluginDirectory": "plugins/DemoPlugin",
      "AssemblyFileName": "DemoPlugin.dll",
      "PluginName": "DemoPluginSetup",
      "LoadMode": "Dynamic",
      "Enabled": true
    }
  ]
}
```

Host registration and usage:

```csharp
services.AddPlugin(configuration);        // existing static path is unchanged (skips LoadMode=Dynamic entries)
services.AddPluginRuntime(configuration); // registers dynamic runtime; manages LoadMode=Dynamic entries only

var manager = provider.GetRequiredService<IPluginManager>();

// In a Generic Host, enabled Dynamic entries are loaded automatically by an IHostedService on startup;
// without a Host, load manually:
var handle = manager.Load(dynamicEntry);                       // load at runtime
var greeting = handle.GetService<IGreetingPlugin>();           // resolve from the plugin's isolated container
await manager.ReloadAsync(dynamicEntry.PluginName);            // unload and load again
await manager.UnloadAsync(dynamicEntry.PluginName);            // unload (handle becomes invalid)
```

#### 8.7.1 Contracts and registration

| Type | Role | Contract |
|------|------|----------|
| `IPluginSetupItem` | Required plugin contract | Implements `Install(IServiceCollection, IConfigurationBuilder)`; `PluginDescriptor` exposes the assembly path and entry |
| `IDynamicPluginSetup` | Optional lifecycle contract | Adds `OnLoaded(IServiceProvider)` and `OnUnloading()`; legacy plugins work without it |
| `IPluginManager` | Dynamic runtime | `Load` / `LoadConfiguredPlugins` / `UnloadAsync` / `ReloadAsync` / `GetService<T>` |
| `PluginHandle` | Runtime handle | `IsLoaded`, `Services`, `GetService<T>()`; invalidated on unload |
| `PluginEntry` | Configuration entry | `Enabled`, `PluginDirectory` (relative paths resolve against the host base directory), `AssemblyFileName`, `PluginName`, `LoadMode` |

Discovery and registration: `PluginSetupOptions` is an array of `PluginEntry`; the runtime locates the assembly from `PluginDirectory + AssemblyFileName`, finds the non-abstract `IPluginSetupItem` type whose class name exactly equals `PluginName`, instantiates it via `PluginSetupDescriptor` (constructor receives the descriptor), and calls `Install` against the plugin's own container. Dynamic plugins never enter the host container; resolve their services through the handle or `IPluginManager.GetService<T>(pluginName)`.

Load / unload flow:

1. Validate `Enabled=true`, `LoadMode=Dynamic`, non-empty `PluginName` and no duplicate load; resolve the assembly path and require the file to exist.
2. Create a collectible `DynamicPluginLoadContext`, load the entry assembly, find the setup type and instantiate it.
3. Build an isolated `IServiceCollection` and a `ConfigurationBuilder` seeded with host configuration; `Install` adds plugin JSON configuration and services.
4. Build the plugin `ServiceProvider`; if the setup implements `IDynamicPluginSetup`, call `OnLoaded(provider)`.
5. Publish `PluginHandle` and context. Any failure rolls back in reverse order (`OnUnloading` → dispose provider → unload ALC) and leaves no name registered, so a retry is possible.
6. `UnloadAsync` removes the plugin from the index, marks the handle unloaded, calls `OnUnloading`, disposes the plugin provider and unloads the ALC. `ReloadAsync` unloads and loads a fresh instance from the same entry. `DisposeAsync` unloads every dynamic plugin.

Enable / disable rules:

| Entry state | `AddPlugin()` / `UsePlugins()` (static) | Dynamic runtime |
|-------------|----------------------------------------|-----------------|
| `Enabled=true`, `LoadMode=Static` (default) | Loaded into the host container at startup; cannot be hot-unloaded | Ignored by `LoadConfiguredPlugins`; `Load` rejects it |
| `Enabled=true`, `LoadMode=Dynamic` | Skipped | Loaded at host startup after `AddPluginRuntime()`; can be loaded/unloaded/reloaded at runtime |
| `Enabled=false` | Excluded from static discovery | Skipped by `LoadConfiguredPlugins`; explicit `Load` throws `InvalidOperationException` |
| Missing / empty configuration | No plugins loaded | No plugins loaded |

Error handling strategy:

- **Startup batch loading** (`LoadConfiguredPlugins`): each entry is isolated; a failure is logged and skipped, while remaining plugins and host startup continue.
- **Explicit `Load`**: invalid arguments/mode, missing assembly or setup type, `Install` or `OnLoaded` failures propagate to the caller; the plugin provider and collectible ALC are disposed before rethrowing.
- **`OnLoaded` rollback**: the runtime best-effort calls `OnUnloading()` (its exception is logged without masking the original), disposes the plugin provider, unloads the ALC and rethrows.
- **Unload**: exceptions from `OnUnloading` or provider disposal are logged; the ALC is still unloaded and the handle is still retired, and `UnloadAsync` returns `true`. Unloading an unknown plugin returns `false`.
- **Reload / disposed manager**: reloading an unknown plugin or using a disposed manager throws and never leaves a half-loaded registration.

## 9. Applicable Scenarios

- **Customer-customized products**: one codebase serves many customers whose feature sets differ — each customer's customization is a plugin, enabled per deployment.
- **Multi-feature products under active development**: features not yet stable stay disabled in production; each feature is a "plugin" so development never blocks releases.
- **Products that used to manage one branch per customer**: collapse the branch sprawl into a single main branch plus per-customer configuration.
- **Systems that need on-site flexibility**: change feature combinations on a machine by editing configuration, without rebuilding or redeploying the host.
- **Teams pursuing building-block reuse**: shared capabilities are progressively extracted into reusable plugins and composed like building blocks.

---

**License**: MIT
