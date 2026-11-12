# 业务项目 AI 开发规范与 BuffaloCore 框架规则 (AGENTS.md)

本项目基于自主研发的高性能底层框架 **BuffaloCore** 以及 Visual Studio 代码生成插件 **Buffalo.DBToolsPackage2026** 构建的三层架构体系。

**所有 AI 编码助手（Cursor、Antigravity、Claude Code、GitHub Copilot、Windsurf 等）在生成、修改业务代码时，必须严格遵守本文件声明的规范与红线约束，严禁退回 .NET 官方常规写法。**

---

## 1. 架构定位与分层职责规范

```text
┌────────────────────────────────────────────────────────┐
│     表现层 (API 控制器) : [项目].Controller             │
│     继承 ControllerBase，统一入参与统一 APIResault 返回  │
└──────────────────────────┬─────────────────────────────┘
                           │ 调用业务方法 (禁止跨层直连数据库)
┌──────────────────────────▼─────────────────────────────┐
│     业务逻辑层 (BO) : [项目].Business                  │
│     必须继承 BusinessModelBase<T>，承载所有 CRUD 与事务  │
└──────────────────────────┬─────────────────────────────┘
                           │ 组装 BQL 表达式树与 ScopeList
┌──────────────────────────▼─────────────────────────────┐
│     数据访问层 (DAL) : [项目].DataAccess               │
│     继承 BQLDataAccessBase<T>，由 DataAccessLoader 管理 │
└──────────────────────────┬─────────────────────────────┘
                           │
┌──────────────────────────▼─────────────────────────────┐
│     实体与 BQL 查询句柄 : [项目].BQLEntity              │
│     由代码生成插件自动生成：BQLDataBaseHandle 与表句柄     │
└────────────────────────────────────────────────────────┘
```

- **实体与 BQL 查询层（`[项目].BQLEntity`）**：由代码生成插件自动生成与维护。
  - 数据库统一句柄（如 `CIWDB`）继承 `BQLDataBaseHandle`，静态暴露各表操作句柄（如 `CIWDB.CIWAccount`）。
  - 实体类继承自 `Buffalo.DB.EntityInfos.EntityBase`，具备自动脏属性跟踪能力。
- **数据访问层（`[项目].DataAccess`）**：继承自 `BQLDataAccessBase<T>`，由 `DataAccessLoader` 反射或工厂统一加载。
- **业务逻辑层（`[项目].Business`）**：业务类（BO）**必须继承 `BusinessModelBase<T>`**。
  - **所有数据库增删改查必须在 Business 层进行**，Controller 严禁跨层直接操作数据库。
- **表现层（`[项目].Controller`）**：继承 `ControllerBase`。
  - 所有对外接口统一返回 `APIResault.ToJson()` 或 `res.ToMessJson()`。

---

## 2. 核心红线（禁止事项 vs 必须使用的规范）

