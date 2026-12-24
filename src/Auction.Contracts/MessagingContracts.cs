namespace Auction.Contracts;

public static class MessagingNames
{
    public const string SettlementQueue = "auction.settlement.jobs";
    public const string AuctionEventsExchange = "auction.events";
    public const string SettlementNotificationQueue = "auction.notifications.auction-settled";
    public const string AuctionSettledRoutingKey = "auction.settled";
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

public sealed record AuctionSettledEvent(
    int AuctionId,
    string ProductName,
    decimal FinalPrice,
    string? WinnerName,
    int TotalBids,
    string Status,
    DateTimeOffset SettledAt);

public sealed record AuctionSettlementNotification(
    int AuctionId,
    string ProductName,
    decimal FinalPrice,
    string? WinnerName,
    int TotalBids,
    string Status,
    DateTimeOffset SettledAt);
