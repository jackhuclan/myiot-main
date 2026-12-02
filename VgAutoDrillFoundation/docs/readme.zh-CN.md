# VgAutoDrill.Infrastructure.Plugin

**简体中文** | [English](readme.md)

面向 .NET（Generic Host）应用的插件式架构框架。它将客户定制功能和特性功能隔离为独立部署的插件，主程序保持稳定、随业务持续演进——全部行为由配置驱动，主程序中零 `if-else` 耦合。

---

## 目录

- [1. 概述](#1-概述)
- [2. 解决的痛点](#2-解决的痛点)
- [3. 好处与优势](#3-好处与优势)
- [4. 核心原则](#4-核心原则)
- [5. 整体架构](#5-整体架构)
- [6. 核心组成与职责](#6-核心组成与职责)
- [7. 插件扩展机制](#7-插件扩展机制)
- [8. 使用介绍](#8-使用介绍)
- [9. 适用场景](#9-适用场景)

---

## 1. 概述

VgAutoDrill.Infrastructure.Plugin 是构建在 `Microsoft.Extensions.Hosting` 之上的轻量级插件框架。主程序只保留项目主题框架和核心功能模块；所有客户定制功能、自定义功能及其配置全部封装为插件。插件在启动时被自动发现、加载并安装到 DI 容器和配置系统——完全由 `appsettings.json` 中的配置项驱动。

设计遵循**开闭原则**：

- **对修改关闭** —— 新增客户或功能时主程序无需任何改动，客户逻辑不与主程序强绑定。
- **对扩展开放** —— 新增一个插件并在配置中启用即可。多个插件还可组合使用：有些是每次部署都必须包含的插件，有些只是对某个已有插件打的"补丁"。切换行为只需修改配置文件。

## 2. 解决的痛点

### 2.1 多分支维护噩梦

典型的客户定制项目会演变成：每个客户一个分支、每个 feature 一个分支。无论是 merge 到主分支还是 cherry-pick 到其他客户分支，都要不断面对"不同情况使用不同功能"的问题——不可避免地写出 `if-else`：

- 功能分歧越多，`if-else` 越难改动；
- 一处改动容易波及其他客户的逻辑；
- 只存在于某些分支上的逻辑，pick 到新客户分支同样困难。

**插件式方案**：每个客户做一个插件，每个 feature 也可以做一个"插件"。`Enabled = true` 启用，`Enabled = false` 则主程序完全不感知。整个产品只需**一个分支**：未开发好的功能不启用即可（当然测试时要启用）。

### 2.2 客户逻辑耦合进主程序

没有插件时，每来一个新客户都要修改主程序，每一条定制都是主程序里多一支条件逻辑。使用插件后，主程序零改动：每个插件自带配置和 `ConfigureServices`，客户逻辑永不污染主程序。

### 2.3 共用功能难以复用

当插件 B 需要插件 A 中的某个功能时，将该功能提取为新的插件 C。于是 A+C、B+C 的组合即可满足不同客户的需求。这样的提取做得越多，可复用的插件越多——整个软件就变成了灵活搭配的积木，后续开发也越来越容易。

### 2.4 纠缠的模块难以测试

每个插件职责单一、边界清晰，单元测试和集成测试都变得直接且相互隔离。

## 3. 好处与优势

| 维度 | 收益 |
|------|------|
| **主程序稳定** | 主程序永不被修改，客户逻辑不与其绑定，无 `if-else` 堆积 |
| **配置驱动** | 通过编辑 `appsettings.json` 启用/禁用或组合插件，零代码改动 |
| **单分支开发** | 客户和功能变成插件而不是分支，一个分支服务所有客户 |
| **可组合性** | 必选插件、补丁式插件、共用插件可按部署自由组合 |
| **可复用性** | 共用功能提取为独立插件，逐步沉淀为可复用的积木库 |
| **可测试性** | 职责单一的插件易于独立测试 |
| **独立版本** | 主程序与插件各自独立发布版本，插件修复发版无需重发主程序 |
| **部署灵活** | 仅通过下发不同配置，即可为不同客户交付不同功能集 |

## 4. 核心原则

### 4.1 主程序只负责框架与主功能

主程序只负责项目主题框架和主要功能模块，保持稳定；所有客户差异下沉到插件（对修改关闭）。

### 4.2 插件承载定制功能与配置

客户定制功能、自定义功能及其配置全部封装在插件内部。每个插件自带 JSON 配置文件，并通过 `Install` 注册自己的服务。

### 4.3 主程序与插件的通信接口保持极简（1~2 个）

主程序与插件之间的通信接口应**最多一到两个**。接口过多意味着插件职责不单一——它面对多个变化来源，最终需要拆分为多个插件。接口数量是"单一职责"的外部度量：接口越少，插件越内聚，变更越局部。

### 4.4 共用功能提前上浮为独立插件

当新插件 B 需要既有插件 A 中的某个功能时，不要直接引用 A，而是将该共用功能提取为新的插件 C，使 A+C、B+C 等组合可以满足不同客户的需求。提取会逐步沉淀为可复用的积木。

### 4.5 主程序与插件各自独立发布版本

主程序和每个插件都是独立的发布单元，各自维护自己的版本号（独立的程序集 / NuGet 包）：

- 主程序升级不强制插件同步升级，插件修复可以单独发版；
- 客户按需更新：只需替换对应插件并调整配置，主程序无需重新构建、重新部署；
- 兼容性由 4.3 中极简的接口契约保证——接口越稳定，版本越解耦。

> **一句话总结**：主程序管骨架，插件管个性；接口限两个，超了就拆分；共用要上浮，复用靠组合；主程序与插件各自发版。

## 5. 整体架构

```mermaid
flowchart TB
    subgraph Host["主程序（稳定）"]
        HOST["主题框架 + 核心模块<br/>（零客户逻辑、零 if-else）"]
        APPSETTINGS["appsettings.json: PluginSetupOptions 配置项<br/>（PluginDirectory / AssemblyFileName / PluginName / Enabled）"]
        USEPLUGINS["UsePlugins()<br/>（在 Build() 之前调用）"]
    end

    subgraph Loader["插件加载与安装"]
        SELECTOR["PluginSetupSelector<br/>过滤 Enabled 配置项、加载程序集、<br/>发现 IPluginSetupItem 类型"]
        DESCRIPTOR["PluginSetupDescriptor<br/>（路径、名称、程序集、Setup 类型、配置项）"]
        SETUP["IPluginSetupItem（每个插件一个）"]
        INSTALL["Install(services, configurationBuilder)<br/>添加插件 JSON 配置、绑定插件选项、<br/>注册插件服务"]
    end

    subgraph Plugins["插件程序集（可插拔）"]
        P1["客户 A 插件"]
        P2["客户 B 插件"]
        P3["共用 / 补丁插件 C"]
    end

    subgraph Runtime["运行时"]
        DI["DI 容器<br/>（IServiceCollection）"]
        CONFIG["合并后的 IConfiguration<br/>（主程序配置 + 插件配置）"]
        APP["主程序以启用后的<br/>功能集运行"]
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

一句话概括流程：`UsePlugins()` 从配置读取已启用的插件项，`PluginSetupSelector` 加载程序集并找到匹配的 `IPluginSetupItem` Setup 类，每个 Setup 的 `Install` 合并自身配置并将服务注册进 DI 容器——随后主程序构建并运行。

## 6. 核心组成与职责

| 组件 | 类型 | 职责 |
|------|------|------|
| `IHostBuilder.UsePlugins()` | 宿主扩展 | 框架入口。挂接一个 `ConfigureServices` 回调，加载并安装所有已启用的插件。必须在 `Build()` **之前**调用。另提供 `IServiceCollection` 重载，用于不使用 `HostBuilder` 的场景。 |
| `PluginSetupOptions` | 配置模型 | 从主程序配置的 `PluginSetupOptions` 节绑定的 `List<PluginEntry>`。 |
| `PluginEntry` | 配置模型 | 一条插件声明：`Enabled`（启用开关）、`PluginDirectory`（插件所在目录，默认为应用基目录）、`AssemblyFileName`（插件程序集文件名，支持通配符）、`PluginName`（插件 Setup 类的类名）。 |
| `PluginSetupSelector` | 加载器（内部） | 过滤已启用的配置项，通过 `Assembly.LoadFrom` 加载插件程序集，发现类名与 `PluginName` 匹配的非抽象 `IPluginSetupItem` 实现，并创建描述符。 |
| `PluginSetupDescriptor` | 描述符 | 插件的不可变描述（文件路径、名称、程序集、Setup 类型、`PluginEntry`）。其 `Create()` 实例化 Setup 类。 |
| `IPluginSetupItem` | 插件契约 | 每个插件必须实现的接口：暴露 `PluginDescriptor`，并执行 `Install(IServiceCollection, IConfigurationBuilder)`——完成配置与服务的自注册。 |

## 7. 插件扩展机制

### 7.1 加载流程

1. 启动时，`UsePlugins()` 从主程序配置读取 `PluginSetupOptions` 节。
2. 已禁用的配置项（`Enabled = false`）进入排除清单，只有已启用的配置项继续处理。
3. 对每个已启用配置项，由 `PluginDirectory` + `AssemblyFileName` 解析程序集文件并通过 `Assembly.LoadFrom` 加载（文件缺失时静默跳过）。
4. 筛选出可赋值给 `IPluginSetupItem`（非抽象）且类名等于 `PluginName` 的类型，并为每个类型创建 `PluginSetupDescriptor`。
5. 每个描述符的 `Create()` 实例化 Setup 类，并以共享的 `IServiceCollection` 和已注入主程序配置的 `ConfigurationBuilder` 调用 `Install`。
6. 在 `Install` 内部，插件向配置构建器添加自己的 JSON 文件、绑定自己的选项节、注册自己的服务，并置 `HasInstalled = true`。
7. 所有插件安装完成后，合并后的配置替换宿主上下文配置，并注册为单例。

### 7.2 插件编写约定

- 为插件创建独立的类库项目；只引用框架包及其所需接口。
- 每个插件实现一个 Setup 类，类名与配置中的 `PluginName` 完全一致，构造函数接收 `PluginSetupDescriptor`。
- 插件自带的 `*.json` 配置文件随程序集一起发布，并在 `Install` 中加载。
- 主程序与插件的交互面保持一至两个接口；职责增长时拆分插件。

### 7.3 组合模式

- **必选插件**：每次部署都必须包含的功能——在配置中始终启用。
- **补丁插件**：对另一个插件的行为进行调整或扩展的插件——仅为需要该补丁的客户启用。
- **共用插件**：上浮为独立插件的公共功能（见[核心原则 4.4](#44-共用功能提前上浮为独立插件)），按需组合（A+C、B+C、...）。

## 8. 使用介绍

### 8.1 安装 NuGet 包

```bash
dotnet add package VgAutoDrill.Infrastructure.Plugin
```

### 8.2 在主程序的 appsettings.json 中声明插件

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

### 8.3 在主程序中启用插件

```csharp
var host = Host.CreateDefaultBuilder()
            .UsePlugins()
            .Build();
```

> 请在 `Build()` 之前调用 `UsePlugins()`。

### 8.4 在插件项目中实现 Setup 类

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

### 8.5 添加插件自己的配置文件

```json
{
  "YourPluginSetupOptions": {
    "Option1": "value1",
    "Option2": "value2"
  }
}
```

### 8.6 启用 / 禁用插件

只需编辑主程序的 `appsettings.json`：置 `"Enabled": true` 启用插件，置 `"Enabled": false` 则插件完全关闭（主程序完全不感知）。无需重新编译，主程序零改动。

## 9. 适用场景

- **客户定制产品**：一套代码服务多个功能集不同的客户——每个客户的定制是一个插件，按部署启用。
- **多功能持续演进的产品**：尚未稳定的功能在生产环境保持禁用；每个 feature 是一个"插件"，开发不再阻塞发布。
- **曾经按客户维护分支的产品**：将分支蔓延收敛为单一主分支 + 按客户的配置。
- **需要现场灵活性的系统**：通过编辑配置即可改变机器上的功能组合，无需重新构建或重新部署主程序。
- **追求积木式复用的团队**：公共能力逐步提取为可复用插件，像搭积木一样组合系统。

---

**许可证**：MIT
