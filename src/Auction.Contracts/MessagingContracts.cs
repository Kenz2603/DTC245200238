namespace Auction.Contracts;

public static class MessagingNames
{
    public const string SettlementQueue = "auction.settlement.jobs";
}

public sealed record SettlementJobMessage(
    int AuctionId,
    string ProductName,
    decimal FinalPrice,
    string? WinnerName,
    int TotalBids,
    DateTimeOffset ClosedAt);

public sealed record SettlementAcceptedResponse(
    int AuctionId,
    string Status,
    string StatusUrl);

public sealed record SettlementStatusResponse(
    int AuctionId,
    string Status);
