using FakeChatClientKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;
using ResiliencyWebApi;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddSingleton(serviceProvider =>
{
  IConfiguration configuration = serviceProvider.GetRequiredService<IConfiguration>();
  FakeChatClientOptions options = configuration.GetSection("FakeChatClientOptions")
    .Get<FakeChatClientOptions>() ?? throw new InvalidOperationException("FakeChatClientOptions section is missing.");
  return options;
});

builder.Services.AddChatClient(services =>
{
  FakeChatClientOptions options = services.GetRequiredService<FakeChatClientOptions>();
  FakeChatClient client = new(options);
  return client;
});

WebApplication app = builder.Build();

app.MapScalarApiReference();

app.MapPost("/chat", async (
  [FromBody] ChatRequest request,
  IChatClient chatClient,
  FakeChatClientOptions options,
  CancellationToken cancellationToken) =>
{
  Log.Information("[STARTUP] Fake provider scenario: {Scenario}", app.Services.GetRequiredService<FakeChatClientOptions>().Scenario);

  try
  {
    Log.Information("Scenario: {Scenario}", options.Scenario);

    ChatResponse response = await chatClient.GetResponseAsync(request.Message,
      cancellationToken: cancellationToken);
    Log.Information("[OK] Chat request succeeded: {Answer}", response.Text);

    return Results.Ok(new { answer = response.Text });
  }
  catch (ClientResultException exception)
  {
    Log.Error("[PROVIDER ERROR] Chat request failed - no resilience strategies are configured: {Message}", exception.Message);

    return Results.Problem(
      title: "The request failed - no resilience strategies are configured.",
      detail: exception.Message,
      statusCode: exception.Status > 0 ? exception.Status : StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the unprotected IChatClient.");

app.Run();