| 场景 | 严禁行为（禁止出现） | 必须使用的规范（强制遵守） |
|---|---|---|
| **SQL 查询** | 手写原生 SQL、拼接 SQL 字符串、`StringBuilder.Append("SELECT...")` | 使用 BQL 语法树，如 `CIWDB.表名.列名 == 变量` |
| **ORM 选型** | 引入或使用 EF Core、Dapper、`DbContext`、`new SqlConnection` | 继承 `BusinessModelBase<T>` 并调用 `SelectList`、`GetUnique`、`Insert`、`Update`、`Delete` |
| **并发防超卖** | 查出来再在内存中判断，或使用原生 `SELECT ... FOR UPDATE` 字符串 | 使用 `lstScope.ForUpdate = BQLLockType.LockUpdate` |
| **API 返回格式** | 自造 `{ code, msg, data }` 匿名对象或新建 Result 类 | 使用 `Buffalo.ArgCommon.ApiCommon.GetSuccess / GetFault / GetException / GetTimeout` |
| **请求参数解析** | 手写 `Dictionary<string, object>` 且直接强转类型 | 使用 `new ArgValues(dic)` 或 `ApiCommon.GetArgs(json)`，通过 `args.GetDataValue<T>("key")` 安全提取 |
| **类型转换** | 裸类型转换 `Convert.ChangeType`、`Convert.ToInt32`、`(int)obj` | 使用全局扩展 `ValueConvertExtend.ConvertValue<T>` 或 `val.ConvertTo<T>()`（无命名空间，直接调） |
| **JSON 序列化** | 引入 `System.Text.Json` 并手动序列化 | 使用全局扩展 `val.ConvertJsonTo<T>()` 或 `JsonValueConvertExtend`（底层基于 Newtonsoft.Json） |
| **连接串解析** | 自己用 `conn.Split(';')` 解析连接字符串 | 使用 `ConnStringFilter.GetConnectInfo(conn)` 解析为不区分大小写的键值字典 |
| **Unix 时间戳** | 自己通过减去 `1970-01-01` 计算时间戳 | 使用 `CommonMethods.ConvertDateTimeInt` / `ConvertIntDateTime` |
| **GUID 转换** | 使用 `Guid.ToString("N")` 转 32 位 Hex | 使用 `CommonMethods.GuidToString` / `StringToGuid`（基于字节流，不可混淆） |
| **缓存操作** | 裸写 `StackExchange.Redis` 或 `ConnectionMultiplexer` | 使用 `CacheLoader.GetCache(null, "redis", conn)` 得到 `ICacheAdaper` |
| **分布式排它锁** | 自己用 Redis `SETNX` 裸写循环加锁 | 使用 `cache.GetCacheLockAsync(key, null)` 并执行 `await cacheLock.LockAsync(...)` |
| **对象存储** | 裸写 `Aliyun.OSS`、`QCloud.CosApi`、`AWS.S3` 等官方 SDK | 使用 `FSCreater.Create("OSS", conn)` 返回 `IFileStorage`，无缝支持多云切换 |
| **消息队列** | 裸写 Kafka / RabbitMQ 原生客户端 | 使用 `MQUnit.GetMQConnection` / `MQUnit.GetMQListener` |
| **历史公开命名** | 尝试“纠正”类名拼写（如把 `APIResault` 改成 `ApiResult`） | **保持原样**：`APIResault`、`ResaultType`、`TreadPoolManager` 为既有公开 API，改名将破坏兼容 |

---

## 3. 标准业务代码编写范例（Golden Snippets）

### 3.1 业务层 (Business) 查询、分页与防并发排它锁
```csharp
using System.Collections.Generic;
using Buffalo.DB.QueryConditions;
using Buffalo.ArgCommon;
using Buffalo.Kernel;

namespace MyProject.Business
{
    public class AccountBusiness : BusinessModelBase<CIWAccount>
    {
        /// <summary>
        /// 分页搜索用户列表
        /// </summary>
        public List<CIWAccount> QueryUsers(string keyword, int pageIndex, int pageSize, out long total)
        {
            ScopeList lstScope = new ScopeList();
            
            // 1. 动态条件拼接 (支持 & 和 |)
            if (!CommonMethods.IsNullOrWhiteSpace(keyword))
            {
                lstScope.Add(CIWDB.CIWAccount.Name.Like("%" + keyword + "%") | 
                             CIWDB.CIWAccount.UserCode == keyword);
            }
            lstScope.Add(CIWDB.CIWAccount.Status == 1);
            
            // 2. 字段排序
            lstScope.SortList.Add(CIWDB.CIWAccount.CreateTime, SortType.Desc);
            
            // 3. 分页设置
            lstScope.Page = new PageContent { CurrentPage = pageIndex, PageSize = pageSize };

            // 4. 执行查询 (总记录数自动填充到 lstScope.Page.TotalRecord)
            List<CIWAccount> list = SelectList(lstScope);
            total = lstScope.Page.TotalRecord;
            return list;
        }

        /// <summary>
        /// 获取用户并加悲观排它锁 (生成 SELECT ... FOR UPDATE，防并发超卖/并发冲突)
        /// </summary>
        public CIWAccount GetUserForUpdate(long userId)
        {
            ScopeList lstScope = new ScopeList();
            lstScope.Add(CIWDB.CIWAccount.Id == userId);
            lstScope.ForUpdate = BQLLockType.LockUpdate;

            return GetUnique(lstScope);
        }
    }
}
```

