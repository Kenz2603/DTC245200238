using System.Globalization;
using System.Text;
using System.Text.Json;
using Auction.Contracts;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

Console.OutputEncoding = Encoding.UTF8;

var rabbitMqHostName = Environment.GetEnvironmentVariable("RabbitMq__HostName")
    ?? "localhost";

var factory = new ConnectionFactory { HostName = rabbitMqHostName };

await using var connection = await factory.CreateConnectionAsync();
await using var channel = await connection.CreateChannelAsync();

// 1. Khai báo hàng đợi công việc chốt phiên (như Chương 6)
await channel.QueueDeclareAsync(
    queue: MessagingNames.SettlementQueue,
    durable: true,
    exclusive: false,
    autoDelete: false,
    arguments: null);

// 2. Khai báo Topic Exchange để phát sự kiện kết quả chốt phiên (Chương 7)
await channel.ExchangeDeclareAsync(
    exchange: MessagingNames.AuctionEventsExchange,
    type: ExchangeType.Topic,
    durable: true,
    autoDelete: false);

var consumer = new AsyncEventingBasicConsumer(channel);

consumer.ReceivedAsync += async (_, eventArgs) =>
{
    var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
    var job = JsonSerializer.Deserialize<SettlementJobMessage>(json);

    if (job is null)
    {
        await channel.BasicNackAsync(
            eventArgs.DeliveryTag,
            multiple: false,
            requeue: false);
        return;
    }

    // Mô phỏng thời gian xử lý chốt phiên đấu giá và lập biên nhận ở nền
    await Task.Delay(TimeSpan.FromSeconds(2));

    var settledEvent = new AuctionSettledEvent(
        AuctionId: job.AuctionId,
        ProductName: job.ProductName,
        FinalPrice: job.FinalPrice,
        WinnerName: job.WinnerName,
        TotalBids: job.TotalBids,
        Status: "Settled",
        SettledAt: DateTimeOffset.UtcNow);

    // Phát sự kiện lên Topic Exchange trước khi ACK công việc
    await PublishSettledEventAsync(channel, settledEvent);

    var winnerText = string.IsNullOrWhiteSpace(settledEvent.WinnerName)
        ? "Không có người trả giá"
        : settledEvent.WinnerName;

    Console.WriteLine(
        $"[Settlement.Worker] Đã chốt phiên #{settledEvent.AuctionId} ({settledEvent.ProductName}) | Người thắng: {winnerText} | Giá chốt: {settledEvent.FinalPrice:N0} VNĐ | Tổng lượt trả giá: {settledEvent.TotalBids} | Đã phát sự kiện {MessagingNames.AuctionSettledRoutingKey}");

    // Chỉ xác nhận (ACK) job sau khi đã publish sự kiện thành công
    await channel.BasicAckAsync(
        eventArgs.DeliveryTag,
        multiple: false);
};

await channel.BasicConsumeAsync(
    queue: MessagingNames.SettlementQueue,
    autoAck: false,
    consumer: consumer);

Console.WriteLine($"Settlement.Worker đang lắng nghe hàng đợi {MessagingNames.SettlementQueue}.");
Console.WriteLine($"Sẽ phát sự kiện {MessagingNames.AuctionSettledRoutingKey} lên exchange {MessagingNames.AuctionEventsExchange}.");
Console.WriteLine("Nhấn Ctrl+C để dừng worker.");

await Task.Delay(Timeout.InfiniteTimeSpan);

static async Task PublishSettledEventAsync(IChannel channel, AuctionSettledEvent settledEvent)
{
    var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settledEvent));
    var properties = new BasicProperties
    {
        ContentType = "application/json",
        MessageId = settledEvent.AuctionId.ToString(CultureInfo.InvariantCulture),
        Type = nameof(AuctionSettledEvent),
        Persistent = true
    };

    await channel.BasicPublishAsync(
        exchange: MessagingNames.AuctionEventsExchange,
        routingKey: MessagingNames.AuctionSettledRoutingKey,
        mandatory: false,
        basicProperties: properties,
        body: body);
}
