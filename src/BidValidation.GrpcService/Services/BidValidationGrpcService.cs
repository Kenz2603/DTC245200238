using Grpc.Core;
using OnlineAuction.Grpc;

namespace BidValidation.GrpcService.Services;

public sealed class BidValidationGrpcService : BidValidationService.BidValidationServiceBase
{
    public override Task<ValidateBidReply> ValidateBid(
        ValidateBidRequest request,
        ServerCallContext context)
    {
        if (request.AuctionId <= 0)
        {
            return Task.FromResult(new ValidateBidReply
            {
                IsValid = false,
                ErrorCode = "INVALID_AUCTION_ID",
                Message = "Mã phiên đấu giá không hợp lệ.",
                Validator = "BidValidation.GrpcService"
            });
        }

        var nowUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!request.IsOpen || nowUnixMs > request.EndTimeUnixMs)
        {
            return Task.FromResult(new ValidateBidReply
            {
                IsValid = false,
                ErrorCode = "AUCTION_CLOSED",
                Message = "Phiên đấu giá đã đóng hoặc hết thời gian.",
                Validator = "BidValidation.GrpcService"
            });
        }

        if (string.IsNullOrWhiteSpace(request.BidderName))
        {
            return Task.FromResult(new ValidateBidReply
            {
                IsValid = false,
                ErrorCode = "INVALID_BIDDER",
                Message = "Tên người trả giá không được để trống.",
                Validator = "BidValidation.GrpcService"
            });
        }

        if (request.BidAmount <= request.CurrentPrice)
        {
            return Task.FromResult(new ValidateBidReply
            {
                IsValid = false,
                ErrorCode = "INVALID_BID_AMOUNT",
                Message = "Mức giá mới phải cao hơn giá hiện tại.",
                Validator = "BidValidation.GrpcService"
            });
        }

        return Task.FromResult(new ValidateBidReply
        {
            IsValid = true,
            ErrorCode = string.Empty,
            Message = "Lượt trả giá hợp lệ.",
            Validator = "BidValidation.GrpcService"
        });
    }
}
