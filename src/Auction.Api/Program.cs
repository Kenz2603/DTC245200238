var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var now = DateTimeOffset.UtcNow;

// Lưu trữ tạm trong bộ nhớ bằng List<T> theo phạm vi Chương 2
var auctions = new List<AuctionDto>
{
    new(1, "Bàn phím cơ Custom", 1500000m, now.AddHours(-1), now.AddHours(2), true),
    new(2, "Tai nghe chống ồn", 2200000m, now.AddMinutes(-30), now.AddHours(3), true)
};

var bids = new List<BidDto>();

// Kiểm tra trạng thái hoạt động của dịch vụ
app.MapGet("/", () => Results.Ok(new
{
    service = "Auction.Api",
    status = "running"
}));

// 1. GET /auctions: Lấy danh sách phiên đấu giá
app.MapGet("/auctions", () => Results.Ok(auctions));

// 2. GET /auctions/{id}: Tra cứu chi tiết một phiên đấu giá theo mã
app.MapGet("/auctions/{id:int}", (int id) =>
{
    var auction = auctions.FirstOrDefault(item => item.Id == id);
    return auction is null
        ? Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."))
        : Results.Ok(auction);
});

// 3. POST /auctions: Tạo phiên đấu giá mới
app.MapPost("/auctions", (CreateAuctionRequest request) =>
{
    if (string.IsNullOrWhiteSpace(request.ProductName) || request.StartingPrice <= 0 || request.DurationMinutes <= 0)
    {
        return Results.BadRequest(new ApiError("INVALID_AUCTION", "Tên sản phẩm, giá khởi điểm hoặc thời lượng không hợp lệ."));
    }

    var nextId = auctions.Count > 0 ? auctions.Max(a => a.Id) + 1 : 1;
    var startTime = DateTimeOffset.UtcNow;
    var auction = new AuctionDto(
        Id: nextId,
        ProductName: request.ProductName.Trim(),
        CurrentPrice: request.StartingPrice,
        StartTime: startTime,
        EndTime: startTime.AddMinutes(request.DurationMinutes),
        IsOpen: true);

    auctions.Add(auction);
    return Results.Created($"/auctions/{auction.Id}", auction);
});

// 4. POST /auctions/{id}/bids: Gửi mức giá mới cho một phiên đấu giá (quan hệ cha-con)
app.MapPost("/auctions/{id:int}/bids", (int id, CreateBidRequest request) =>
{
    var auctionIndex = auctions.FindIndex(item => item.Id == id);
    if (auctionIndex < 0)
    {
        return Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."));
    }

    var auction = auctions[auctionIndex];
    if (!auction.IsOpen || DateTimeOffset.UtcNow > auction.EndTime)
    {
        return Results.BadRequest(new ApiError("AUCTION_CLOSED", "Phiên đấu giá đã đóng."));
    }

    if (string.IsNullOrWhiteSpace(request.BidderName) || request.BidAmount <= auction.CurrentPrice)
    {
        return Results.BadRequest(new ApiError("INVALID_BID", "Thiếu tên người trả giá hoặc mức giá chưa cao hơn giá hiện tại."));
    }

    var bid = new BidDto(
        Id: Guid.NewGuid(),
        AuctionId: id,
        BidderName: request.BidderName.Trim(),
        BidAmount: request.BidAmount,
        Status: "received",
        CreatedAt: DateTimeOffset.UtcNow);

    bids.Add(bid);

    // Cập nhật giá hiện tại của phiên đấu giá trong bộ nhớ
    auctions[auctionIndex] = auction with { CurrentPrice = request.BidAmount };

    return Results.Created($"/auctions/{id}/bids", bid);
});

// 5. GET /auctions/{id}/bids: Lấy lịch sử các lượt trả giá của một phiên đấu giá
app.MapGet("/auctions/{id:int}/bids", (int id) =>
{
    var auction = auctions.FirstOrDefault(item => item.Id == id);
    if (auction is null)
    {
        return Results.NotFound(new ApiError("AUCTION_NOT_FOUND", "Không tìm thấy phiên đấu giá."));
    }

    var auctionBids = bids.Where(item => item.AuctionId == id).ToList();
    return Results.Ok(auctionBids);
});

app.Run();

// Các DTO định nghĩa hợp đồng dữ liệu RESTful API
record AuctionDto(
    int Id,
    string ProductName,
    decimal CurrentPrice,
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

record ApiError(
    string Code,
    string Message);
