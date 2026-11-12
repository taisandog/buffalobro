# Buffalo BQL ORM 引擎 AI Agent 专用规则 (Buffalo_Agent_DB_BQL.md)

本文件是针对 `Buffalo.DB` 与 BQL（Buffalo Query Language）的专属 AI 编码规则。

---

## 1. 负向红线（Negative Constraints）

- ❌ **严禁手写原生 SQL**：严禁出现 `SELECT * FROM ...`、`INSERT INTO ...` 或字符串拼接。
- ❌ **严禁使用 EF Core / Dapper**：禁止引入 `Microsoft.EntityFrameworkCore`、`Dapper`、`DbContext`。
- ❌ **严禁手写 SqlConnection/MySqlConnection**：数据库连接池与会话由 Buffalo.DB 底层全权管理。
- ❌ **严禁在 Controller 中直接操作数据库**：所有数据库访问必须封装在继承自 `BusinessModelBase<T>` 的业务类中。

---

## 2. 必用模式与语法对照字典

### 2.1 BQL 条件与逻辑运算

| 你想表达的 SQL 条件 | 必须使用的 BQL 写法 |
|---|---|
| `WHERE Status = 1` | `lstScope.Add(CIWDB.User.Status == 1);` |
| `WHERE Status <> 0` | `lstScope.Add(CIWDB.User.Status != 0);` |
| `WHERE Age > 18` | `lstScope.Add(CIWDB.User.Age > 18);` |
| `WHERE Name LIKE '%张%'` | `lstScope.Add(CIWDB.User.Name.Like("%张%"));` |
| `WHERE Id IN (1, 2, 3)` | `lstScope.Add(CIWDB.User.Id.In(new object[] { 1, 2, 3 }));` |
| `WHERE Phone IS NULL` | `lstScope.Add(CIWDB.User.Phone.IsNull());` |
| `WHERE Phone IS NOT NULL` | `lstScope.Add(CIWDB.User.Phone.IsNotNull());` |
| `WHERE A AND B` | `lstScope.Add((CIWDB.User.A == 1) & (CIWDB.User.B == 2));` 或分别 `lstScope.Add(...)` |
| `WHERE A OR B` | `lstScope.Add((CIWDB.User.A == 1) \| (CIWDB.User.B == 2));` |

---

### 2.2 排序与分页

```csharp
ScopeList lstScope = new ScopeList();

// 1. 排序 (支持多列排序，SortType.Asc 或 SortType.Desc)
lstScope.SortList.Add(CIWDB.User.CreateTime, SortType.Desc);
lstScope.SortList.Add(CIWDB.User.Id, SortType.Asc);

// 2. 分页配置 (PageSize: 每页记录数, CurrentPage: 当前页码从 1 开始)
lstScope.Page = new PageContent { PageSize = pageSize, CurrentPage = pageIndex };

// 3. 执行查询
List<UserInfo> list = SelectList(lstScope);

// 4. 获取记录总数 (必须从 Page.TotalRecord 读取，严禁二次调用 SelectCount)
long total = lstScope.Page.TotalRecord;
```

---

### 2.3 悲观排它锁（防并发超卖与状态覆盖）

```csharp
// 加排它锁（底层自动生成对应数据库的 SELECT ... FOR UPDATE）
ScopeList lstScope = new ScopeList();
lstScope.Add(CIWDB.Product.Id == productId);
lstScope.ForUpdate = BQLLockType.LockUpdate;

ProductInfo product = GetUnique(lstScope);
```

---

### 2.4 新增、更新与删除操作

```csharp
ProductBusiness bo = new ProductBusiness();

// 1. 新增实体并回填自增 ID
ProductInfo item = new ProductInfo();
item.Name = "无线耳机";
item.Stock = 100;
bo.Insert(item, fillIdentity: true); // item.Id 会自动回填数据库生成的自增键

// 2. 更新实体 (自动脏属性跟踪，仅更新变动的字段)
item.Stock -= 1;
bo.Update(item);

// 3. 批量更新指定字段 (无需先把数据查出来)
ScopeList scope = new ScopeList();
scope.Add(CIWDB.Product.Status == 0);

ValueSetList values = new ValueSetList();
values.Add(CIWDB.Product.Status, 1);
bo.Update(scope, values);

// 4. 按主键或实体删除
bo.DeleteById(item.Id);
// 或批量按条件删除
bo.Delete(scope);
```

---

### 2.5 事务管理 (DBTransation / DBTransactionAsync)

```csharp
// 同步事务
using (DBTransation trans = new DBTransation())
{
    try
    {
        userBo.Update(user);
        orderBo.Insert(order);

        trans.Commit(); // 必须显式提交
    }
    catch
    {
        trans.Rollback();
        throw;
    }
}

// 异步事务
await using (DBTransactionAsync trans = new DBTransactionAsync())
{
    try
    {
        await userBo.UpdateAsync(user);
        await orderBo.InsertAsync(order);

        await trans.CommitAsync();
    }
    catch
    {
        await trans.RollbackAsync();
        throw;
    }
}
```
