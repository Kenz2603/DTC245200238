using System.Net;
using System.Net.Http.Json;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;

var apiBaseUrl = args.Length > 0 ? args[0] : "http://localhost:5000";

using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
};

// Bước 1: Lấy danh sách phiên đấu giá đang mở (GET /auctions)
var auctions = await http.GetFromJsonAsync<List<AuctionDto>>("/auctions");

Console.WriteLine("Danh sách phiên đấu giá đang mở:");
foreach (var auction in auctions ?? [])
{
    Console.WriteLine($"- [{auction.Id}] {auction.ProductName} (Giá hiện tại: {auction.CurrentPrice:N0} VNĐ)");
}

// Bước 2: Tạo một phiên đấu giá mới (POST /auctions) và kiểm tra StatusCode
var createAuctionRequest = new CreateAuctionRequest(
    ProductName: "Chuột Gaming Không Dây",
    StartingPrice: 900000m,
    DurationMinutes: 60);

var createAuctionResponse = await http.PostAsJsonAsync("/auctions", createAuctionRequest);
if (createAuctionResponse.StatusCode != HttpStatusCode.Created)
{
    await PrintApiErrorAsync(createAuctionResponse);
    return;
}

var createdAuction = await createAuctionResponse.Content.ReadFromJsonAsync<AuctionDto>();
Console.WriteLine($"\nĐã tạo phiên đấu giá mới: [{createdAuction?.Id}] {createdAuction?.ProductName} - Giá khởi điểm: {createdAuction?.CurrentPrice:N0} VNĐ");

// Bước 3: Gửi một lượt trả giá hợp lệ cho phiên đấu giá số 1 (POST /auctions/1/bids)
var selectedAuctionId = auctions?.FirstOrDefault()?.Id ?? 1;
var createBidRequest = new CreateBidRequest(
    BidderName: "NguyenVanKien",
    BidAmount: 1700000m);

var createBidResponse = await http.PostAsJsonAsync(
    $"/auctions/{selectedAuctionId}/bids",
    createBidRequest);

if (createBidResponse.StatusCode != HttpStatusCode.Created)
{
    await PrintApiErrorAsync(createBidResponse);
    return;
}

var createdBid = await createBidResponse.Content.ReadFromJsonAsync<BidDto>();
Console.WriteLine($"\nĐã tạo lượt trả giá: {createdBid?.Id}");
Console.WriteLine($"Trạng thái ban đầu: {createdBid?.Status}");

// Bước 4: Đọc lại chi tiết phiên đấu giá và lịch sử lượt trả giá (GET /auctions/{id} và GET /auctions/{id}/bids)
var auctionDetail = await http.GetFromJsonAsync<AuctionDto>($"/auctions/{selectedAuctionId}");
Console.WriteLine($"Đọc lại phiên đấu giá [{auctionDetail?.Id}]: {auctionDetail?.ProductName} - Giá mới nhất: {auctionDetail?.CurrentPrice:N0} VNĐ");

var bidHistory = await http.GetFromJsonAsync<List<BidDto>>($"/auctions/{selectedAuctionId}/bids");
Console.WriteLine($"Số lượt trả giá ghi nhận cho phiên [{selectedAuctionId}]: {bidHistory?.Count ?? 0}");

// Bước 5: Cố ý gửi yêu cầu trả giá sai (tên rỗng, mức giá thấp hơn giá hiện tại) để quan sát lỗi 400 BadRequest
var invalidResponse = await http.PostAsJsonAsync(
    $"/auctions/{selectedAuctionId}/bids",
    new CreateBidRequest(BidderName: "", BidAmount: 100000m));

Console.WriteLine();
Console.WriteLine($"Thử gửi request lỗi: {(int)invalidResponse.StatusCode} {invalidResponse.StatusCode}");
await PrintApiErrorAsync(invalidResponse);

// Hàm dùng chung để đọc và in ApiError khi phản hồi không thành công
static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    if (response.IsSuccessStatusCode)
    {
        return;
    }

    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    Console.WriteLine($"{error?.Code}: {error?.Message}");
}

// Các DTO khớp với hợp đồng RESTful API của máy chủ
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
