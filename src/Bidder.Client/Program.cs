using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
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

// 4. Gửi mức giá mới qua REST API
var createBidRequest = new CreateBidRequest(
    BidderName: "NguyenVanKien",
    BidAmount: selectedAuction.CurrentPrice + 200000m);

var createBidResponse = await http.PostAsJsonAsync(
    $"/auctions/{selectedAuction.Id}/bids",
    createBidRequest);

if (createBidResponse.StatusCode != HttpStatusCode.Created)
{
    await PrintApiErrorAsync(createBidResponse);
    return;
}

var createdBid = await createBidResponse.Content.ReadFromJsonAsync<BidDto>();
Console.WriteLine($"Đã gửi lượt trả giá qua REST: {createdBid?.Id} ({createdBid?.BidAmount:N0} VNĐ)");

await Task.WhenAny(
    bidAcceptedNotification.Task,
    Task.Delay(TimeSpan.FromSeconds(5)));

// 5. Chương 4: Gửi các truy vấn GraphQL chọn trường linh hoạt tới POST /graphql
var compactQuery = """
query {
  auctions {
    id
    productName
    currentPrice
    isOpen
  }
}
""";

var dashboardQuery = """
query {
  auctions {
    id
    productName
    currentPrice
    currentBidder
    endTime
    bidCount
  }
}
""";

var invalidFieldQuery = """
query {
  auctions {
    id
    secretField
  }
}
""";

await SendGraphqlQueryAsync(http, "GraphQL 1 - Truy vấn gọn cho danh sách phiên đấu giá", compactQuery);
await SendGraphqlQueryAsync(http, "GraphQL 2 - Truy vấn tổng hợp (có người dẫn đầu và số lượt trả giá)", dashboardQuery);
await SendGraphqlQueryAsync(http, "GraphQL 3 - Thử truy vấn trường không hỗ trợ (400 BadRequest)", invalidFieldQuery);

static async Task SendGraphqlQueryAsync(HttpClient http, string title, string query)
{
    Console.WriteLine();
    Console.WriteLine(title);
    Console.WriteLine(new string('-', title.Length));

    var response = await http.PostAsJsonAsync("/graphql", new GraphqlRequest(query));
    var body = await response.Content.ReadFromJsonAsync<GraphqlResponse>();

    if (!response.IsSuccessStatusCode)
    {
        Console.WriteLine($"Lỗi {(int)response.StatusCode} {response.StatusCode}: {string.Join(", ", body?.Errors ?? [])}");
        return;
    }

    var formattedJson = JsonSerializer.Serialize(
        body?.Data,
        new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });

    Console.WriteLine(formattedJson);
}

static async Task PrintApiErrorAsync(HttpResponseMessage response)
{
    var error = await response.Content.ReadFromJsonAsync<ApiError>();
    Console.WriteLine($"{(int)response.StatusCode} {response.StatusCode}: {error?.Code} - {error?.Message}");
}

// Các DTO trao đổi qua REST, SignalR và GraphQL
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

record GraphqlRequest(string Query);

record GraphqlResponse(
    JsonElement? Data,
    string[]? Errors);
