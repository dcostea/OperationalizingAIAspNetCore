using CapacityTesting;
using FakeChatClientTool;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog((context, configuration) => configuration.ReadFrom.Configuration(context.Configuration));

// ChatConcurrencyLimiter
builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  CapacityOptions startupCapacityOptions = configuration
    .GetSection("CapacityOptions").Get<CapacityOptions>()!;
  ChatConcurrencyLimiter limiter = new(startupCapacityOptions.MaxConcurrency);

  return limiter;
});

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

// Health check endpoints
app.MapGet("/health/live", () => TypedResults.Ok(new { status = "live" }));
app.MapGet("/health/ready", () => TypedResults.Ok(new { status = "ready" }));

app.MapPost("/capacity", IResult (
  int maxConcurrency,
  ChatConcurrencyLimiter concurrencyLimiter,
  IServiceProvider services) =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  CapacityOptions options = configuration.GetSection("CapacityOptions").Get<CapacityOptions>()!;

  if (maxConcurrency is < 1 or > 3)
  {
    return Results.Problem(statusCode: 400, title: "Choose 1, 2, or 3 concurrent calls per API.");
  }
  if (!concurrencyLimiter.TryConfigure(maxConcurrency))
  {
    return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "This replica is busy",
      detail: "Wait for its current chat calls to finish before changing the concurrency limit.");
  }

  Log.Information("[API CAPACITY] {Replica} configured for {MaxConcurrency} concurrent chat call(s)",
    options.Replica, concurrencyLimiter.MaxConcurrency);

  return TypedResults.Ok(new { replica = options.Replica, maxConcurrency = concurrencyLimiter.MaxConcurrency });
})
.WithSummary("Set this replica's demo concurrency limit")
.Produces<object>(StatusCodes.Status200OK, "application/json")
.ProducesProblem(StatusCodes.Status400BadRequest)
.ProducesProblem(StatusCodes.Status409Conflict);

app.MapPost("/chat", async Task<IResult> (
  CapacityRequest request,
  IChatClient chatClient,
  ChatConcurrencyLimiter concurrencyLimiter,
  IServiceProvider services,
  CancellationToken cancellationToken) =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  CapacityOptions options = configuration.GetSection("CapacityOptions").Get<CapacityOptions>()!;

  if (!concurrencyLimiter.TryEnter(cancellationToken))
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
    concurrencyLimiter.Release();
  }
})
.WithSummary("Send one chat request using the shared FakeChatClient")
.Produces<object>(StatusCodes.Status200OK, "application/json")
.ProducesProblem(StatusCodes.Status429TooManyRequests);

app.Run();
