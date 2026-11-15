var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Dữ liệu phiên đấu giá mẫu trong bộ nhớ (chưa dùng cơ sở dữ liệu ở Chương 1)
var now = DateTimeOffset.UtcNow;
var auctions = new[]
{
    new AuctionItem(1, "Bàn phím cơ Custom", 1500000m, now.AddHours(-1), now.AddHours(2)),
    new AuctionItem(2, "Tai nghe chống ồn", 2200000m, now.AddMinutes(-30), now.AddHours(3))
};

// Điểm cuối 1: Kiểm tra trạng thái hoạt động của dịch vụ
app.MapGet("/", () => Results.Ok(new
{
    service = "Auction.Api",
    status = "running"
}));

// Điểm cuối 2: Lấy danh sách các phiên đấu giá hiện có
app.MapGet("/auctions", () => Results.Ok(auctions));

// Điểm cuối 3: Gửi một lượt trả giá mới cho phiên đấu giá
app.MapPost("/auctions/{id:int}/bids", (int id, CreateBidRequest request) =>
{
    if (id <= 0 ||
        string.IsNullOrWhiteSpace(request.BidderName) ||
        request.BidAmount <= 0)
    {
        return Results.BadRequest(new { message = "Dữ liệu trả giá không hợp lệ" });
    }

    var bidResult = new BidResult(
        Guid.NewGuid(),
        id,
        request.BidderName,
        request.BidAmount,
        "received",
        DateTimeOffset.UtcNow);

    return Results.Created($"/auctions/{id}/bids/{bidResult.Id}", bidResult);
});

app.Run();

// Các record định nghĩa hợp đồng dữ liệu trao đổi qua HTTP
record AuctionItem(
    int Id,
    string ProductName,
    decimal CurrentPrice,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime);

record CreateBidRequest(
    string BidderName,
    decimal BidAmount);

record BidResult(
    Guid Id,
    int AuctionId,
    string BidderName,
    decimal BidAmount,
    string Status,
    DateTimeOffset CreatedAt);
