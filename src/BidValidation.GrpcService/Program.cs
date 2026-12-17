using BidValidation.GrpcService.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<BidValidationGrpcService>();
app.MapGet("/", () => "BidValidation.GrpcService dang chay bang giao thuc gRPC.");

app.Run();
