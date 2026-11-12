# BuffaloCore 技术文档分册指南 (BuffaloMD)

本目录（`BuffaloMD/`）是 Buffalo 基础框架及配套生态的**开发者核心技术参考文档库**。涵盖了底层基础设施、自研 ORM 引擎、代码生成插件、统一通信协议以及多云/多后端适配组件的详细接口定义、设计原理与标准范例。

---

## 📚 文档分册导航与索引

### 1. 核心底层与通用工具链

| 文档分册 | 对应组件 / 源码位置 | 核心能力与关键类 |
|---|---|---|
| [**Buffalo.Kernel.md**](Buffalo.Kernel.md) | `Buffalo.Kernel` | 极致性能底层基石：安全类型转换（`ValueConvertExtend` 无命名空间）、快速反射（IL 发射）、并发上下文锁（`Lock` / `AsyncTaskLock<T>`）、MD5/AES 加密、连接串解析（`ConnStringFilter`）、线程池与常用工具（`CommonMethods`） |
| [**Buffalo.ArgCommon.md**](Buffalo.ArgCommon.md) | `Buffalo.ArgCommon` | 统一通信与结果协议：API 统一返回载体 `APIResault`（`state/message/data`）、状态枚举 `ResaultType`、工厂类 `ApiCommon`、JSON 请求参数解析 `ArgValues`、`JsonValueConvertExtend` 全局转换扩展 |

---

### 2. ORM、BQL 语法与代码生成工具

| 文档分册 | 对应组件 / 源码位置 | 核心能力与关键类 |
|---|---|---|
| [**Buffalo.DB.md**](Buffalo.DB.md) | `Buffalo.DB` | 自研强类型 ORM 核心：BQL（Buffalo Query Language）面向对象查询、实体基类 `EntityBase` 脏属性自动跟踪、业务基类 `BusinessModelBase<T>`、多条件与分页容器 `ScopeList`、悲观排它锁 `BQLLockType.LockUpdate`、同步/异步分布式事务 |
| [**Buffalo.DBTools.md**](Buffalo.DBTools.md) | `Buffalo.DBToolsPackage2026` | Visual Studio 2022+ 可视化代码生成插件：与 VS 类设计器（`.cd`）无缝集成，支持“表到实体”、“实体到表”、一键生成 `BQLEntity` 强类型句柄、生成三层 `IDataAccess` 与 `BQLDataAccess` 数据访问层 |

---

### 3. 多数据库方言适配驱动（Database Adapters）

Buffalo 采用统一抽象驱动层设计，业务层面向 BQL 编程，具体 SQL 方言与分页由适配器动态注入：

| 文档分册 | 对应组件 | 支持数据库与方言特性 |
|---|---|---|
| [**Buffalo.Data.MySQL.md**](Buffalo.Data.MySQL.md) | `Buffalo.Data.MySQL` | MySQL / MariaDB 原生 `LIMIT` 分页、`utf8mb4` 全字符集、`LAST_INSERT_ID()` 自增回填 |
| [**Buffalo.Data.Oracle.md**](Buffalo.Data.Oracle.md) | `Buffalo.Data.Oracle` | Oracle 10g/11g/12c+ 兼容、`ROWNUM` 分页、序列管理器 `SequenceManager`、冒号命名参数 |
| [**Buffalo.Data.PostgreSQL.md**](Buffalo.Data.PostgreSQL.md) | `Buffalo.Data.PostgreSQL` | PostgreSQL 原生 `LIMIT OFFSET` 分页、自增序列、模式（Schema）探测 |
| [**Buffalo.Data.SQLite.md**](Buffalo.Data.SQLite.md) | `Buffalo.Data.SQLite` | SQLite 嵌入式单文件数据库、WAL 日志并发模式、本地轻量存储 |
| [**Buffalo.Data.DB2.md**](Buffalo.Data.DB2.md) | `Buffalo.Data.DB2` | IBM DB2 `ROW_NUMBER() OVER()` 开窗高精度分页、SYSCAT 系统目录元数据探测 |
| *（内置）* | `Buffalo.DB` 内置 | SQL Server 2000 / 2005 / 2008 / 2012 / 2019+ 原生适配器 |

---

### 4. 存储、缓存、消息队列与通信组件

| 文档分册 | 对应组件 / 源码位置 | 核心能力与关键类 |
|---|---|---|
| [**Buffalo.Storage.md**](Buffalo.Storage.md) | `Buffalo.Storage` | 统一多云对象存储抽象：工厂类 `FSCreater`、统一操作接口 `IFileStorage`。一行配置无缝切换阿里云 OSS、腾讯云 COS、华为云 OBS、AWS S3 与本地磁盘 |
| [**Buffalo.QueryCache.md**](Buffalo.QueryCache.md) | `Buffalo.QueryCache` | 多级可插拔缓存：统一适配器 `ICacheAdaper`、工厂类 `CacheLoader`。支持 Redis（StackExchange.Redis）、Memcached、进程内内存，内置分布式排它锁 `QueryCacheLockAsync` |
| [**Buffalo.MQ.md**](Buffalo.MQ.md) | `Buffalo.MQ` | 分布式消息队列总线：统一抽象 `MQUnit`、连接对象 `MQConnection`、监听器 `MQListener`。支持 Apache Kafka、RabbitMQ、Redis 消息队列以及 MQTT 协议 |
| [**Buffalo.MongoDB.md**](Buffalo.MongoDB.md) | `Buffalo.MongoDB` | MongoDB 强类型包装：管理器 `MongoDBManager`、操作核心 `MongoDBOperate`、条件构造器 `ConditionList`、自增主键支持与事务封装 |
| [**Buffalo.IOCP.md**](Buffalo.IOCP.md) | `Buffalo.IOCP` | 高性能异步网络通信：基于 Windows 完成端口（IOCP），高性能并发 Socket 服务端、内置私有二进制防粘包协议 `FastNetAdapter` 与 WebSocket 支持 |

---

## 💡 如何在日常开发中查阅与使用？

1. **查阅具体 API 与用法**：当开发某一特定模块（如编写文件上传接口、缓存防并发、BQL 复杂查询）时，直接打开对应分册（如 `Buffalo.Storage.md`、`Buffalo.QueryCache.md`、`Buffalo.DB.md`）查阅方法签名与典型代码片段。
2. **三层规范落地**：使用 Visual Studio 打开实体类图（`.cd`），利用 `Buffalo.DBTools.md` 介绍的 DBTools 插件一键生成实体、数据层与 BQL 句柄。
3. **团队规范参考**：所有新加入项目的成员或后端工程师，可通过查阅 `Buffalo.Kernel.md` 与 `Buffalo.ArgCommon.md` 快速熟悉框架内置的高效工具类与返回规范，杜绝重复实现已有的基础函数。

> ℹ️ **说明**：如果您正在寻找针对 **AI 辅助编码工具（Cursor / Claude Code / Copilot / Antigravity）** 的自动化规则、负向红线与 Prompt 指令体系，请移步根目录的 [**`BuffaloAgentMD/`**](../BuffaloAgentMD/) 专属目录。
