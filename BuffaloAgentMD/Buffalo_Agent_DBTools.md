# Buffalo.DBTools 插件与代码生成 AI Agent 配合约定 (Buffalo_Agent_DBTools.md)

本文件规范了 AI 编码助手在面对使用了 Visual Studio 代码生成插件（`Buffalo.DBToolsPackage2026`）的业务项目时的配合准则。

---

## 1. 核心铁律：代码生成归插件，业务逻辑归 AI

在 Buffalo 体系中，**数据库表结构、实体类（Entity）、BQL 查询句柄（BQLEntity）以及数据访问层（DataAccess）是由 Visual Studio 插件自动生成的**。

AI 编码助手在协助开发者写代码时，必须遵守以下核心约束：

1. ❌ **严禁手写实体类与表结构映射**：
   - 实体类统一继承自 `Buffalo.DB.EntityInfos.EntityBase`，其内部包含了脏属性跟踪、主键声明、字段映射等复杂 IL 属性。
   - AI 切勿手动编写带有字段映射特性的实体类，实体必须由开发人员在 VS 中使用 DBTools 插件生成。
2. ❌ **严禁手写 BQL 静态查询句柄**：
   - 类似 `CIWDB.CIWAccount.Id` 这样的强类型操作句柄是由插件在 `[项目].BQLEntity` 下生成的。
   - AI 应当假设这些句柄已经存在，并直接调用它们组装 BQL；如果句柄尚未生成，应提醒用户在 Visual Studio 中通过类图右键“生成数据层/BQL 实体”。
3. ❌ **严禁覆盖自动生成的文件**：
   - 自动生成的实体类声明为 `public partial class CIWAccount : EntityBase`。
   - 如果业务需要为实体增加非持久化辅助方法或只读计算属性，AI **必须在独立的 `.cs` 文件中使用 `partial class` 扩展**，严禁直接在自动生成的源文件里追加代码。
4. ❌ **严禁手写 SQL DDL（建表语句）来让代码适配**：
   - 所有的表变更走“类图 ⇋ 数据库”双向同步流程。

---

## 2. 插件生成的项目目录结构认知

当 AI 审查或探索项目时，应明确各目录的权属：

```text
MyProject.sln
├── MyProject.Entity/ 或 [主工程]/
│   ├── User.cs                 # 【插件维护】实体定义（partial class，自动脏属性跟踪）
│   └── User.Extend.cs          # 【AI / 人类编写】业务计算属性与辅助方法扩展
├── MyProject.BQLEntity/
│   ├── MyProjectDB.cs          # 【插件维护】BQL 数据库总句柄 (继承 BQLDataBaseHandle)
│   └── User.cs                 # 【插件维护】User 表 BQL 查询句柄 (继承 BQLEntityTableHandle)
├── MyProject.DataAccess/
│   ├── IDataAccess/            # 【插件维护】数据访问接口
│   ├── Bql/                    # 【插件维护】BqlDataAccess 实现类
│   └── MyProjectDB.config.xml  # 【插件维护】实体与 DataAccess 实现的映射配置
└── MyProject.Business/
    └── UserBusiness.cs         # 【AI / 人类核心编写区域】业务逻辑类 (继承 BusinessModelBase<T>)
```

---

## 3. AI 的主要工作界面：Business 业务层与 Controller 控制器层

AI 的核心价值在于编写 **业务逻辑（Business）** 与 **表现层接口（Controller）**：

1. **在 Business 层**：
   - 继承 `BusinessModelBase<T>`；
   - 利用现成的 `MyProjectDB.表名.列名` 组装 `ScopeList`；
   - 编写多条件复合查询、分页计算、加锁逻辑、事务控制与复杂校验；
   - 调用 `SelectList(lstScope)`、`GetUnique(lstScope)`、`Insert`、`Update`。
2. **在 Controller 层**：
   - 接收 `Dictionary<string, object>`；
   - 用 `ArgValues` 解析入参；
   - 调用 Business 方法；
   - 用 `ApiCommon.GetSuccess` / `GetFault` / `GetException` 返回 `res.ToJson()`。

只要 AI 守住这一边界，整个项目的代码将极致整洁、规范且完全符合企业级架构要求！
