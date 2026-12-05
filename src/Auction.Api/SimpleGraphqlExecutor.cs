using System.Text.RegularExpressions;

sealed class SimpleGraphqlExecutor
{
    private static readonly string[] SupportedAuctionFields =
    [
        "id",
        "productName",
        "currentPrice",
        "currentBidder",
        "startTime",
        "endTime",
        "isOpen",
        "bidCount"
    ];

    private readonly Func<IReadOnlyList<AuctionDto>> getAuctions;
    private readonly Func<IReadOnlyList<BidDto>> getBids;

    public SimpleGraphqlExecutor(
        Func<IReadOnlyList<AuctionDto>> getAuctions,
        Func<IReadOnlyList<BidDto>> getBids)
    {
        this.getAuctions = getAuctions;
        this.getBids = getBids;
    }

    public GraphqlResponse Execute(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return GraphqlResponse.FromError("Truy vấn GraphQL không được rỗng.");
        }

        var requestedFields = ParseAuctionFields(query);
        if (requestedFields.Count == 0)
        {
            return GraphqlResponse.FromError(
                "Truy vấn cần có dạng: query { auctions { id productName currentPrice } }.");
        }

        var unsupportedFields = requestedFields
            .Except(SupportedAuctionFields, StringComparer.Ordinal)
            .ToArray();

        if (unsupportedFields.Length > 0)
        {
            return GraphqlResponse.FromError(
                $"Trường không hỗ trợ: {string.Join(", ", unsupportedFields)}.");
        }

        var auctions = getAuctions();
        var bids = getBids();

        var result = auctions
            .Select(auction => ShapeAuction(auction, bids, requestedFields))
            .ToArray();

        return GraphqlResponse.FromData(new Dictionary<string, object?>
        {
            ["auctions"] = result
        });
    }

    private static IReadOnlyList<string> ParseAuctionFields(string query)
    {
        var normalized = Regex.Replace(query, @"\s+", " ");
        var match = Regex.Match(
            normalized,
            @"auctions\s*\{\s*(?<fields>[A-Za-z\s]+?)\s*\}",
            RegexOptions.IgnoreCase);

        if (!match.Success)
        {
            return [];
        }

        return match.Groups["fields"].Value
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<string, object?> ShapeAuction(
        AuctionDto auction,
        IReadOnlyList<BidDto> bids,
        IReadOnlyList<string> requestedFields)
    {
        var shaped = new Dictionary<string, object?>();

        foreach (var field in requestedFields)
        {
            shaped[field] = field switch
            {
                "id" => auction.Id,
                "productName" => auction.ProductName,
                "currentPrice" => auction.CurrentPrice,
                "currentBidder" => auction.CurrentBidder,
                "startTime" => auction.StartTime,
                "endTime" => auction.EndTime,
                "isOpen" => auction.IsOpen,
                "bidCount" => bids.Count(b => b.AuctionId == auction.Id),
                _ => null
            };
        }

        return shaped;
    }
}

sealed record GraphqlRequest(string Query);

sealed record GraphqlResponse(
    Dictionary<string, object?>? Data,
    string[]? Errors)
{
    public bool HasErrors => Errors is { Length: > 0 };

    public static GraphqlResponse FromData(Dictionary<string, object?> data)
    {
        return new GraphqlResponse(data, null);
    }

    public static GraphqlResponse FromError(string message)
    {
        return new GraphqlResponse(null, [message]);
    }
}
