using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Auction.Contracts;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.SignalR;
using OnlineAuction.Grpc;
using RabbitMQ.Client;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();

// Đăng ký kênh gRPC và Client stub sinh từ bid_validation.proto
var bidValidationUrl = builder.Configuration["Services:BidValidationUrl"] ?? "http://localhost:5101";
builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(bidValidationUrl));
builder.Services.AddSingleton(provider =>
    new BidValidationService.BidValidationServiceClient(provider.GetRequiredService<GrpcChannel>()));

// Đăng ký kho trạng thái chốt phiên và RabbitMQ Publisher (Chương 6)
builder.Services.AddSingleton<SettlementStatusStore>();
builder.Services.AddSingleton<RabbitMqSettlementPublisher>();

var app = builder.Build();

var now = DateTimeOffset.UtcNow;

// Lưu trữ tạm trong bộ nhớ và khóa đồng bộ (lock)
var auctions = new List<AuctionDto>
{
    new(1, "Bàn phím cơ Custom", 1500000m, null, now.AddHours(-1), now.AddHours(2), true),
    new(2, "Tai nghe chống ồn", 2200000m, null, now.AddMinutes(-30), now.AddHours(3), true)
};

var bids = new List<BidDto>();
var dataLock = new object();

// Khởi tạo bộ thực thi truy vấn GraphQL tối giản
var graphqlExecutor = new SimpleGraphqlExecutor(
    getAuctions: () =>
    {
        lock (dataLock)
        {
            return auctions.ToList();
        }
    },
    getBids: () =>
    {
        lock (dataLock)
        {
            return bids.ToList();
        }
    });

// Kiểm tra trạng thái hoạt động của dịch vụ
app.MapGet("/", () => Results.Ok(new
{
    service = "Auction.Api",
    status = "running",
    graphqlEndpoint = "/graphql",
    bidValidationGrpcUrl = bidValidationUrl,
    settlementQueue = MessagingNames.SettlementQueue
}));

// 1. GET /auctions: Lấy danh sách phiên đấu giá
app.MapGet("/auctions", () =>
{
    lock (dataLock)
    {
        return Results.Ok(auctions.ToList());
    }
});

// 2. GET /auctions/{id}: Tra cứu chi tiết một phiên đấu giá
app.MapGet("/auctions/{id:int}", (int id) =>
{
    lock (dataLock)
    {
        var auction = auctions.FirstOrDefault(item => item.Id == id);
        return auction is null
            ? Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."))
            : Results.Ok(auction);
    }
});

// 3. POST /auctions: Tạo phiên đấu giá mới
app.MapPost("/auctions", (CreateAuctionRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.ProductName) || request.StartingPrice <= 0 || request.DurationMinutes <= 0)
    {
        return Results.BadRequest(new ApiError("INVALID_AUCTION", "Tên sản phẩm, giá khởi điểm hoặc thời lượng không hợp lệ."));
    }

    AuctionDto auction;
    lock (dataLock)
    {
        var nextId = auctions.Count > 0 ? auctions.Max(a => a.Id) + 1 : 1;
        var startTime = DateTimeOffset.UtcNow;
        auction = new AuctionDto(
            Id: nextId,
            ProductName: request.ProductName.Trim(),
            CurrentPrice: request.StartingPrice,
            CurrentBidder: null,
            StartTime: startTime,
            EndTime: startTime.AddMinutes(request.DurationMinutes),
            IsOpen: true);

        auctions.Add(auction);
    }

    return Results.Created($"/auctions/{auction.Id}", auction);
});

