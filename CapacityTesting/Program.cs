using CapacityTesting;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.Configure<CapacityOptions>(builder.Configuration.GetSection("Capacity"));
builder.Services.AddSingleton(services =>
{
  int maxConcurrency = services.GetRequiredService<IOptions<CapacityOptions>>()
    .Value.MaxConcurrency;
  return new ReplicaCapacity(maxConcurrency);
});

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  return new FakeChatClient(options);
});

builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
  .WithOrigins("http://localhost:61384", "http://127.0.0.1:61384")
  .WithMethods("GET", "POST")
  .WithHeaders("Content-Type")));
builder.Services.AddOpenApi();

WebApplication app = builder.Build();
app.MapOpenApi();
app.MapScalarApiReference();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health/live", () => TypedResults.Ok(new { status = "live" }));

app.MapGet("/health/ready", () => TypedResults.Ok(new { status = "ready" }));

app.MapPost("/capacity", IResult (
  int maxConcurrency,
  ReplicaCapacity capacity,
  IOptions<CapacityOptions> options) =>
{
  if (maxConcurrency is < 1 or > 3)
  {
    return Results.Problem(statusCode: 400, title: "Choose 1, 2, or 3 concurrent calls per API.");
  }
  if (!capacity.TryConfigure(maxConcurrency))
  {
    return Results.Problem(statusCode: 409, title: "This replica is busy",
      detail: "Wait for its current chat calls to finish before changing the concurrency limit.");
  }

  Log.Information("[API CAPACITY] {Replica} configured for {MaxConcurrency} concurrent chat call(s)",
    options.Value.Replica, capacity.MaxConcurrency);
  return TypedResults.Ok(new { replica = options.Value.Replica, maxConcurrency = capacity.MaxConcurrency });
})
.WithSummary("Set this replica's demo concurrency limit")
.WithDescription("Choose 1, 2, or 3 permits before testing. The replica must be idle. This is a local teaching control, not a production administration API.")
.Produces<object>(StatusCodes.Status200OK, "application/json")
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status409Conflict);

app.MapPost("/chat", async Task<IResult> (
  CapacityRequest request,
  IChatClient chatClient,
  ReplicaCapacity capacity,
  IOptions<CapacityOptions> options,
  CancellationToken cancellationToken) =>
{
  if (!capacity.TryEnter(cancellationToken))
  {
    Log.Warning("[API CAPACITY] Rejected request on {Replica}", options.Value.Replica);
    return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests,
      title: "API capacity reached",
      detail: "This API replica has no concurrency permit available.");
  }

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new ChatMessage(ChatRole.User, request.Message)], cancellationToken: cancellationToken);
    Log.Information("[API] Fake chat response served by {Replica}", options.Value.Replica);

    return TypedResults.Ok(new { answer = response.Text, replica = options.Value.Replica });
  }
  finally
  {
    capacity.Release();
  }
})
.WithSummary("Send one chat request using the shared FakeChatClient")
.WithDescription("Admitted requests call IChatClient. A full replica rejects immediately with HTTP 429. No real provider is called.")
.Produces<object>(StatusCodes.Status200OK, "application/json")
.ProducesProblem(StatusCodes.Status429TooManyRequests);

app.Run();

namespace CapacityTesting
{
  public partial class Program;
}
