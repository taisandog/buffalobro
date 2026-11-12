# Buffalo.Storage 对象存储 AI Agent 专用规则 (Buffalo_Agent_Storage.md)

本文件是针对 `Buffalo.Storage` 统一多云对象存储抽象库的专属 AI 编码规则。

---

## 1. 负向红线（Negative Constraints）

- ❌ **严禁裸写云厂商官方 SDK**：严禁在业务代码中直接 `using Aliyun.OSS;`、`using QCloud.CosApi;`、`using Amazon.S3;`。
- ❌ **严禁自行手写本地文件保存逻辑**：本地磁盘与网络共享目录同样由 `Buffalo.Storage` 的 `"local"` 后端接管，统一对外行为。
- ❌ **严禁破坏结果协议**：所有文件操作接口统一返回 `Buffalo.ArgCommon.APIResault`，严禁抛出云厂商专有异常给上层。

---

## 2. 核心架构与工厂实例化

统一使用 `FSCreater.Create(type, connectionString)` 得到统一操作接口 `IFileStorage`：

```csharp
using Buffalo.Storage;

// 支持的驱动标识（不区分大小写）：
// "local" -> 本地/局域网共享磁盘存储
// "OSS"   -> 阿里云 OSS
// "COS"   -> 腾讯云 COS
// "OBS"   -> 华为云 OBS
// "S3"    -> AWS S3

// 通过连接串创建存储实例：
IFileStorage storage = FSCreater.Create("OSS", ossConnectionString);
```

---

## 3. 核心 API 方法一览 (全套支持同步与异步)

| 操作 | 异步推荐方法 | 同步方法 | 说明 |
|---|---|---|---|
| **流上传** | `await storage.SaveFileAsync(path, stream, length)` | `storage.SaveFile(...)` | 返回 `APIResault`，`res.IsSuccess` 表示上传成功 |
| **本地文件上传** | `await storage.SaveFileAsync(sourcePath, targetPath)` | `storage.SaveFile(...)` | 本地文件上传到远端 |
| **文件流读取** | `await storage.GetFileStreamAsync(path)` | `storage.GetFileStream(...)` | 返回 `Stream` |
| **删除文件** | `await storage.RemoveFileAsync(path)` | `storage.RemoveFile(...)` | 返回 `APIResault` |
| **文件是否存在** | `await storage.ExistsFileAsync(path)` | `storage.ExistsFile(...)` | 返回 `bool` |
| **公网访问基础地址**| `storage.InternetUrl` | 属性 | 获取 CDN 或公网访问基地址 |

---

## 4. 业务项目标准代码范例

```csharp
using Buffalo.Storage;
using Buffalo.ArgCommon;
using System.IO;
using System.Threading.Tasks;

public class FileUploadService
{
    private readonly IFileStorage _storage;

    public FileUploadService(string storageType, string connString)
    {
        // 工厂统一创建，底层无缝切换
        _storage = FSCreater.Create(storageType, connString);
    }

    /// <summary>
    /// 异步保存用户头像并返回可访问 URL
    /// </summary>
    public async Task<APIResault> UploadAvatarAsync(string fileName, Stream stream, long length)
    {
        string cloudPath = $"/uploads/avatars/{fileName}";
        
        // 1. 上传文件
        APIResault res = await _storage.SaveFileAsync(cloudPath, stream, length);
        if (!res.IsSuccess)
        {
            return res; // 上传失败直接透传错误原因
        }

        // 2. 组装公网 URL
        string publicUrl = _storage.InternetUrl.TrimEnd('/') + cloudPath;
        return ApiCommon.GetSuccess("上传成功", publicUrl);
    }
}
```
