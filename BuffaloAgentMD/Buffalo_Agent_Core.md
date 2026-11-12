# Buffalo Framework AI Agent 核心架构与行为规范指南 (Buffalo_Agent_Core.md)

本文件为 AI 编码助手提供 Buffalo 框架的全景技术上下文、模块依赖拓扑以及全局行为准则。

---

## 1. 框架整体拓扑与依赖层级

在阅读、分析或为 Buffalo 体系编写代码时，必须理解以下依赖关系：

```text
                            Buffalo.Kernel (核心底层基础库)
                                   │
                     ┌─────────────┼─────────────┐
                     ▼             ▼             ▼
            Buffalo.ArgCommon  Buffalo.DB   Buffalo.IOCP (高性能通信)
                     │             │
                     │     ┌───────┼───────────┬────────────┐
                     │     ▼       ▼           ▼            ▼
                     │  Data.*  QueryCache  MongoDB        MQ
                     ▼
                Buffalo.Storage
```

### 依赖与版本特征：
1. **现代主干版本**：位于 `SourceCodeCore/BuffaloCore/`，基于 **.NET 8.0** 与 **C# 12** 构建，这是所有现代业务项目的基础版本。
2. **底层不可循环依赖**：
   - `Buffalo.Kernel` 无任何外部 Buffalo 依赖；
   - `Buffalo.ArgCommon` 依赖 `Buffalo.Kernel` + `Newtonsoft.Json`；
   - `Buffalo.DB` 依赖 `Kernel` 与 `ArgCommon`；
   - `Buffalo.Data.*`（如 `Buffalo.Data.MySQL` 等）只作为方言提供者依赖 `Buffalo.DB`；
   - `Buffalo.Storage` 依赖 `Kernel` 与 `ArgCommon`（统一返回 `APIResault`）；
   - `Buffalo.QueryCache` 依赖 `Kernel` 与 `Buffalo.DB`（实现缓存适配接口）。

---

## 2. AI Agent 必须遵守的四大架构铁律

### 铁律 1：面向接口与工厂抽象，严禁绑定具体 SDK
- **存储**：严禁裸写 `Aliyun.OSS` 或 `QCloud.CosApi`，统一通过 `FSCreater.Create(type, conn)` 获取 `IFileStorage`。
- **缓存**：严禁裸写 `StackExchange.Redis` 或 `Enyim.Caching`，统一通过 `CacheLoader.GetCache(type, conn)` 获取 `ICacheAdaper`。
- **MQ**：严禁裸写 Kafka 或 RabbitMQ 原生客户端，统一通过 `MQUnit.GetMQConnection` / `MQUnit.GetMQListener`。

### 铁律 2：面向对象 BQL 语法树，严禁裸写 SQL
- Buffalo 的核心亮点是 **BQL（Buffalo Query Language）**。
- 条件构建全部使用 `ScopeList` 与强类型表达式（如 `CIWDB.User.Age > 18`）。
- 排序使用 `lstScope.SortList.Add(CIWDB.User.Id, SortType.Desc)`。
- 分页使用 `lstScope.Page = new PageContent { PageSize = 20, CurrentPage = 1 }`。

### 铁律 3：统一通信结果协议，严禁自造返回结构
- 对外接口（Controller、微服务、RPC）统一返回 `APIResault`。
- 业务成功：`ApiCommon.GetSuccess("成功提示", data)`。
- 业务校验失败：`ApiCommon.GetFault("失败原因")`。
- 系统异常：`ApiCommon.GetException(ex)`。
- 会话超时/无权限：`ApiCommon.GetTimeout("请重新登录")`。

### 铁律 4：优先复用 Kernel 工具链，严禁造轮子
- 类型转换必须使用全局扩展 `ValueConvertExtend.ConvertValue<T>` 或 `val.ConvertTo<T>()`。
- 空判断必须使用 `CommonMethods.IsNullOrWhiteSpace` 或 `CommonMethods.IsCollectionNullOrEmpty`。
- 时间戳必须使用 `CommonMethods.ConvertDateTimeInt` / `ConvertIntDateTime`。
- 并发锁必须使用 `Lock`（支持防死锁超时）或 `AsyncTaskLock<T>`（按 Key 异步锁）。

---

## 3. 典型三层业务流转模型

```text
[HTTP POST /api/user/update]
         │
         ▼
[UserController.cs]
  - 接收 Dictionary<string, object> oargs
  - 用 new ArgValues(oargs) 提取入参
  - 校验入参合法性
  - 调用 UserBusiness 业务方法
  - 捕获异常并返回 res.ToJson()
         │
         ▼
[UserBusiness.cs] (继承 BusinessModelBase<UserInfo>)
  - 组装 ScopeList 过滤条件与排它锁 (BQLLockType.LockUpdate)
  - 开启事务 using (DBTransation trans = new DBTransation())
  - 调用 SelectList、Update、Insert 等
  - 记录日志或通知 MQ
  - trans.Commit()
  - 返回 ApiCommon.GetSuccess("修改成功")
         │
         ▼
[CIWDB.UserInfo] (自动生成的 BQL 句柄)
  - 将 BQL 语法树交由 Data.* 方言驱动（如 Buffalo.Data.MySQL）
  - 生成当前数据库专属的高性能 SQL 并通过底层连接池执行
```

---

## 4. 调试与错误诊断指南

当遇到以下现象时，AI 应指导用户按规范排查：
1. **报类型转换异常或空引用异常**：检查是否使用了 `Convert.ToInt32` 或 `(int)reader["xxx"]`，替换为 `reader["xxx"].ConvertTo<int>()`。
2. **分页不生效或分页总数不对**：检查是否在查询后又单独写了 `SelectCount`；正确做法是直接读取 `lstScope.Page.TotalRecord`。
3. **高并发下发生超卖或重复处理**：检查查询关键记录时是否遗漏了 `lstScope.ForUpdate = BQLLockType.LockUpdate`。
4. **编译提示找不到 ValueConvertExtend 命名空间**：该类定义在全局命名空间中，无需写 `using ...`，直接在任何地方调用即可。
