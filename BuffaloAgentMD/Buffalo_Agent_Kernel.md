# Buffalo.Kernel 底层工具 AI Agent 专用规则 (Buffalo_Agent_Kernel.md)

本文件是针对 `Buffalo.Kernel` 底层基础工具库的专属 AI 编码规则。

---

## 1. 负向红线（Negative Constraints）

- ❌ **严禁裸写 `Convert.ToInt32(obj)` 或 `(int)obj`**：极易产生空引用异常，必须使用 `ValueConvertExtend`。
- ❌ **严禁自行计算 Unix 时间戳**：禁止写 `(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds`。
- ❌ **严禁自行用 `Split(';')` 解析连接字符串**：必须使用 `ConnStringFilter.GetConnectInfo(conn)`。
- ❌ **严禁使用 `Guid.ToString("N")`**：与 Buffalo 内部字节序不匹配，必须使用 `CommonMethods.GuidToString`。
- ❌ **严禁在热路径循环中直接使用反射**（如 `PropertyInfo.GetValue`）：必须使用 `FastValueGetSet`。

---

## 2. 必用 API 速查表

| 你想实现的功能 | 必须调用的 Buffalo.Kernel 方法 |
|---|---|
| **通用安全类型转换** | `ValueConvertExtend.ConvertValue<T>(val, defaultVal)` 或 `val.ConvertTo<T>()` |
| **DataRow 读值** | `row.GetRowValue<T>("ColumnName", defaultVal)` |
| **字典读值** | `dic.GetDicValue("key", defaultVal)` 或 `ht.GetMapValue<T>("key")` |
| **空判断** | `CommonMethods.IsNullOrWhiteSpace(str)` / `CommonMethods.IsCollectionNullOrEmpty(list)` |
| **Unix 时间戳** | `CommonMethods.ConvertDateTimeInt(dt)` / `CommonMethods.ConvertIntDateTime(timestamp)` |
| **GUID 转 Hex** | `CommonMethods.GuidToString(guid)` / `CommonMethods.StringToGuid(hexStr)` |
| **字节转 Hex** | `CommonMethods.BytesToHexString(bytes)` / `CommonMethods.HexStringToBytes(hexStr)` |
| **流读取与拷贝** | `CommonMethods.LoadStreamData(stream)` / `CommonMethods.CopyStreamData(src, dst)` |
| **MD5 / SHA1** | `PasswordHash.ToMD5String(str)` / `PasswordHash.ToSHA1String(str)` |
| **连接串解析** | `ConnStringFilter.GetConnectInfo(connString)` |
| **同步防死锁锁** | `using (new Lock(syncRoot))`（支持自动超时） |
| **按 Key 异步锁** | `using (AsyncTaskLock<string> lck = new AsyncTaskLock<string>(key))` |
| **高性能无参构造** | `FastValueGetSet.CreateObject(type)` |
| **高性能属性读写** | `FastValueGetSet.GetValue(obj, prop)` / `FastValueGetSet.SetValue(obj, prop, val)` |

---

## 3. 标准代码示例

### 3.1 安全类型转换与字典读取
```csharp
// ValueConvertExtend 在全局命名空间，无需 using
object raw = null;
int age = raw.ConvertTo<int>(18); // 返回默认值 18，绝不抛异常

Dictionary<string, string> config = ConnStringFilter.GetConnectInfo("server=127.0.0.1;port=3306;pwd=secret;");
string host = config.GetDicValue("server", "localhost");
int port = config.GetDicValue("port", "3306").ConvertTo<int>(3306);
```

### 3.2 进程内并发控制与异步锁
```csharp
using Buffalo.Kernel;

// 1. 同步锁 (默认 15 秒超时抛 TimeoutException，避免永久死锁)
private static readonly object _syncRoot = new object();
public void ProcessCritical()
{
    using (new Lock(_syncRoot))
    {
        // 临界区业务
    }
}

// 2. 基于用户 ID 的细粒度异步锁 (不同用户并发不阻塞，同用户串行执行)
public async Task ProcessUserOrderAsync(string userId)
{
    using (AsyncTaskLock<string> lck = new AsyncTaskLock<string>(userId))
    {
        // 临界区业务
        await Task.Delay(100);
    }
}
```
