using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;
using Xunit;

namespace Evaluations;

internal static class OpenAIEvaluationClient
{
  public static IChatClient CreateGenerator() => CreateClient(useJudgeModel: false);
  public static IChatClient CreateJudge() => new DefaultTemperatureChatClient(CreateClient(useJudgeModel: true));

  private static IChatClient CreateClient(bool useJudgeModel)
  {
    IConfiguration configuration = new ConfigurationBuilder()
      .AddUserSecrets<RefundEvaluationTests>(optional: true)
      .AddEnvironmentVariables()
      .Build();
    string? apiKey = configuration["OpenAI:ApiKey"];
    string? modelId = useJudgeModel
      ? configuration["OpenAI:EvaluatorModelId"] ?? configuration["OpenAI:ModelId"]
      : configuration["OpenAI:ModelId"];
    Assert.SkipWhen(string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(modelId),
      useJudgeModel
        ? "Set OpenAI:ApiKey and OpenAI:EvaluatorModelId (or OpenAI:ModelId) for the explicit paid judge tests."
        : "Set OpenAI:ApiKey and OpenAI:ModelId for the explicit generated-answer test.");
    TestContext.Current.TestOutputHelper?.WriteLine($"{(useJudgeModel ? "Judge" : "Generator")} model: {modelId}");
    return new OpenAIClient(apiKey!).GetChatClient(modelId!).AsIChatClient();
  }

  private sealed class DefaultTemperatureChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
  {
    public override Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
      // Some reasoning models reject the temperature set by built-in evaluator prompts.
      ChatOptions? compatibleOptions = options?.Clone();
      if (compatibleOptions is not null) compatibleOptions.Temperature = null;
      return base.GetResponseAsync(messages, compatibleOptions, cancellationToken);
    }
  }
}
