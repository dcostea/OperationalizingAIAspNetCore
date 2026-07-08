using Microsoft.Extensions.AI;
using System.ClientModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace FakeChatClientKit;

public sealed class FakeChatClient(FakeChatClientOptions options) : IChatClient
{
  private readonly Lock _requestWindowLock = new();
  private readonly Lock _tokenWindowLock = new();
  private readonly Stopwatch _requestWindowStopwatch = Stopwatch.StartNew();
  private readonly Stopwatch _tokenWindowStopwatch = Stopwatch.StartNew();

  private int _totalCalls;
  private int _successfulCalls;
  private int _requestRateLimitedCalls;
  private int _tokenRateLimitedCalls;
  private int _transientServerErrorCalls;
  private int _nonTransientErrorCalls;
  private int _requestsInCurrentWindow;
  private int _estimatedTokensInCurrentWindow;
  private int _estimatedPromptTokens;
  private int _estimatedCompletionTokens;
  private int _inFlight;

  public FakeChatClientStats GetStats() => new(
    TotalCalls: _totalCalls,
    SuccessfulCalls: _successfulCalls,
    RequestRateLimitedCalls: _requestRateLimitedCalls,
    TokenRateLimitedCalls: _tokenRateLimitedCalls,
    TransientServerErrorCalls: _transientServerErrorCalls,
    NonTransientErrorCalls: _nonTransientErrorCalls,
    RequestsInCurrentWindow: _requestsInCurrentWindow,
    EstimatedTokensInCurrentWindow: _estimatedTokensInCurrentWindow,
    EstimatedPromptTokens: _estimatedPromptTokens,
    EstimatedCompletionTokens: _estimatedCompletionTokens,
    InFlight: _inFlight);

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? chatOptions = null,
    CancellationToken cancellationToken = default)
  {
    string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
    int requestNumber = Interlocked.Increment(ref _totalCalls);
    Interlocked.Increment(ref _inFlight);

    try
    {
      int estimatedPromptTokens = EstimateTokens(userPrompt);
      string answer = string.Format(options.DefaultAssistantResponseTemplate, userPrompt, requestNumber);
      int estimatedCompletionTokens = EstimateTokens(answer);
      int totalEstimatedTokensForRequest = estimatedPromptTokens + estimatedCompletionTokens;

      await ApplyScenarioAsync(requestNumber, totalEstimatedTokensForRequest, cancellationToken);

      Interlocked.Add(ref _estimatedPromptTokens, estimatedPromptTokens);
      Interlocked.Add(ref _estimatedCompletionTokens, estimatedCompletionTokens);
      Interlocked.Increment(ref _successfulCalls);

      return new ChatResponse(new ChatMessage(ChatRole.Assistant, answer));
    }
    finally
    {
      Interlocked.Decrement(ref _inFlight);
    }
  }

  public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
    yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
  }

  public object? GetService(Type serviceType, object? serviceKey = null) => null;

  public void Dispose()
  {
  }

  private async Task SimulateBaselineLatencyAsync(CancellationToken cancellationToken)
  {
    if (options.LatencyMs > 0)
    {
      await Task.Delay(TimeSpan.FromMilliseconds(options.LatencyMs), cancellationToken);
    }
  }

  private async Task ApplyScenarioAsync(
    int requestNumber,
    int totalEstimatedTokensForRequest,
    CancellationToken cancellationToken)
  {
    switch (options.Scenario)
    {
      case FakeChatClientScenario.None:
        await SimulateBaselineLatencyAsync(cancellationToken);
        break;

      case FakeChatClientScenario.RequestRateLimited:
        await SimulateBaselineLatencyAsync(cancellationToken);
        if (ShouldRateLimitRequest())
        {
          Interlocked.Increment(ref _requestRateLimitedCalls);
          throw CreateProviderException(
            statusCode: 429,
            reasonPhrase: "Too Many Requests",
            message: $"Simulated provider request-rate 429 for request {requestNumber}. Too many requests were sent in the current {options.RequestEvaluationWindowSeconds}-second evaluation window.");
        }
        break;

      case FakeChatClientScenario.TokenRateLimited:
        await SimulateBaselineLatencyAsync(cancellationToken);
        if (ShouldRateLimitTokens(totalEstimatedTokensForRequest))
        {
          Interlocked.Increment(ref _tokenRateLimitedCalls);
          int projectedEstimatedTokensInCurrentWindow = _estimatedTokensInCurrentWindow + totalEstimatedTokensForRequest;
          throw CreateProviderException(
            statusCode: 429,
            reasonPhrase: "Too Many Requests",
            message: $"Simulated provider token-rate 429 for request {requestNumber}. The current request needed about {totalEstimatedTokensForRequest} tokens, the {options.EffectiveTokenEvaluationWindow.TotalSeconds:0}-second window already held about {_estimatedTokensInCurrentWindow} tokens, and the projected total {projectedEstimatedTokensInCurrentWindow} exceeded token limit {options.TokenLimit}.");
        }
        break;

      case FakeChatClientScenario.SlowResponse:
        if (options.FailureProbability > 0 && Random.Shared.NextDouble() >= options.FailureProbability)
        {
          await SimulateBaselineLatencyAsync(cancellationToken);
          return;
        }
        await Task.Delay(TimeSpan.FromMilliseconds(options.SlowLatencyMs), cancellationToken);
        break;

      case FakeChatClientScenario.TransientServerError:
        await SimulateBaselineLatencyAsync(cancellationToken);
        Interlocked.Increment(ref _transientServerErrorCalls);
        throw CreateProviderException(
          statusCode: 500,
          reasonPhrase: "Internal Server Error",
          message: $"Simulated provider 500 Internal Server Error for request {requestNumber}.");

      case FakeChatClientScenario.NonTransientError:
        await SimulateBaselineLatencyAsync(cancellationToken);
        Interlocked.Increment(ref _nonTransientErrorCalls);
        throw CreateProviderException(
          statusCode: 400,
          reasonPhrase: "Bad Request",
          message: $"Simulated provider 400 Bad Request for request {requestNumber}.");

      case FakeChatClientScenario.IntermittentServerError:
        await SimulateBaselineLatencyAsync(cancellationToken);
        // Fails on most calls but succeeds every 4th one, so the circuit can eventually
        // recover: CLOSED → OPEN → HALF-OPEN → CLOSED when the probe lands on a success.
        if (requestNumber % 4 != 0)
        {
          Interlocked.Increment(ref _transientServerErrorCalls);
          throw CreateProviderException(
            statusCode: 500,
            reasonPhrase: "Internal Server Error",
            message: $"Simulated provider 500 Internal Server Error for request {requestNumber}.");
        }
        break;

      case FakeChatClientScenario.RandomServerError:
        await SimulateBaselineLatencyAsync(cancellationToken);
        if (Random.Shared.NextDouble() < options.FailureProbability)
        {
          Interlocked.Increment(ref _transientServerErrorCalls);
          throw CreateProviderException(
            statusCode: 500,
            reasonPhrase: "Internal Server Error",
            message: $"Simulated provider 500 Internal Server Error for request {requestNumber}.");
        }
        break;
    }
  }

  /// <summary>
  /// Builds a <see cref="ClientResultException"/> that mirrors what the real OpenAI SDK throws
  /// on a failed request, keeping the fake provider's failure shape realistic instead of relying
  /// on a transport-level exception the real client never surfaces to callers.
  /// </summary>
  private static ClientResultException CreateProviderException(int statusCode, string reasonPhrase, string message) =>
    new(message, new FakePipelineResponse(statusCode, reasonPhrase));

  private bool ShouldRateLimitRequest()
  {
    lock (_requestWindowLock)
    {
      if (_requestWindowStopwatch.Elapsed >= TimeSpan.FromSeconds(options.RequestEvaluationWindowSeconds))
      {
        _requestWindowStopwatch.Restart();
        _requestsInCurrentWindow = 0;
      }

      _requestsInCurrentWindow++;

      int requestLimitForWindow = Math.Max(
        1,
        (int)Math.Floor(options.RequestLimitPerMinute * (options.RequestEvaluationWindowSeconds / 60d)));

      return options.RequestLimitPerMinute > 0 && _requestsInCurrentWindow > requestLimitForWindow;
    }
  }

  private bool ShouldRateLimitTokens(int totalEstimatedTokensForRequest)
  {
    lock (_tokenWindowLock)
    {
      if (_tokenWindowStopwatch.Elapsed >= options.EffectiveTokenEvaluationWindow)
      {
        _tokenWindowStopwatch.Restart();
        _estimatedTokensInCurrentWindow = 0;
      }

      if (options.TokenLimit > 0 && _estimatedTokensInCurrentWindow + totalEstimatedTokensForRequest > options.TokenLimit)
      {
        return true;
      }

      _estimatedTokensInCurrentWindow += totalEstimatedTokensForRequest;
      return false;
    }
  }

  private static int EstimateTokens(string text)
  {
    if (string.IsNullOrWhiteSpace(text))
    {
      return 0;
    }

    return Math.Max(1, text.Length / 4);
  }
}
