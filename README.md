<div align="center">

# Buffalo Framework

**面向现代 .NET 的全栈基础设施组件库 & 高性能自研 BQL ORM 框架**  
*支持 .NET 8.0 (主干推荐) 与 .NET Framework 2.0 ~ 4.8 经典运行时*

[![.NET 8.0](https://img.shields.io/badge/.NET-8.0-blue.svg)](https://dotnet.microsoft.com/download)
[![C# 12](https://img.shields.io/badge/C%23-12.0-orange.svg)](https://docs.microsoft.com/dotnet/csharp/)
[![Visual Studio 2022](https://img.shields.io/badge/VS%20Extension-2022+-purple.svg)](SourceCode/Buffalo.DBToolsPackage2026)
[![AI-Agent Ready](https://img.shields.io/badge/AI%20Agent-Native%20Ready-success.svg)](BuffaloAgentMD/)
[![License](https://img.shields.io/badge/License-MIT%20%2F%20Custom-green.svg)](#-开源协议与使用声明)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](https://github.com/taisandog/buffalobro/pulls)

</div>

---

## 📖 框架简介

**Buffalo** 是一个经过大规模生产实践检验的 .NET 企业级全栈基础设施库。它不仅包含一套完全面向对象的自研强类型 ORM 引擎（**BQL - Buffalo Query Language**），还深度覆盖了多云对象存储、多级分布式缓存、多端消息队列、MongoDB 驱动、高并发 IOCP 网络通信、Visual Studio 可视化代码生成插件以及底层高性能工具链。

### 🌟 核心设计理念

1. **统一抽象，多后端透明切换**：业务代码仅依赖抽象接口，具体底层实现（如 Redis / Memcached、Kafka / RabbitMQ、阿里云 OSS / 腾讯云 COS / 本地存储）完全通过连接串或工厂动态切换，杜绝与厂商 SDK 深度绑定。
2. **极端性能优化**：底层深度应用 IL 动态发射反射（FastReflection）、线程安全无锁/细粒度锁设计、内存缓冲池与 Windows IOCP 高性能完成端口模型。
3. **可视化三层架构 + 代码生成插件**：配套提供 Visual Studio 2022+ 可视化类设计器插件（`Buffalo.DBToolsPackage2026`），实现“表到实体”、“实体到表”、一键生成 `BQLEntity` 强类型句柄与 `DataAccess` 数据层，告别原生 SQL 拼接与重复模板代码。
4. **🤖 原生 AI Agent-Native 适配**：业界首个深度针对现代 AI 编码助手（**Cursor、Claude Code、GitHub Copilot、Google Antigravity、Windsurf**）定制完整规则集的开源体系。提供专门的负向约束红线表、Golden Snippets 代码卡片与分册规则（见 [`BuffaloAgentMD/`](BuffaloAgentMD/)），杜绝 LLM 幻觉，让 AI 输出 100% 规范的 Buffalo 架构代码。

---

## 🏗️ 架构拓扑与组件依赖

```text
                           Buffalo.Kernel (底层通用核心)
                                  │
                    ┌─────────────┼─────────────┐
                    ▼             ▼             ▼
           Buffalo.ArgCommon  Buffalo.DB   Buffalo.IOCP (网络库)
                    │             │
                    │     ┌───────┼───────────┬────────────┐
                    │     ▼       ▼           ▼            ▼
                    │  Data.*  QueryCache  MongoDB        MQ
                    ▼
               Buffalo.Storage
```

- **现代主干版本**：位于 [`SourceCodeCore/BuffaloCore/`](SourceCodeCore/BuffaloCore/)（基于 **.NET 8.0** 与 **C# 12** 构建，推荐所有新项目使用）。
- **经典历史版本**：位于 [`SourceCode/`](SourceCode/)（兼容 .NET Framework 2.0 ~ 4.8 经典项目）。
- **配套开发插件**：位于 [`SourceCode/Buffalo.DBToolsPackage2026/`](SourceCode/Buffalo.DBToolsPackage2026/)（面向 VS 2022+ 的可视化代码生成插件）。

---

## 📦 核心功能模块一览

每个模块均提供独立的详细技术分册说明，点击链接即可直接查阅：

| 组件 | 功能定位 | 支持的后端实现 / 关键特性 | 技术参考分册 |
|---|---|---|:---:|
| **Buffalo.DB** | **核心自研 ORM 引擎** | 强类型 BQL 语法树、实体脏属性自动跟踪、悲观排它锁（`LockUpdate`）、批量更新删除、分布式事务 | [📘 Buffalo.DB.md](BuffaloMD/Buffalo.DB.md) |
| **Buffalo.Kernel** | **底层基础工具链** | 全局安全类型转换（`ValueConvertExtend`）、快速反射（IL 发射）、并发上下文锁（`Lock` / `AsyncTaskLock`）、MD5/AES 加密、连接串解析 | [📘 Buffalo.Kernel.md](BuffaloMD/Buffalo.Kernel.md) |
| **Buffalo.ArgCommon** | **统一通信与结果协议** | 统一 API 返回载体 `APIResault`（`state/message/data`）、状态枚举 `ResaultType`、`ArgValues` 请求参数安全解析、JSON 序列化扩展 | [📘 Buffalo.ArgCommon.md](BuffaloMD/Buffalo.ArgCommon.md) |
| **Buffalo.Storage** | **统一多云对象存储** | 阿里云 OSS、腾讯云 COS、华为云 OBS、AWS S3、本地磁盘/局域网共享，全套同步与异步 API，统一返回 `APIResault` | [📘 Buffalo.Storage.md](BuffaloMD/Buffalo.Storage.md) |
| **Buffalo.QueryCache** | **多级可插拔缓存** | Redis（StackExchange.Redis）、Memcached、进程内内存，内置 Hash、List、ZSet 与分布式排它锁 `QueryCacheLockAsync` | [📘 Buffalo.QueryCache.md](BuffaloMD/Buffalo.QueryCache.md) |
| **Buffalo.MQ** | **分布式消息队列总线** | Apache Kafka、RabbitMQ、Redis Stream/List、MQTT 协议，支持生产者抽象、消费者监听与可靠 ACK 机制 | [📘 Buffalo.MQ.md](BuffaloMD/Buffalo.MQ.md) |
| **Buffalo.MongoDB** | **MongoDB 强类型封装** | 文档实体映射、自增主键支持、`ConditionList` 条件构造器、批量安全更新、副本集事务 | [📘 Buffalo.MongoDB.md](BuffaloMD/Buffalo.MongoDB.md) |
| **Buffalo.IOCP** | **高性能异步网络通信** | 基于 Windows 完成端口（IOCP），高性能并发 Socket 服务端、内置私有二进制防粘包协议 `FastNetAdapter` 与 WebSocket 支持 | [📘 Buffalo.IOCP.md](BuffaloMD/Buffalo.IOCP.md) |

### 🗄️ 多数据库方言适配驱动（自动适配 BQL 语法树、分页与元数据探测）

| 数据库 | 驱动适配包 | 特性与语法支持 | 详细文档 |
|---|---|---|:---:|
| **MySQL / MariaDB** | `Buffalo.Data.MySQL` | 原生 `LIMIT` 分页、`utf8mb4` 全字符集、`LAST_INSERT_ID()` 自增回填、模式探测 | [📘 文档](BuffaloMD/Buffalo.Data.MySQL.md) |
| **Oracle** | `Buffalo.Data.Oracle` | 兼容 10g/11g/12c+、`ROWNUM` 分页、序列管理器 `SequenceManager`、冒号命名参数 | [📘 文档](BuffaloMD/Buffalo.Data.Oracle.md) |
| **PostgreSQL** | `Buffalo.Data.PostgreSQL` | 原生 `LIMIT OFFSET` 分页、自增序列、模式 Schema 自动化探测 | [📘 文档](BuffaloMD/Buffalo.Data.PostgreSQL.md) |
| **SQLite** | `Buffalo.Data.SQLite` | 嵌入式单文件数据库、WAL 日志并发模式、本地轻量离线存储 | [📘 文档](BuffaloMD/Buffalo.Data.SQLite.md) |
| **IBM DB2** | `Buffalo.Data.DB2` | `ROW_NUMBER() OVER()` 高精度窗口分页、SYSCAT 系统目录探测 | [📘 文档](BuffaloMD/Buffalo.Data.DB2.md) |
| **SQL Server** | `Buffalo.DB`（内置） | 内置支持 SqlServer 2000 / 2005 / 2008 / 2012 / 2019+ 方言与分页驱动 | [📘 文档](BuffaloMD/Buffalo.DB.md) |

---

## 🛠️ Visual Studio 2022+ 可视化代码生成插件 (DBTools)

针对 Visual Studio 2022+ 开发了专用的可视化代码生成扩展插件：[`Buffalo.DBToolsPackage2026`](SourceCode/Buffalo.DBToolsPackage2026/)。

```text
┌────────────────────────────────────────────────────────┐
│             Visual Studio 类设计器 (.cd 文件)           │
│       支持图形化拖拽类、属性、字段、类型与注释说明       │
└──────────────────────────┬─────────────────────────────┘
                           │
       ┌───────────────────┴───────────────────┐
       ▼                                       ▼
【表到实体 (DB -> Entity)】             【实体到表 (Entity -> DB)】
从现有数据库读取表结构与元数据           根据类图设计自动创建或修改
自动生成 EntityBase 实体类               目标数据库表、字段类型与约束
       │                                       │
       └───────────────────┬───────────────────┘
                           ▼
             【一键生成数据层与 BQL 实体】
  ┌────────────────────────┼────────────────────────┐
  ▼                        ▼                        ▼
[项目].BQLEntity        [项目].DataAccess       [项目].Business (可选)
- BQLDataBaseHandle      - IDataAccess 接口       - 继承 BusinessModelBase<T>
- BQLEntityTableHandle   - BqlDataAccess 继承类   - 预置标准 CRUD 业务脚手架
- 强类型表/列静态操作句柄 - DataAccessLoader 映射
```

- **类图与双向同步**：在 VS 类设计器（`.cd`）空白处右键即可执行“表到实体”或“实体到表”，快速完成数据库逆向工程与数据模型驱动建表。
- **自动化生成强类型 BQL 句柄**：自动生成 `[DBName].cs` 与表句柄，在业务代码中直接以 `CIWDB.CIWAccount.Status == 1` 编写强类型查询，彻底告别魔术字符串。
- **详尽插件使用说明**：请查阅 [📘 Buffalo.DBTools 插件使用指南](BuffaloMD/Buffalo.DBTools.md)。

---

## ⚡ 极速代码体验（典型三层架构 Golden Snippets）

### 1. BQL 强类型实体查询、分页与排它锁（防并发超卖）
```csharp
using Buffalo.DB.QueryConditions;
using Buffalo.ArgCommon;
using System.Collections.Generic;

public class OrderBusiness : BusinessModelBase<OrderInfo>
{
    // 分页复合查询
    public List<OrderInfo> QueryOrders(string keyword, int pageIndex, int pageSize, out long total)
    {
        ScopeList lstScope = new ScopeList();
        if (!CommonMethods.IsNullOrWhiteSpace(keyword))
        {
            lstScope.Add(MyProjectDB.OrderInfo.OrderNo.Like("%" + keyword + "%"));
        }
        lstScope.Add(MyProjectDB.OrderInfo.Status == 1);
        lstScope.SortList.Add(MyProjectDB.OrderInfo.CreateTime, SortType.Desc);
        lstScope.Page = new PageContent { CurrentPage = pageIndex, PageSize = pageSize };

        List<OrderInfo> list = SelectList(lstScope);
        total = lstScope.Page.TotalRecord; // 总数自动填充，无需额外查 Count
        return list;
    }

    // 加排它锁查询未支付订单（底层生成 SELECT ... FOR UPDATE，防并发重复支付）
    public OrderInfo GetOrderForPay(long orderId)
    {
        ScopeList lstScope = new ScopeList();
        lstScope.Add(MyProjectDB.OrderInfo.Id == orderId);
        lstScope.Add(MyProjectDB.OrderInfo.PayStatus == 0);
        lstScope.ForUpdate = BQLLockType.LockUpdate;

        return GetUnique(lstScope);
    }
}
```

### 2. 控制器统一入参解析与标准结果输出
```csharp
[HttpPost("login")]
public string Login([FromBody] Dictionary<string, object> oargs)
{
    if (oargs == null) return ApiCommon.GetFault("参数不能为空").ToJson();
    try
    {
        ArgValues args = new ArgValues(oargs);
        string name = args.GetDataValue<string>("name");
        string pwd = args.GetDataValue<string>("pwd");

        AccountBusiness bo = new AccountBusiness();
        APIResault res = bo.DoLogin(name, pwd);
        return res.ToJson(); // 统一返回 { "state": 1, "message": "...", "data": ... }
    }
    catch (Exception ex)
    {
        return ApiCommon.GetException(ex).ToJson();
    }
}
```

### 3. 统一多云对象存储（一行切换 OSS / COS / 本地存储）
```csharp
using Buffalo.Storage;
using Buffalo.ArgCommon;

// 无论底层配置为阿里云 OSS、腾讯云 COS 还是华为云 OBS，业务层代码 100% 相同：
IFileStorage storage = FSCreater.Create("OSS", connString);

// 异步上传并返回统一规范结果
await using (FileStream stream = File.OpenRead("avatar.png"))
{
    APIResault res = await storage.SaveFileAsync("/avatars/u1001.png", stream, stream.Length);
    if (res.IsSuccess)
    {
        Console.WriteLine("公网访问地址: " + storage.InternetUrl + "/avatars/u1001.png");
    }
}
```

### 4. 多级缓存与分布式排它锁
```csharp
using Buffalo.QueryCache;
using Buffalo.DB.CacheManager;

ICacheAdaper cache = CacheLoader.GetCache(null, "redis", connString);

// 分布式排它锁保护关键业务（如秒杀、支付回调）
QueryCacheLockAsync cacheLock = cache.GetCacheLockAsync("lock:order:1001", null);
if (await cacheLock.LockAsync(TimeSpan.FromSeconds(5)))
{
    try
    {
        // 临界区业务处理...
    }
    finally
    {
        await cacheLock.UnLockAsync();
    }
}
```

---

## 🤖 AI Agent 深度适配体系（Cursor / Antigravity / Claude / Copilot）

Buffalo 框架原生深度拥抱 AI 时代，为了消除大模型在未见过的私有框架上的幻觉惯性，我们建立了专门的 **AI Agent 规范文档体系**（全部放置在 [**`BuffaloAgentMD/`**](BuffaloAgentMD/) 目录下）。

### 🚀 如何在业务项目中接入 AI 规则？
1. **一键拷贝**：将 [`BuffaloAgentMD/AGENTS.md`](BuffaloAgentMD/AGENTS.md) 复制到您的业务项目根目录（或重命名为 `.cursorrules` / `CLAUDE.md` / `.github/copilot-instructions.md`）；
2. **查阅指南**：详细配置方式与各大工具生效机制请查阅 [**`BuffaloAgentMD/使用方式.txt`**](BuffaloAgentMD/使用方式.txt) 与 [**`BuffaloAgentMD/说明.txt`**](BuffaloAgentMD/说明.txt)；
3. **分册参考**：包含了 BQL、Kernel、ArgCommon、Storage、Cache、MQ 等各模块的专属 Prompt 规则卡片与提问模版库。

---

## 🛠️ 快速编译与运行

### 1. 环境准备
- 安装 [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Visual Studio 2022 (v17.8+) 或带有 C# Dev Kit 的 VS Code / JetBrains Rider

### 2. 编译项目
```bash
# 克隆仓库
git clone https://github.com/taisandog/buffalobro.git
cd buffalobro/SourceCodeCore/BuffaloCore

# 还原依赖并编译 Release 版本
dotnet restore BuffaloCore.sln
dotnet build BuffaloCore.sln -c Release
```
> 各组件已开启 `GeneratePackageOnBuild`，Release 编译完成后将在各子项目的 `bin/Release` 目录下自动生成对应的 `.nupkg` NuGet 包，便于搭建企业私有包仓库或直接本地引用。

---

## 📂 代码库目录导航

```text
buffalobro/
├── SourceCodeCore/
│   └── BuffaloCore/               # 【推荐】面向 .NET 8.0 现代运行时的完整基础库源码
│       ├── Buffalo.Kernel/        # 核心通用工具与快速反射
│       ├── Buffalo.ArgCommon/     # 统一通信参数与 APIResault
│       ├── Buffalo.DB/            # ORM 核心引擎与 BQL 语法树
│       ├── Buffalo.Data.*/        # MySQL/Oracle/PostgreSQL/SQLite/DB2 方言驱动
│       ├── Buffalo.Storage/       # 统一对象存储抽象
│       ├── Buffalo.QueryCache/    # 统一多级缓存抽象
│       ├── Buffalo.MQ/            # 统一消息队列抽象
│       ├── Buffalo.IOCP/          # 高性能网络通信组件
│       └── Buffalo.MongoDB/       # MongoDB 强类型包装
├── SourceCode/
│   ├── Buffalo.DBToolsPackage2026/ # Visual Studio 2022+ 代码生成与实体设计器插件
│   └── ...                        # .NET Framework 2.0 ~ 4.8 经典源码版本
├── BuffaloMD/                     # 【技术分册库】面向开发者的各组件详细技术文档与 API 参考
│   ├── README.md                  # 技术文档总索引导航
│   ├── Buffalo.DBTools.md         # VS 代码生成插件指南
│   ├── 使用方式.txt                # 开发者日常使用指导
│   └── 说明.txt                   # 技术文档体系说明
├── BuffaloAgentMD/                # 【AI Agent 专属】面向 AI 助手的防幻觉规则集与 Prompt 库
│   ├── AGENTS.md                  # 核心全量规则文件（可直接放入业务项目根目录）
│   ├── Buffalo_Agent_*.md         # 各模块 Agent 专用反向约束与代码卡片
│   ├── 使用方式.txt                # Cursor / Antigravity / Claude / Copilot 配置指南
│   └── 说明.txt                   # AI 规则架构与防幻觉设计原理解析
├── OtherPorject/                  # 辅助工具、历史插件安装包与 Demo 演示项目
└── 使用文档/                      # 历史部署与配置参考文档
```

---

## 📄 开源协议与使用声明

本项目遵循开源社区规范。商业应用或引入前，欢迎与作者联系了解更多最佳实践支持。

- **作者**：taisandog
- **GitHub 主页**：[https://github.com/taisandog](https://github.com/taisandog)
- **代码仓库**：[https://github.com/taisandog/buffalobro](https://github.com/taisandog/buffalobro)
- **历史下载与教程**：[https://github.com/taisandog/buffalodownload](https://github.com/taisandog/buffalodownload)
