using System.Net.Http.Json;
using System.Text;

Console.OutputEncoding = Encoding.UTF8;

// Lấy địa chỉ API từ tham số dòng lệnh, mặc định là http://localhost:5000
var apiBaseUrl = args.Length > 0 ? args[0] : "http://localhost:5000";

using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
};

// 1. Gọi GET /auctions để lấy danh sách phiên đấu giá
var auctions = await http.GetFromJsonAsync<List<AuctionItem>>("/auctions");

Console.WriteLine("Danh sách phiên đấu giá đang mở:");
foreach (var auction in auctions ?? new List<AuctionItem>())
{
    Console.WriteLine($"- Mã phiên {auction.Id}: {auction.ProductName} (Giá hiện tại: {auction.CurrentPrice:N0} VNĐ)");
}

// 2. Gửi POST /auctions/1/bids để đặt một mức giá mới cho phiên đấu giá số 1
var request = new CreateBidRequest(
    BidderName: "NguyenVanKien",
    BidAmount: 1650000m);

var response = await http.PostAsJsonAsync("/auctions/1/bids", request);
response.EnsureSuccessStatusCode();

var result = await response.Content.ReadFromJsonAsync<BidResult>();
Console.WriteLine($"Đã gửi lượt trả giá thành công. Mã lượt trả giá: {result?.Id}");
Console.WriteLine($"Người trả giá: {result?.BidderName} - Mức giá: {result?.BidAmount:N0} VNĐ - Trạng thái: {result?.Status}");

// Các record có cấu trúc khớp với hợp đồng JSON của Auction.Api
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
