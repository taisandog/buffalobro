# Buffalo Framework 常用场景 AI 提问 Prompt 模版库 (Buffalo_Agent_Prompt_Templates.md)

在日常使用 Cursor、Antigravity、Claude Code、GitHub Copilot 时，开发者可直接复制以下模版并填入具体的实体与业务名称，确保 AI 100% 输出符合 Buffalo 规范的高质量代码。

---

## 模版 1：编写标准业务查询与分页方法 (Business)

```markdown
请遵守 AGENTS.md 规范，在 `{{实体名}}Business` 类中编写一个根据多条件分页查询的方法：
- 方法名：`Query{{实体名}}List`
- 入参：
  - `string keyword`（若非空，对 `{{表名}}.Name` 进行 Like 模糊查询，或对 `{{表名}}.Code` 精确匹配）
  - `int status`（若大于等于 0，则要求 `{{表名}}.Status == status`）
  - `int pageIndex`, `int pageSize`
  - `out long total`
- 规则：
  - 必须使用 `ScopeList` 组装条件，严禁写任何原生 SQL。
  - 按 `{{表名}}.CreateTime` 倒序排列。
  - 设置 `lstScope.Page = new PageContent { CurrentPage = pageIndex, PageSize = pageSize };`。
  - 执行 `SelectList(lstScope)`，并将 `lstScope.Page.TotalRecord` 赋给 `total` 输出。
```

---

## 模版 2：编写 API 控制器接口 (Controller)

```markdown
请遵守 Buffalo_Agent_ArgCommon.md 规范，在 `{{模块名}}Controller` 中编写一个 HTTP POST 接口：
- 路由：`api/{{模块名}}/{{动作名}}`
- 入参形式：`[FromBody] Dictionary<string, object> oargs`
- 逻辑要求：
  - 若 `oargs == null`，返回 `ApiCommon.GetFault("参数不能为空").ToJson()`。
  - 使用 `ArgValues args = new ArgValues(oargs);` 提取入参：
    - `string account = args.GetDataValue<string>("account");`
    - `string password = args.GetDataValue<string>("password");`
  - 检查必填参数，若空则返回 `ApiCommon.GetFault("账号或密码不能为空").ToJson()`。
  - 调用 `{{实体名}}Business` 的相关方法执行业务，返回 `APIResault`。
  - 整个方法用 try-catch 包裹，发生异常时返回 `ApiCommon.GetException(ex).ToJson()`。
```

---

## 模版 3：编写高并发防超卖/防重复处理逻辑 (排它锁 LockUpdate)

```markdown
请遵守 Buffalo_Agent_DB_BQL.md 规范，在 `OrderBusiness` 中实现扣减库存逻辑：
- 要求加悲观排它锁防止高并发超卖。
- 逻辑：
  1. 组装 `ScopeList`，条件为 `Product.Id == productId`，并配置 `lstScope.ForUpdate = BQLLockType.LockUpdate;`。
  2. 调用 `GetUnique(lstScope)` 读取产品信息。
  3. 判断库存是否充足，若不足返回 `ApiCommon.GetFault("库存不足");`。
  4. 扣减库存后调用 `productBo.Update(product)` 保存。
  5. 在 `using (DBTransation trans = new DBTransation())` 事务中完成订单生成与库存扣减，提交事务。
```

---

## 模版 4：使用分布式锁保护关键业务 (QueryCacheLockAsync)

```markdown
请遵守 Buffalo_Agent_Cache.md 规范，编写一个防止重复提交的业务方法：
- 业务标识：订单号 `orderId`
- 锁键名：`$"lock:order:process:{orderId}"`
- 逻辑：
  1. 通过 `cache.GetCacheLockAsync(lockKey, null)` 获取异步锁句柄。
  2. 尝试获取锁，设置 5 秒等待超时。
  3. 若超时未拿到锁，返回 `ApiCommon.GetFault("当前订单正在处理中，请勿重复操作");`。
  4. 拿锁成功后进入 try-finally，在 finally 块中调用 `await cacheLock.UnLockAsync();` 释放锁。
```

---

## 模版 5：统一对象存储文件上传 (Buffalo.Storage)

```markdown
请遵守 Buffalo_Agent_Storage.md 规范，编写一个文件上传方法：
- 接收参数：`string fileName, Stream fileStream, long fileSize`。
- 使用 `FSCreater.Create("OSS", connString)` 获取 `IFileStorage` 实例。
- 调用 `await storage.SaveFileAsync($"/uploads/{fileName}", fileStream, fileSize)` 保存文件。
- 判断 `res.IsSuccess`，成功时返回带 `storage.InternetUrl` 拼接的完整访问链接，失败时透传错误信息。
```
