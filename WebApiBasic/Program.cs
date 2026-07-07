using FakeChatClientKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using WebApiBasic;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));
builder.Services.AddOpenApi();

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClient")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClient section is missing.");
  return options;
});

builder.Services.AddSingleton(serviceProvider =>
{
  FakeChatClientOptions options = serviceProvider.GetRequiredService<FakeChatClientOptions>();
  FakeChatClient client = new(options);
  return client;
});

// No resilience pipeline — the raw FakeChatClient is exposed directly as IChatClient,
// so every provider fault reaches the caller unfiltered.
builder.Services.AddChatClient(services => services.GetRequiredService<FakeChatClient>());

WebApplication app = builder.Build();

app.MapOpenApi();
app.MapScalarApiReference();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  FakeChatClientOptions options,
  CancellationToken cancellationToken) =>
{
  try
  {
    Log.Information("Scenario: {Scenario}", options.Scenario);

    ChatResponse response = await chatClient.GetResponseAsync(request.Message,
      cancellationToken: cancellationToken);
    Log.Information("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (HttpRequestException exception)
  {
    Log.Error("[PROVIDER ERROR] Chat request failed - no resilience strategies are configured: {Message}", exception.Message);

    // The provider fault reaches the caller unfiltered — there is no resilience pipeline.
    return Results.Problem(
      title: "The request failed - no resilience strategies are configured.",
      detail: exception.Message,
      statusCode: exception.StatusCode.HasValue ? (int)exception.StatusCode.Value : 500);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the unprotected IChatClient.");

app.Run();
