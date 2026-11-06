using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;

namespace Evaluations;

public sealed class QualityChatClientFixture : IDisposable
{
  public QualityChatClientFixture()
  {
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<QualityEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = configuration["OpenAI:ModelId"];
    ChatClient = new OpenAIClient(apiKey)
      .GetChatClient(modelId)
      .AsIChatClient();
  }

  public IChatClient ChatClient { get; }

  public void Dispose() => ChatClient.Dispose();
}
