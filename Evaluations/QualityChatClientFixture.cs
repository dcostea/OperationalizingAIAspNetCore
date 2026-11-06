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
    string? judgeModelId = configuration["OpenAI:JudgeModelId"];
    string? generationModelId = configuration["OpenAI:ModelId"];

    OpenAIClient openAI = new(apiKey);

    ChatClient = openAI
      .GetChatClient(string.IsNullOrWhiteSpace(generationModelId) ? judgeModelId : generationModelId)
      .AsIChatClient();

    JudgeClient = openAI
      .GetChatClient(judgeModelId)
      .AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();
  }

  public IChatClient ChatClient { get; }
  public IChatClient JudgeClient { get; }

  public void Dispose()
  {
    ChatClient.Dispose();
    JudgeClient.Dispose();
  }
}