### 3.2 业务层 (Business) 增删改与事务管理
```csharp
using Buffalo.DB.DataBaseAdapter;

public void CreateOrderWithTransaction(CIWOrder order, long userId)
{
    // 同步事务
    using (DBTransation trans = new DBTransation())
    {
        try
        {
            AccountBusiness accountBo = new AccountBusiness();
            CIWAccount user = accountBo.GetUserForUpdate(userId);
            if (user == null || user.Balance < order.Amount)
            {
                throw new Exception("余额不足");
            }

            // 1. 扣减余额并更新 (自动脏属性跟踪，只更新变动字段)
            user.Balance -= order.Amount;
            accountBo.Update(user);

            // 2. 插入订单并自动回填自增 ID (fillIdentity: true)
            Insert(order, fillIdentity: true);

            // 3. 提交事务
            trans.Commit();
        }
        catch
        {
            trans.Rollback();
            throw;
        }
    }
}
```

### 3.3 控制器层 (Controller) 标准编写规范
```csharp
using Microsoft.AspNetCore.Mvc;
using Buffalo.ArgCommon;
using System.Collections.Generic;
using System;

namespace MyProject.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AccountController : ControllerBase
    {
        [HttpPost("login")]
        public string Login([FromBody] Dictionary<string, object> oargs)
        {
            if (oargs == null)
            {
                return ApiCommon.GetFault("请求参数不能为空").ToJson();
            }

            try
            {
                // 1. 解析入参
                ArgValues args = new ArgValues(oargs);
                string userCode = args.GetDataValue<string>("userCode");
                string password = args.GetDataValue<string>("password");

                if (string.IsNullOrWhiteSpace(userCode) || string.IsNullOrWhiteSpace(password))
                {
                    return ApiCommon.GetFault("账号或密码不能为空").ToJson();
                }

                // 2. 业务处理
                AccountBusiness bo = new AccountBusiness();
                APIResault res = bo.DoLogin(userCode, password);
                
                // 3. 统一返回 JSON 字符串
                return res.ToJson();
            }
            catch (Exception ex)
            {
                return ApiCommon.GetException(ex).ToJson();
            }
        }
    }
}
```

---

## 4. 与代码生成插件 (Buffalo.DBToolsPackage2026) 的配合约定

1. **实体类与 BQL 句柄是自动生成的**：
   - 所有的实体定义文件位于 `[项目].BQLEntity`，不要手写建表 SQL 或在实体中私自增加未映射的数据库属性。
   - 实体类采用分部类（`partial class`），如需增加计算属性或非持久化辅助方法，请在同名的独立 `.cs` 文件中添加分部类扩展，严禁直接修改自动生成的实体文件。
2. **数据访问层（DataAccess）**：
   - 默认通过 `DataAccessLoader` 反射加载，业务层直接继承 `BusinessModelBase<T>`，不要在 Controller 中直接 `new CIWAccountDataAccess()`。

---

## 5. 组件能力与 API 快速索引字典

如需查阅具体组件的高级用法，请读取对应分册规则：
- **ORM 与 BQL 语法**：`Buffalo_Agent_DB_BQL.md`
- **底层工具、快速反射与锁**：`Buffalo_Agent_Kernel.md`
- **统一通信协议与返回值**：`Buffalo_Agent_ArgCommon.md`
- **对象存储（OSS/COS/OBS/本地）**：`Buffalo_Agent_Storage.md`
- **多级缓存与分布式锁**：`Buffalo_Agent_Cache.md`
- **分布式消息队列（Kafka/RabbitMQ）**：`Buffalo_Agent_MQ.md`
- **代码生成插件配合约定**：`Buffalo_Agent_DBTools.md`
- **提问模版卡**：`Buffalo_Agent_Prompt_Templates.md`
