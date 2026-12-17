using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.SignalR;
using OnlineAuction.Grpc;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();

// Đăng ký kênh gRPC và Client stub sinh từ bid_validation.proto
var bidValidationUrl = builder.Configuration["Services:BidValidationUrl"] ?? "http://localhost:5101";
builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(bidValidationUrl));
builder.Services.AddSingleton(provider =>
    new BidValidationService.BidValidationServiceClient(provider.GetRequiredService<GrpcChannel>()));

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
    bidValidationGrpcUrl = bidValidationUrl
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

// 6. POST /graphql: Điểm cuối GraphQL cho phép truy vấn linh hoạt theo trường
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
