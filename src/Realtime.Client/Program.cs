using System.Net;
using System.Net.Http.Json;
using System.Text;
using Auction.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

Console.OutputEncoding = Encoding.UTF8;

var auctionApiUrl = args.Length > 0 ? args[0].TrimEnd('/') : "http://localhost:5000";
var notificationApiUrl = args.Length > 1 ? args[1].TrimEnd('/') : "http://localhost:5200";
var auctionId = args.Length > 2 && int.TryParse(args[2], out var parsedId) ? parsedId : 1;

var hubUrl = $"{notificationApiUrl}/hubs/notifications";
var settledTcs = new TaskCompletionSource<AuctionSettlementNotification>(
    TaskCreationOptions.RunContinuationsAsynchronously);

await using var connection = new HubConnectionBuilder()
    .WithUrl(hubUrl)
    .Build();

connection.On<AuctionSettlementNotification>("AuctionSettled", notification =>
{
    Console.WriteLine();
    Console.WriteLine($"[SignalR] Nhận sự kiện AuctionSettled cho phiên #{notification.AuctionId}!");
    settledTcs.TrySetResult(notification);
});

await connection.StartAsync();
Console.WriteLine($"Đã kết nối SignalR tới {hubUrl}.");

// Tham gia nhóm trước khi đóng phiên để không bỏ lỡ thông báo thời gian thực
await connection.InvokeAsync("WatchAuction", auctionId);
Console.WriteLine($"Đã đăng ký theo dõi kết quả chốt phiên #{auctionId}.");

using var httpClient = new HttpClient { BaseAddress = new Uri(auctionApiUrl) };
using var closeResponse = await httpClient.PostAsync($"/auctions/{auctionId}/close", content: null);

Console.WriteLine($"Phản hồi POST /auctions/{auctionId}/close: HTTP {(int)closeResponse.StatusCode} ({closeResponse.StatusCode})");

if (closeResponse.StatusCode != HttpStatusCode.Accepted)
{
    var errorBody = await closeResponse.Content.ReadAsStringAsync();
    Console.WriteLine($"Nội dung phản hồi: {errorBody}");
    Environment.ExitCode = 1;
    return;
}

var accepted = await closeResponse.Content.ReadFromJsonAsync<SettlementAcceptedResponse>();
if (accepted is not null)
{
    Console.WriteLine($"Trạng thái ban đầu: {accepted.Status} | Tra cứu: {accepted.StatusUrl}");
}

Console.WriteLine("Đang chờ thông báo chốt phiên từ Notification.Api qua SignalR...");

using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
try
{
    var result = await settledTcs.Task.WaitAsync(timeoutCts.Token);
    var winnerText = string.IsNullOrWhiteSpace(result.WinnerName)
        ? "Không có người trả giá"
        : result.WinnerName;

    Console.WriteLine("--------------------------------------------------");
    Console.WriteLine($"Phiên đấu giá : #{result.AuctionId} - {result.ProductName}");
    Console.WriteLine($"Trạng thái    : {result.Status}");
    Console.WriteLine($"Người thắng   : {winnerText}");
    Console.WriteLine($"Giá chốt      : {result.FinalPrice:N0} VNĐ");
    Console.WriteLine($"Tổng lượt giá : {result.TotalBids}");
    Console.WriteLine($"Thời điểm chốt: {result.SettledAt:yyyy-MM-dd HH:mm:ss zzz}");
    Console.WriteLine("--------------------------------------------------");
}
catch (OperationCanceledException)
{
    Console.WriteLine("Hết thời gian chờ (15 giây) mà chưa nhận được sự kiện AuctionSettled.");
    Environment.ExitCode = 1;
}
