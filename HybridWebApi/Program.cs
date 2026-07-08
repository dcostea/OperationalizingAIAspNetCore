using HybridWebApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using OpenAI;
using Scalar.AspNetCore;
using Serilog;
using System.ClientModel;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

// No resilience pipeline — the raw OpenAI-backed IChatClient is exposed directly as IChatClient,
// so every provider fault reaches the caller unfiltered.
builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  string model = configuration["OpenAI:ModelId"] ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
  string apiKey = configuration["OpenAI:ApiKey"] ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

  return new OpenAIClient(apiKey)
    .GetChatClient(model)
    .AsIChatClient().AsBuilder()
    // middleware
    .Build();
}); 

WebApplication app = builder.Build();

app.MapScalarApiReference();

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

    return Results.Ok(new { answer = response.Text });
  }
  catch (ClientResultException exception)
  {
    Log.Error("[PROVIDER ERROR] Chat request failed - no resilience strategies are configured: {Message}", exception.Message);

    // The provider fault reaches the caller unfiltered — there is no resilience pipeline.
    return Results.Problem(
      title: "The request failed - no resilience strategies are configured.",
      detail: exception.Message,
      statusCode: exception.Status > 0 ? exception.Status : StatusCodes.Status500InternalServerError);
  }
})
  .WithName("Chat")
  .WithSummary("Send a prompt to the unprotected IChatClient.");

app.Run();
