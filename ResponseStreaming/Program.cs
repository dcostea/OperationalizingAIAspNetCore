using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Extensions.AI;
using OpenAI;
using System.Runtime.CompilerServices;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

string model = builder.Configuration["OpenAI:ModelId"]
  ?? throw new InvalidOperationException("OpenAI:ModelId configuration is missing.");
string apiKey = builder.Configuration["OpenAI:ApiKey"]
  ?? throw new InvalidOperationException("OpenAI:ApiKey configuration is missing.");

AIAgent motorsAgent = new OpenAIClient(apiKey)
  .GetChatClient(model)
  .AsIChatClient()
  .AsAIAgent("""
    ## PERSONA
    You are the Motors Agent

    ## ACTIONS
    Break down the route into basic movements such as forward, backward, turn left, turn right, or stop

    ## OUTPUT TEMPLATE
    Respond with the moves and their parameters (angle or distance), and provide additional explanations.
    """,
    "MotorsAgent");

builder.AddAIAgent("MotorsAgent", (_, _) => motorsAgent);

WebApplication app = builder.Build();
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/stream", (
  string message,
  [FromKeyedServices("MotorsAgent")] AIAgent agent,
  CancellationToken cancellationToken) =>
{
  async IAsyncEnumerable<string> StreamTextAsync([EnumeratorCancellation] CancellationToken ct)
  {
    await foreach (AgentResponseUpdate update in agent.RunStreamingAsync(message, cancellationToken: ct))
    {
      if (!string.IsNullOrEmpty(update.Text))
        yield return update.Text;
    }
  }

  return TypedResults.ServerSentEvents(StreamTextAsync(cancellationToken));
});

app.Run();

/*
 [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
 curl.exe -N "https://localhost:7000/stream?message=Safety%20clearance%20granted.%20You%20have%20a%20tree%20in%20front%20of%20you,%20avoid%20it%20and%20resume%20the%20path." | ForEach-Object { $_ -replace '^data: ', '' }
*/