// 4. POST /auctions/{id}/bids: Gọi BidValidation.GrpcService qua gRPC -> lưu lượt trả giá -> đẩy SignalR
app.MapPost("/auctions/{id:int}/bids", async (
    int id,
    CreateBidRequest request,
    BidValidationService.BidValidationServiceClient validationClient,
    IHubContext<AuctionHub> hubContext,
    HttpContext httpContext) =>
{
    AuctionDto? snapshot;
    lock (dataLock)
    {
        snapshot = auctions.FirstOrDefault(item => item.Id == id);
    }

    if (snapshot is null)
    {
        return Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."));
    }

    // Gọi dịch vụ nội bộ BidValidation.GrpcService kèm deadline và CancellationToken
    ValidateBidReply validationReply;
    try
    {
        validationReply = await validationClient.ValidateBidAsync(
            new ValidateBidRequest
            {
                AuctionId = snapshot.Id,
                BidderName = request.BidderName ?? string.Empty,
                BidAmount = (double)request.BidAmount,
                CurrentPrice = (double)snapshot.CurrentPrice,
                IsOpen = snapshot.IsOpen,
                EndTimeUnixMs = snapshot.EndTime.ToUnixTimeMilliseconds()
            },
            deadline: DateTime.UtcNow.AddSeconds(5),
            cancellationToken: httpContext.RequestAborted);
    }
    catch (RpcException ex) when (ex.StatusCode == StatusCode.DeadlineExceeded)
    {
        return Results.Json(
            new ApiError("VALIDATION_TIMEOUT", "Dịch vụ kiểm tra lượt trả giá phản hồi quá thời gian."),
            statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (RpcException ex)
    {
        return Results.Json(
            new ApiError("VALIDATION_UNAVAILABLE", $"Không thể gọi BidValidation.GrpcService ({ex.StatusCode})."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (!validationReply.IsValid)
    {
        return Results.BadRequest(new ApiError(validationReply.ErrorCode, validationReply.Message));
    }

    BidDto bid;
    lock (dataLock)
    {
        var auctionIndex = auctions.FindIndex(item => item.Id == id);
        if (auctionIndex < 0)
        {
            return Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."));
        }

        var currentAuction = auctions[auctionIndex];
        if (!currentAuction.IsOpen)
        {
            return Results.BadRequest(new ApiError("AUCTION_CLOSED", "Phiên đấu giá đã đóng."));
        }

        if (request.BidAmount <= currentAuction.CurrentPrice)
        {
            return Results.BadRequest(new ApiError("PRICE_CHANGED", "Giá hiện tại đã thay đổi, vui lòng trả mức giá cao hơn."));
        }

        bid = new BidDto(
            Id: Guid.NewGuid(),
            AuctionId: id,
            BidderName: request.BidderName!.Trim(),
            BidAmount: request.BidAmount,
            Status: "accepted",
            CreatedAt: DateTimeOffset.UtcNow);

        bids.Add(bid);

        auctions[auctionIndex] = currentAuction with
        {
            CurrentPrice = bid.BidAmount,
            CurrentBidder = bid.BidderName
        };
    }

    var message = new BidAcceptedMessage(
        AuctionId: bid.AuctionId,
        BidId: bid.Id,
        BidderName: bid.BidderName,
        CurrentPrice: bid.BidAmount,
        CreatedAt: bid.CreatedAt);

    await hubContext.Clients
        .Group(AuctionGroups.ForAuction(id))
        .SendAsync("BidAccepted", message);

    return Results.Created($"/auctions/{id}/bids", bid);
});

// 5. GET /auctions/{id}/bids: Tra cứu lịch sử lượt trả giá của một phiên đấu giá
app.MapGet("/auctions/{id:int}/bids", (int id) =>
{
    lock (dataLock)
    {
        var auction = auctions.FirstOrDefault(item => item.Id == id);
        if (auction is null)
        {
            return Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."));
        }

        var auctionBids = bids.Where(item => item.AuctionId == id).ToList();
        return Results.Ok(auctionBids);
    }
});

// 6. POST /auctions/{id}/close: Đóng phiên và đẩy công việc chốt phiên vào RabbitMQ, trả 202 Accepted
app.MapPost("/auctions/{id:int}/close", async (
    int id,
    SettlementStatusStore settlementStore,
    RabbitMqSettlementPublisher publisher,
    CancellationToken cancellationToken) =>
{
    SettlementJobMessage job;
    lock (dataLock)
    {
        var auctionIndex = auctions.FindIndex(item => item.Id == id);
        if (auctionIndex < 0)
        {
            return Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."));
        }

        var auction = auctions[auctionIndex];
        if (!auction.IsOpen)
        {
            return Results.BadRequest(new ApiError("AUCTION_ALREADY_CLOSED", "Phiên đấu giá đã được đóng trước đó."));
        }

        var closedAuction = auction with { IsOpen = false };
        auctions[auctionIndex] = closedAuction;

        var totalBids = bids.Count(item => item.AuctionId == id);
        job = new SettlementJobMessage(
            AuctionId: closedAuction.Id,
            ProductName: closedAuction.ProductName,
            FinalPrice: closedAuction.CurrentPrice,
            WinnerName: closedAuction.CurrentBidder,
            TotalBids: totalBids,
            ClosedAt: DateTimeOffset.UtcNow);
    }

    settlementStore.MarkProcessing(id);
    await publisher.PublishAsync(job, cancellationToken);

    var statusUrl = $"/auctions/{id}/settlement";
    return Results.Accepted(
        statusUrl,
        new SettlementAcceptedResponse(id, "Processing", statusUrl));
});

// 7. GET /auctions/{id}/settlement: Tra cứu trạng thái chốt phiên đấu giá
app.MapGet("/auctions/{id:int}/settlement", (
    int id,
    SettlementStatusStore settlementStore) =>
{
    var status = settlementStore.GetStatus(id);
    return status is null
        ? Results.NotFound(new ApiError("SETTLEMENT_NOT_FOUND", "Phiên đấu giá chưa có yêu cầu chốt phiên."))
        : Results.Ok(new SettlementStatusResponse(id, status));
});

// 8. POST /graphql: Điểm cuối GraphQL cho phép truy vấn linh hoạt theo trường
app.MapPost("/graphql", (GraphqlRequest request) =>
{
    var response = graphqlExecutor.Execute(request.Query);
    return response.HasErrors
        ? Results.BadRequest(response)
        : Results.Ok(response);
});

// Ánh xạ tuyến SignalR Hub cho hệ thống đấu giá
app.MapHub<AuctionHub>("/hubs/auctions");

app.Run();

// Kho lưu trạng thái chốt phiên trong bộ nhớ
sealed class SettlementStatusStore
{
    private readonly ConcurrentDictionary<int, string> _statuses = new();

    public void MarkProcessing(int auctionId) => _statuses[auctionId] = "Processing";

    public string? GetStatus(int auctionId) => _statuses.GetValueOrDefault(auctionId);
}

// RabbitMQ Producer gửi công việc chốt phiên đấu giá vào hàng đợi bền vững
sealed class RabbitMqSettlementPublisher(IConfiguration configuration)
{
    private readonly string _hostName = configuration["RabbitMq:HostName"] ?? "localhost";

    public async Task PublishAsync(
        SettlementJobMessage job,
        CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory { HostName = _hostName };

        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: MessagingNames.SettlementQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(job));
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            MessageId = job.AuctionId.ToString(CultureInfo.InvariantCulture),
            Persistent = true
        };

        await channel.BasicPublishAsync(
            exchange: string.Empty,
            routingKey: MessagingNames.SettlementQueue,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);
    }
}

// SignalR Hub quản lý việc tham gia theo dõi phiên đấu giá theo nhóm
sealed class AuctionHub : Hub
{
    public Task WatchAuction(int auctionId)
    {
        return Groups.AddToGroupAsync(
            Context.ConnectionId,
            AuctionGroups.ForAuction(auctionId));
    }
}

static class AuctionGroups
{
    public static string ForAuction(int auctionId) => $"auction:{auctionId}";
}

// Các DTO trao đổi qua REST API và thông điệp SignalR
record AuctionDto(
    int Id,
    string ProductName,
    decimal CurrentPrice,
    string? CurrentBidder,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool IsOpen);

record CreateAuctionRequest(
    string ProductName,
    decimal StartingPrice,
    int DurationMinutes);

record CreateBidRequest(
    string BidderName,
    decimal BidAmount);

record BidDto(
    Guid Id,
    int AuctionId,
    string BidderName,
    decimal BidAmount,
    string Status,
    DateTimeOffset CreatedAt);

record BidAcceptedMessage(
    int AuctionId,
    Guid BidId,
    string BidderName,
    decimal CurrentPrice,
    DateTimeOffset CreatedAt);

record ApiError(
    string Code,
    string Message);
