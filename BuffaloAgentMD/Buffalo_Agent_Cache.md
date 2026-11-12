# Buffalo.QueryCache 缓存与分布式锁 AI Agent 专用规则 (Buffalo_Agent_Cache.md)

本文件是针对 `Buffalo.QueryCache` 统一缓存抽象与分布式锁的专属 AI 编码规则。

---

## 1. 负向红线（Negative Constraints）

- ❌ **严禁裸调 `StackExchange.Redis`**：禁止在业务中 `using StackExchange.Redis;` 或私自维护 `ConnectionMultiplexer`。
- ❌ **严禁裸写 Redis `SETNX` 循环加锁**：必须使用 Buffalo.DB / QueryCache 内置的高可靠分布式锁 `QueryCacheLockAsync`。
- ❌ **严禁强绑定某种缓存介质**：缓存必须通过统一接口 `ICacheAdaper` 操作，确保业务可在 Redis、Memcached 与本地内存之间随时切换。

---

## 2. 缓存工厂初始化

通过 `CacheLoader.GetCache` 获取适配器单例或实例：

```csharp
using Buffalo.QueryCache;
using Buffalo.DB.CacheManager;

// 支持的驱动标识：
// "redis"     -> Redis 缓存
// "memcached" -> Memcached 缓存
// "web"       -> 本地进程内内存缓存

// 连接串示例：
string redisConn = "server=127.0.0.1:6379;pwd=123456;db=1;throw=0;";
ICacheAdaper cache = CacheLoader.GetCache(null, "redis", redisConn);
```

---

## 3. 分布式排它锁标准模式 (防并发处理、防接口重复提交)

关键业务（如秒杀扣库存、处理支付回调、定时任务防重复执行）必须使用分布式锁保护：

```csharp
using Buffalo.DB.CacheManager;
using System;
using System.Threading.Tasks;

public async Task<bool> ProcessPaymentCallbackAsync(string orderId)
{
    string lockKey = $"lock:order:pay:{orderId}";
    
    // 1. 获取分布式异步锁句柄
    QueryCacheLockAsync cacheLock = cache.GetCacheLockAsync(lockKey, null);
    
    // 2. 尝试加锁 (设置 5 秒等待超时，超时未拿到锁则直接返回防重)
    if (await cacheLock.LockAsync(TimeSpan.FromSeconds(5)))
    {
        try
        {
            // 3. 临界区安全业务逻辑
            await DoPayAsync(orderId);
            return true;
        }
        finally
        {
            // 4. 必须在 finally 块中释放锁
            await cacheLock.UnLockAsync();
        }
    }
    else
    {
        // 未获取到锁说明有并发任务正在处理
        return false;
    }
}
```

---

## 4. 常用缓存 CRUD 操作

```csharp
// 1. 写入缓存 (带过期时间)
cache.SetValue<UserInfo>("user:1001", userInfo, TimeSpan.FromMinutes(30));

// 2. 读取缓存
UserInfo user = cache.GetValue<UserInfo>("user:1001");

// 3. 移除缓存
cache.RemoveValue("user:1001");

// 4. Hash 操作
cache.SetHashValue<string>("cart:1001", "item_5001", "2");
string qty = cache.GetHashValue<string>("cart:1001", "item_5001");
```
