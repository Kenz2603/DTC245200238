using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.SignalR.Client;

Console.OutputEncoding = Encoding.UTF8;

var apiBaseUrl = args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:5000";

using var http = new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl)
};

// 1. Thiết lập kết nối SignalR tới AuctionHub
await using var connection = new HubConnectionBuilder()
    .WithUrl($"{apiBaseUrl}/hubs/auctions")
    .WithAutomaticReconnect()
    .Build();

var bidAcceptedNotification = new TaskCompletionSource();

// Đăng ký hàm xử lý khi AuctionHub đẩy sự kiện BidAccepted về
connection.On<BidAcceptedMessage>("BidAccepted", message =>
{
    Console.WriteLine(
        $"[SignalR] Phiên #{message.AuctionId} có giá mới: {message.CurrentPrice:N0} VNĐ bởi {message.BidderName} lúc {message.CreatedAt.ToLocalTime():HH:mm:ss}");
    bidAcceptedNotification.TrySetResult();
});

await connection.StartAsync();
Console.WriteLine("Đã kết nối SignalR tới AuctionHub.");

// 2. Gọi REST API lấy danh sách phiên đấu giá đang mở
var auctions = await http.GetFromJsonAsync<List<AuctionDto>>("/auctions");
var selectedAuction = auctions?.FirstOrDefault(a => a.IsOpen);
if (selectedAuction is null)
{
    Console.WriteLine("Không có phiên đấu giá nào đang mở.");
    return;
}

Console.WriteLine($"Chọn theo dõi phiên đấu giá: [{selectedAuction.Id}] {selectedAuction.ProductName} (Giá hiện tại: {selectedAuction.CurrentPrice:N0} VNĐ)");

// 3. Tham gia nhóm theo dõi phiên đấu giá trên SignalR Hub
await connection.InvokeAsync("WatchAuction", selectedAuction.Id);
Console.WriteLine($"Đã đăng ký theo dõi phiên đấu giá #{selectedAuction.Id} qua SignalR.");

// 4. Gửi mức giá mới qua REST API
var newBidAmount = selectedAuction.CurrentPrice + 200000m;
var createBidRequest = new CreateBidRequest(
    BidderName: "NguyenVanKien",
    BidAmount: newBidAmount);

var createBidResponse = await http.PostAsJsonAsync(
    $"/auctions/{selectedAuction.Id}/bids",
    createBidRequest);

if (createBidResponse.StatusCode != HttpStatusCode.Created)
{
    await PrintApiErrorAsync(createBidResponse);
    return;
}

var createdBid = await createBidResponse.Content.ReadFromJsonAsync<BidDto>();
Console.WriteLine($"Đã gửi lượt trả giá qua REST: {createdBid?.Id} ({createdBid?.BidAmount:N0} VNĐ - Trạng thái: {createdBid?.Status})");
Console.WriteLine("Đang chờ thông báo thời gian thực từ AuctionHub...");

// Chờ thông báo SignalR (tối đa 5 giây)
var completed = await Task.WhenAny(
    bidAcceptedNotification.Task,
    Task.Delay(TimeSpan.FromSeconds(5)));

if (completed != bidAcceptedNotification.Task)
{
    Console.WriteLine("Quá thời gian chờ thông báo BidAccepted từ SignalR.");
}

// 5. Đọc lại chi tiết phiên đấu giá qua REST để đối chiếu
var latestAuction = await http.GetFromJsonAsync<AuctionDto>($"/auctions/{selectedAuction.Id}");
Console.WriteLine($"Đọc lại bằng REST -> Giá hiện tại: {latestAuction?.CurrentPrice:N0} VNĐ | Người dẫn đầu: {latestAuction?.CurrentBidder}");

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    Console.WriteLine($"{(int)response.StatusCode} {response.StatusCode}: {error?.Code} - {error?.Message}");
}

// Các DTO khớp với hợp đồng REST và SignalR của máy chủ
record AuctionDto(
    int Id,
    string ProductName,
    decimal CurrentPrice,
    string? CurrentBidder,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool IsOpen);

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
