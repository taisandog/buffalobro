# Buffalo.ArgCommon 统一通讯协议 AI Agent 专用规则 (Buffalo_Agent_ArgCommon.md)

本文件是针对 `Buffalo.ArgCommon` 统一 API 通信、返回格式与参数解析的专属 AI 编码规则。

---

## 1. 负向红线（Negative Constraints）

- ❌ **严禁自造返回结构**：严禁在 Controller 中返回 `new { code = 200, message = "ok", data = ... }` 或任何自定义的 Response 实体。
- ❌ **严禁裸写 `new APIResault()`**：必须通过静态工厂类 `ApiCommon` 的方法创建。
- ❌ **严禁引入 `System.Text.Json`**：ArgCommon 底层统一基于 `Newtonsoft.Json` 构建，严禁混用序列化库。
- ❌ **严禁手工解析入参 JSON**：Controller 入参统一为 `Dictionary<string, object>`，并用 `new ArgValues(oargs)` 包装提取。

---

## 2. 统一返回格式与状态枚举

所有对外 API 返回的 JSON 格式一律为：
```json
{
  "state": 1,
  "message": "操作成功",
  "data": { ... }
}
```

`state` 映射枚举 `ResaultType`：
- `Success = 1`：业务成功
- `Fault = 2`：业务失败或入参校验未通过
- `Exception = 3`：系统未捕获异常
- `Timeout = 4`：身份验证过期或超时

---

## 3. 必须使用的 API 工厂方法

| 业务场景 | 必须调用的方法 |
|---|---|
| **返回成功** | `ApiCommon.GetSuccess("提示信息", data)` |
| **返回失败/校验不通过** | `ApiCommon.GetFault("具体失败原因", data)` |
| **返回异常** | `ApiCommon.GetException(ex, "可选错误描述")` |
| **返回超时/会话失效** | `ApiCommon.GetTimeout("会话已过期，请重新登录")` |
| **解析 JSON 字符串为参数容器** | `ApiCommon.GetArgs(jsonString)` 返回 `ArgValues` |
| **安全读取参数** | `args.GetDataValue<T>("paramName", defaultValue)` |
| **强类型反序列化** | `res.GetValue<T>()` 或 `jsonStr.ConvertJsonTo<T>()` |

---

## 4. 标准控制器（Controller）代码模板

```csharp
using Microsoft.AspNetCore.Mvc;
using Buffalo.ArgCommon;
using System.Collections.Generic;
using System;

[ApiController]
[Route("api/[controller]")]
public class DemoController : ControllerBase
{
    [HttpPost("submitOrder")]
    public string SubmitOrder([FromBody] Dictionary<string, object> oargs)
    {
        // 1. 入参判空
        if (oargs == null)
        {
            return ApiCommon.GetFault("请求参数不能为空").ToJson();
        }

        try
        {
            // 2. 使用 ArgValues 安全提取类型化参数
            ArgValues args = new ArgValues(oargs);
            long userId = args.GetDataValue<long>("userId", 0);
            decimal amount = args.GetDataValue<decimal>("amount", 0m);

            if (userId <= 0 || amount <= 0m)
            {
                return ApiCommon.GetFault("参数校验失败：userId 或 amount 不合法").ToJson();
            }

            // 3. 调用业务层
            OrderBusiness bo = new OrderBusiness();
            APIResault res = bo.CreateOrder(userId, amount);

            // 4. 返回标准结果 JSON
            return res.ToJson();
        }
        catch (Exception ex)
        {
            // 5. 捕获系统异常
            return ApiCommon.GetException(ex).ToJson();
        }
    }
}
```
