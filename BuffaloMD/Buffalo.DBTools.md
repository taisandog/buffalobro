# Buffalo.DBTools 代码生成与实体设计器插件指南

`Buffalo.DBToolsPackage2026`（简称 **DBTools**）是 Buffalo 框架专为 Visual Studio 2022+ 开发的可视化代码生成与数据库管理扩展插件（基于 VSIX 架构）。
它与 Visual Studio 的类设计器（Class Designer，`.cd` 文件）深度集成，实现了**“类图设计 ⇋ 数据库表结构 ⇋ 规范三层代码 & BQL 查询句柄”**的双向自动化映射与生成。

---

## 1. 核心定位与架构流转

在 Buffalo 框架的三层架构中，代码生成插件承担了底层繁杂模板代码的自动生产，彻底解放开发者与 AI，避免手写容易出错的字段映射与 SQL 逻辑：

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

---

## 2. 插件安装与环境准备

1. **源码位置**：位于 [`SourceCode/Buffalo.DBToolsPackage2026/`](../SourceCode/Buffalo.DBToolsPackage2026/)。
2. **支持环境**：Visual Studio 2022 (v17.0+) 专业版/企业版（需勾选 Visual Studio 扩展开发工作负载）。
3. **安装方式**：
   - 编译 `DBTools.csproj`，生成 `.vsix` 安装包；
   - 双击生成的 `Buffalo.DBToolsPackage2026.vsix` 完成安装；
   - 重启 Visual Studio，右键类图即可在右键菜单中看到 **“Buffalo助手”**。

---

## 3. 核心功能菜单详解

在 Visual Studio 中打开任意类图（`.cd`）设计视图，右键菜单中包含以下核心操作：

### 3.1 画布空白处右键菜单

| 菜单项 | 功能说明 | 典型使用场景 |
|---|---|---|
| **表到实体 (0x1030)** | 弹出数据库连接与表选择窗口，从数据库反向生成实体类 | 已有遗留数据库，需快速导入 Buffalo 实体库 |
| **显示/隐藏注释 (0x1040)** | 批量在类图上显示或隐藏字段与类别的 XML 注释说明 | 便于团队审查数据字典与字段含义 |
| **生成数据库 (0x1050)** | 读取当前类图中所有类的定义，在目标数据库建表或增量建表 | 全新项目“先画类图、再建数据库”的模型驱动开发 |
| **生成数据层 (0x1060)** | 为类图中所有实体一键生成 `IDataAccess` 与 `BQLDataAccess` 代码 | 快速完成底层数据访问层的批量脚手架生成 |
| **设置参数 (0x1070)** | 配置当前解决方案的数据库类型、连接串与生成路径 | 初次建立项目或切换数据库连接环境 |

### 3.2 选中具体类图形右键菜单

| 菜单项 | 功能说明 | 典型使用场景 |
|---|---|---|
| **配置实体 (0x2030)** | 弹出实体详细配置面板（配置主键、自增、表名映射、索引、导航关系） | 为类指定映射的物理表名、字段长度与自增特性 |
| **实体到表 (0x2040)** | 将选中的单个或多个实体直接同步到数据库建表 | 单个业务实体新增或结构重大调整 |
| **更新实体 (0x2050)** | 从物理数据库中提取最新字段并更新到选中的实体类中 | 数据库中新增或修改了字段，增量同步到 C# 实体 |
| **删除实体 (0x2060)** | 安全删除实体及其关联的数据访问层与业务层类 | 清理废弃的废用业务模型 |

---

## 4. 插件生成的代码结构与约定

使用 DBTools 插件生成后，项目将拥有以下规范目录与文件：

### 4.1 实体层：`[项目].Entity` 或当前项目
实体类均继承自 `Buffalo.DB.EntityInfos.EntityBase`，采用 `partial class` 分部类设计：
```csharp
// 自动跟踪脏属性，支持属性变化监听
public partial class CIWAccount : EntityBase
{
    // 实体属性与字段映射由插件自动注入
}
```

### 4.2 BQL 句柄层：`[项目].BQLEntity`
插件会自动生成以数据库名称命名的总句柄（如 `CIWDB`），以及各表对应的查询句柄：
```csharp
// 1. 数据库总操作句柄
public class CIWDB : BQLDataBaseHandle
{
    // 各表单例句柄
    public static readonly CIWAccountHandle CIWAccount = new CIWAccountHandle();
}

// 2. 表操作句柄
public class CIWAccountHandle : BQLEntityTableHandle
{
    // 强类型列句柄
    public readonly BQLParamHandle Id;
    public readonly BQLParamHandle UserCode;
    public readonly BQLParamHandle Name;
    public readonly BQLParamHandle Status;
    ...
}
```
> **开发者在业务层直接调用 `CIWDB.CIWAccount.Status == 1`，彻底告别字符串硬编码与手写 SQL。**

### 4.3 数据访问层：`[项目].DataAccess`
- `IDataAccess/I[Entity]DataAccess.cs`：数据访问接口
- `Bql/[Entity]DataAccess.cs`：继承自 `BQLDataAccessBase<T>`，由工厂通过反射加载
- `[DBName].config.xml`：注册实体与具体 DataAccess 实现类的映射配置

### 4.4 业务逻辑层：`[项目].Business`
- `[Entity]Business.cs`：继承自 `BusinessModelBase<T>`，直接调用预置的 `SelectList`、`Insert`、`Update`、`Delete` 等。

---

## 5. 常见问题与注意事项

1. **多数据库方言支持**：DBTools 原生支持 SQL Server 2000~2019+、MySQL、Oracle、PostgreSQL、SQLite、DB2 等数据库元数据探测与逆向生成。
2. **保护手写逻辑**：实体类与 DataAccess 均采用分部类（`partial`）或虚方法设计，自定义业务逻辑应写在独立的扩展代码文件中，重新执行插件生成时不会覆盖手写代码。
3. **AI 协作注意**：AI 编码助手在生成业务逻辑时，必须直接复用插件生成的 `[DBName].[EntityName]` 句柄与 `BusinessModelBase<T>`，严禁手写实体映射或新建独立的数据库上下文。
