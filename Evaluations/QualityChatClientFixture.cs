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

    OpenAIClient openAI = new(apiKey);

    JudgeClient = openAI
      .GetChatClient(judgeModelId)
      .AsIChatClient()
      .AsBuilder()
      .ConfigureOptions(options => options.Temperature = null)
      .Build();
  }

  public IChatClient JudgeClient { get; }

  public void Dispose()
  {
    JudgeClient.Dispose();
  }
}
