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

await channel.QueueDeclareAsync(
    queue: MessagingNames.SettlementQueue,
    durable: true,
    exclusive: false,
    autoDelete: false,
    arguments: null);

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

    var winnerText = string.IsNullOrWhiteSpace(job.WinnerName)
        ? "Không có người trả giá"
        : job.WinnerName;

    Console.WriteLine(
        $"[Settlement.Worker] Đã chốt phiên #{job.AuctionId} ({job.ProductName}) | Người thắng: {winnerText} | Giá chốt: {job.FinalPrice:N0} VNĐ | Tổng lượt trả giá: {job.TotalBids}");

    await channel.BasicAckAsync(
        eventArgs.DeliveryTag,
        multiple: false);
};

await channel.BasicConsumeAsync(
    queue: MessagingNames.SettlementQueue,
    autoAck: false,
    consumer: consumer);

Console.WriteLine($"Settlement.Worker đang lắng nghe hàng đợi {MessagingNames.SettlementQueue}.");
Console.WriteLine("Nhấn Ctrl+C để dừng worker.");

await Task.Delay(Timeout.InfiniteTimeSpan);
