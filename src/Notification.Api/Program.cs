using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Auction.Contracts;
using Microsoft.AspNetCore.SignalR;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

Console.OutputEncoding = Encoding.UTF8;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();
builder.Services.AddSingleton<NotificationStore>();
builder.Services.AddHostedService<RabbitMqSettledEventSubscriber>();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new
{
    service = "Notification.Api",
    status = "running",
    exchange = MessagingNames.AuctionEventsExchange,
    queue = MessagingNames.SettlementNotificationQueue,
    routingKey = MessagingNames.AuctionSettledRoutingKey,
    hubEndpoint = "/hubs/notifications"
}));

app.MapGet("/auctions/{auctionId:int}/notifications", (
    int auctionId,
    NotificationStore store) =>
{
    var notification = store.Get(auctionId);
    return notification is null
        ? Results.NotFound(new { code = "NOTIFICATION_NOT_FOUND", message = "Chưa có thông báo chốt phiên cho phiên đấu giá này." })
        : Results.Ok(notification);
});

app.MapHub<AuctionNotificationHub>("/hubs/notifications");

app.Run();

sealed class AuctionNotificationHub : Hub
{
    public Task WatchAuction(int auctionId)
    {
        return Groups.AddToGroupAsync(
            Context.ConnectionId,
            AuctionNotificationGroups.ForAuction(auctionId));
    }
}

static class AuctionNotificationGroups
{
    public static string ForAuction(int auctionId) => $"auction:{auctionId}";
}

sealed class NotificationStore
{
    private readonly ConcurrentDictionary<int, AuctionSettlementNotification> _items = new();

    public void Save(AuctionSettlementNotification notification) =>
        _items[notification.AuctionId] = notification;

    public AuctionSettlementNotification? Get(int auctionId) =>
        _items.GetValueOrDefault(auctionId);
}

sealed class RabbitMqSettledEventSubscriber(
    IConfiguration configuration,
    NotificationStore store,
    IHubContext<AuctionNotificationHub> hubContext,
    ILogger<RabbitMqSettledEventSubscriber> logger) : BackgroundService
{
    private readonly string _hostName = configuration["RabbitMq:HostName"] ?? "localhost";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory { HostName = _hostName };

        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.ExchangeDeclareAsync(
            exchange: MessagingNames.AuctionEventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: stoppingToken);

        await channel.QueueDeclareAsync(
            queue: MessagingNames.SettlementNotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: stoppingToken);

        await channel.QueueBindAsync(
            queue: MessagingNames.SettlementNotificationQueue,
            exchange: MessagingNames.AuctionEventsExchange,
            routingKey: MessagingNames.AuctionSettledRoutingKey,
            cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, eventArgs) =>
        {
            var json = Encoding.UTF8.GetString(eventArgs.Body.Span);

            AuctionSettledEvent? settledEvent;
            try
            {
                settledEvent = JsonSerializer.Deserialize<AuctionSettledEvent>(json);
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "Không thể giải mã thông điệp AuctionSettledEvent.");
                await channel.BasicNackAsync(
                    eventArgs.DeliveryTag,
                    multiple: false,
                    requeue: false,
                    cancellationToken: stoppingToken);
                return;
            }

            if (settledEvent is null)
            {
                await channel.BasicNackAsync(
                    eventArgs.DeliveryTag,
                    multiple: false,
                    requeue: false,
                    cancellationToken: stoppingToken);
                return;
            }

            var notification = new AuctionSettlementNotification(
                AuctionId: settledEvent.AuctionId,
                ProductName: settledEvent.ProductName,
                FinalPrice: settledEvent.FinalPrice,
                WinnerName: settledEvent.WinnerName,
                TotalBids: settledEvent.TotalBids,
                Status: settledEvent.Status,
                SettledAt: settledEvent.SettledAt);

            store.Save(notification);

            await hubContext.Clients
                .Group(AuctionNotificationGroups.ForAuction(settledEvent.AuctionId))
                .SendAsync("AuctionSettled", notification, stoppingToken);

            logger.LogInformation(
                "Đã gửi thông báo SignalR cho phiên đấu giá #{AuctionId} ({Status}).",
                settledEvent.AuctionId,
                settledEvent.Status);

            await channel.BasicAckAsync(
                eventArgs.DeliveryTag,
                multiple: false,
                cancellationToken: stoppingToken);
        };

        await channel.BasicConsumeAsync(
            queue: MessagingNames.SettlementNotificationQueue,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        logger.LogInformation(
            "Notification.Api đang lắng nghe sự kiện {RoutingKey} trên queue {Queue}.",
            MessagingNames.AuctionSettledRoutingKey,
            MessagingNames.SettlementNotificationQueue);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
