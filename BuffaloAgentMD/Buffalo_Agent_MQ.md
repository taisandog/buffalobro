# Buffalo.MQ 消息队列总线 AI Agent 专用规则 (Buffalo_Agent_MQ.md)

本文件是针对 `Buffalo.MQ` 统一消息队列抽象的专属 AI 编码规则。

---

## 1. 负向红线（Negative Constraints）

- ❌ **严禁裸写厂商原生 MQ 客户端**：禁止直接引用 `Confluent.Kafka`、`RabbitMQ.Client` 或 `MQTTnet` 编写业务生产/消费代码。
- ❌ **严禁丢失 ACK 确认**：消费者必须在业务完全处理完成后进行 ACK 确认，出现异常时进入死信队列或重试策略。
- ❌ **统一抽象编程**：生产者面向 `MQConnection`，消费者面向 `MQListener`。

---

## 2. 消息队列工厂与初始化

```csharp
using Buffalo.MQ;

// 支持的驱动标识：
// "kafkamq"  -> Apache Kafka
// "rabbitmq" -> RabbitMQ
// "redismq"  -> Redis 队列/Stream
// "mqttmq"   -> MQTT 协议

// 1. 创建生产者连接
MQConnection sender = MQUnit.GetMQConnection("rabbitmq", rabbitmqConnString);

// 2. 创建消费者监听器
MQListener listener = MQUnit.GetMQListener("rabbitmq", rabbitmqConnString);
```

---

## 3. 标准消息生产与消费代码

### 3.1 生产者发送消息
```csharp
// 发送文本消息到指定队列/主题
string messageJson = userOrder.ConvertJsonTo();
sender.SendMessage("order_created_topic", messageJson);

// 或者异步发送
await sender.SendMessageAsync("order_created_topic", messageJson);
```

### 3.2 消费者监听与可靠 ACK
```csharp
// 注册监听器事件
listener.OnMessageReceived += (sender, e) =>
{
    try
    {
        string content = e.Message.GetContent<string>();
        // 执行业务处理...
        ProcessOrder(content);

        // 显式确认已消费 (ACK)
        e.Ack();
    }
    catch (Exception ex)
    {
        // 消费失败，触发重试或放入死信
        e.Nack();
    }
};

// 启动监听
listener.StartListen("order_created_topic");
```
