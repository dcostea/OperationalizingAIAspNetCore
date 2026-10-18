using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;
using OpenAI;
using ResponseCache;
using Scalar.AspNetCore;
using Serilog;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration));

builder.Services.AddDistributedMemoryCache();

builder.Services.AddChatClient(services =>
{
  IConfiguration configuration = services.GetRequiredService<IConfiguration>();
  IDistributedCache cache = services.GetRequiredService<IDistributedCache>();
  IChatClient chatClient = new OpenAIClient(configuration["OpenAI:ApiKey"]!)
    .GetChatClient(configuration["OpenAI:ModelId"]!)
    .AsIChatClient();

  return chatClient.AsBuilder()
    .UseDistributedCache(new LoggingDistributedCache(cache))
    .Build(services);
});

builder.Services.AddOpenApi();
WebApplication app = builder.Build();

app.MapScalarApiReference();
app.MapOpenApi();

int httpRequestCount = 0;

app.MapPost("/chat", async (
  ChatDomain.ChatRequest request,
  IChatClient chatClient,
  CancellationToken cancellationToken) =>
{
  int httpRequestId = Interlocked.Increment(ref httpRequestCount);
  Console.WriteLine("---");
  Log.Information("[HTTP REQUEST #{HttpRequestId}] {Prompt}", httpRequestId, request.Message);

  ChatResponse response = await chatClient.GetResponseAsync([new(ChatRole.User, request.Message)],
    cancellationToken: cancellationToken);
  Log.Information("[HTTP RESPONSE #{HttpRequestId}] [200 OK] {Answer}",
    httpRequestId, response.Text);

  return Results.Ok(new { answer = response.Text });
})
  .WithName("Chat")
  .WithDescription("Repeat the identical request: the built-in response cache returns the cached ChatResponse and skips OpenAI.")
  .Produces(StatusCodes.Status200OK, contentType: "application/json");

Log.Information("[CHAT CLIENT: OpenAI]");
Log.Information("[RESPONSE CACHE: application-managed; built-in UseDistributedCache with process-local AddDistributedMemoryCache]");

app.Run();
