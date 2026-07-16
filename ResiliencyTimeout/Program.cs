using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using FakeChatClientKit;
using Polly.Timeout;
using Scalar.AspNetCore;
using Serilog;
using ResiliencyMiddleware;
using System.ClientModel;
using ResiliencyTimeout;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  FakeChatClient client = new(options);
  return client;
});

// Pipeline order (outermost → innermost):
//   Timeout — bounds each individual attempt, so every retry is time-boxed
// Hybrid approach: MEAI chat-client middleware composition, Polly strategies inside.
// ResiliencyOptions is only needed here, so it is read directly from configuration
// instead of being registered as its own DI singleton.
builder.Services.AddChatClient(services =>
{
  FakeChatClient innerChatClient = services.GetRequiredService<FakeChatClient>();
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  ResiliencyOptions options = configuration.GetSection("ResiliencyOptions")
    .Get<ResiliencyOptions>() ?? throw new InvalidOperationException("ResiliencyOptions section is missing.");
  Microsoft.Extensions.Logging.ILogger timeoutLogger = services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("Resilience.Timeout");
  return innerChatClient
    .AsBuilder()
      .UseTimeout(options.AttemptTimeout, timeoutLogger)
    .Build();
});

/*
For teaching the Timeout pattern specifically, use SlowResponse.
Why:
•	The Timeout pattern (e.g., Microsoft.Extensions.Http.Resilience's AddTimeout / Polly's TimeoutStrategy) is a client-side mechanism: the client gives up waiting after a configured duration because the server is taking too long to respond. SlowResponse simulates exactly this — the server is slow (Task.Delay(options.SlowLatencyMs)), and it's up to the client's timeout policy to cut the call short before that delay completes. This lets you demonstrate the client-side TimeoutException/OperationCanceledException firing when SlowLatencyMs exceeds your configured timeout threshold.
•	RequestTimeout simulates a server-side 408 response — the server already decided it couldn't process the request in time and explicitly told you so via a status code. This is better suited for teaching the Retry pattern (since HTTP 408 is transient per IsTransient: exception.Status == 408) or a Circuit Breaker, not the Timeout pattern itself — there's no client-side waiting/cancellation involved; the exception is thrown immediately.
In short: | Scenario | What it simulates | Best pattern to teach | |---|---|---| | SlowResponse | Client waits too long for a response | Timeout | | RequestTimeout | Server explicitly signals it couldn't finish in time (408) | Retry (transient fault handling) |
If you want to demonstrate both together (a realistic resilience pipeline), you could show SlowResponse triggering a client Timeout strategy, which then triggers a Retry strategy — while RequestTimeout shows retry-on-transient-408 without needing a timeout at all. 
 */

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  try
  {
    ChatResponse response = await chatClient.GetResponseAsync(request.Message,
      cancellationToken: cancellationToken);
    Log.Information("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text, finish_reason = response.FinishReason });
  }
  catch (TimeoutRejectedException exception)
  {
    Log.Error("[TIMEOUT] Chat request timed out: {Message}", exception.Message);

    return Results.Problem(
      title: "The request timed out waiting for the AI provider.",
      detail: exception.Message,
      statusCode: StatusCodes.Status504GatewayTimeout);
  }
  catch (ClientResultException exception)
  {
    Log.Error("[ERROR] {Message}", exception.Message);

    return Results.Problem(
      title: "The request failed.",
      detail: exception.Message,
      statusCode: exception.Status > 0 ? exception.Status : StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the timeout-protected IChatClient.");

app.MapGet("/stats", (FakeChatClient fakeChatClient) => Results.Ok(fakeChatClient.GetStats()))
  .WithName("Stats")
  .WithSummary("Read the fake provider's call statistics.");

Log.Information("[START] Fake provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClient>().Scenario);

app.Run();
