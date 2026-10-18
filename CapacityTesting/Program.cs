using CapacityTesting;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

builder.Services.AddSingleton(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  CapacityOptions capacityOptions = configuration
    .GetSection("CapacityOptions").Get<CapacityOptions>()!;
  return new ReplicaCapacity(capacityOptions.MaxConcurrency);
});

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  return new FakeChatClient(options);
});

string[] allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins")
  .Get<string[]>()
  ?? throw new InvalidOperationException("Cors:AllowedOrigins must be configured.");
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
  .WithOrigins(allowedOrigins)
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
  IServiceProvider services) =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  CapacityOptions options = configuration.GetSection("CapacityOptions").Get<CapacityOptions>()!;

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
    options.Replica, capacity.MaxConcurrency);
  return TypedResults.Ok(new { replica = options.Replica, maxConcurrency = capacity.MaxConcurrency });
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
  IServiceProvider services,
  CancellationToken cancellationToken) =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  CapacityOptions options = configuration.GetSection("CapacityOptions").Get<CapacityOptions>()!;

  if (!capacity.TryEnter(cancellationToken))
  {
    Log.Warning("[API CAPACITY] Rejected request on {Replica}", options.Replica);
    return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests,
      title: "API capacity reached",
      detail: "This API replica has no concurrency permit available.");
  }

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new ChatMessage(ChatRole.User, request.Message)], cancellationToken: cancellationToken);

    return TypedResults.Ok(new { answer = response.Text, replica = options.Replica });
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
