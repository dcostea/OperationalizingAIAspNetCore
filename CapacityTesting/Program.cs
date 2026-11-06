using CapacityTesting;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

// Fixed teaching limits match the browser's concurrency choices, not the startup setting.
const int MinDemoConcurrency = 1;
const int MaxDemoConcurrency = 3;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// FakeChatClient
builder.Services.AddChatClient(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions fakeChatClientOptions = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>()!;
  FakeChatClient client = new(fakeChatClientOptions);

  return client;
});

// Settings CORS
string[] allowedOrigins = builder.Configuration
  .GetSection("Cors:AllowedOrigins").Get<string[]>()!;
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

// Both endpoints share this process-local state; the browser changes only the runtime limit.
CapacityOptions options = app.Configuration.GetSection("CapacityOptions").Get<CapacityOptions>()!;
Lock capacityLock = new();
int activeCalls = 0;
int concurrencyLimit = options.MaxConcurrency;
ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrencyLimit);

app.MapGet("/health/live", () => TypedResults.Ok(new { status = "live" }));

app.MapGet("/health/ready", () => TypedResults.Ok(new { status = "ready" }));

app.MapPost("/capacity", IResult (int maxConcurrency) =>
{
  // Validate the requested concurrency limit against the permit limits.
  if (maxConcurrency is < MinDemoConcurrency or > MaxDemoConcurrency)
  {
    return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
      title: $"Choose between {MinDemoConcurrency} and {MaxDemoConcurrency} concurrent calls per API.");
  }

  // Change the limit only between experiments, when no chat calls are active.
  lock (capacityLock)
  {
    if (activeCalls > 0)
    {
      return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "This replica is busy",
        detail: "Wait for its current chat calls to finish before changing the concurrency limit.");
    }

    concurrencyLimit = maxConcurrency;
  }

  Log.Information("[API CAPACITY] {Replica} configured for {MaxConcurrency} concurrent chat call(s)",
    options.Replica, maxConcurrency);

  return TypedResults.Ok(new { replica = options.Replica, maxConcurrency });
})
.WithSummary("Set this replica's demo concurrency limit")
.Produces<object>(StatusCodes.Status200OK, "application/json")
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status409Conflict);

app.MapPost("/chat", async Task<IResult> (
  CapacityRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  // Check and increment together so overlapping requests cannot claim the same slot.
  lock (capacityLock)
  {
    cancellationToken.ThrowIfCancellationRequested();
    if (activeCalls >= concurrencyLimit)
    {
      Log.Warning("[API CAPACITY] Rejected request on {Replica}", options.Replica);

      return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests,
        title: "API capacity reached",
        detail: "This API replica has no concurrency permit available.");
    }

    activeCalls++;
  }

  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(
      [new ChatMessage(ChatRole.User, request.Message)], cancellationToken: cancellationToken);

    return TypedResults.Ok(new { answer = response.Text, replica = options.Replica });
  }
  finally
  {
    // Free the slot on success, provider failure, or request cancellation.
    lock (capacityLock) activeCalls--;
  }
})
.WithSummary("Send one chat request using the shared FakeChatClient")
.Produces<object>(StatusCodes.Status200OK, "application/json")
.ProducesProblem(StatusCodes.Status429TooManyRequests);

app.Run();
