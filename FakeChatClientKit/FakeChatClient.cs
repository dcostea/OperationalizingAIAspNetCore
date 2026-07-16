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
  private int _requestsInCurrentWindow;
  private int _estimatedTokensInCurrentWindow;
  private int _estimatedInputTokenCount;
  private int _estimatedOutputTokenCount;

  public FakeChatClientScenario Scenario => options.Scenario;

  public FakeChatClientStats GetStats() => new(
    TotalCalls: _totalCalls,
    RequestsInCurrentWindow: _requestsInCurrentWindow,
    EstimatedTokensInCurrentWindow: _estimatedTokensInCurrentWindow,
    EstimatedInputTokenCount: _estimatedInputTokenCount,
    EstimatedOutputTokenCount: _estimatedOutputTokenCount);

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? chatOptions = null,
    CancellationToken cancellationToken = default)
  {
    string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
    int requestNumber = Interlocked.Increment(ref _totalCalls);

    int estimatedInputTokenCount = EstimateTokens(userPrompt);
    string answer = string.Format(options.ResponseTemplate, userPrompt, requestNumber);
    int estimatedOutputTokenCount = EstimateTokens(answer);
    int estimatedTotalTokenCount = estimatedInputTokenCount + estimatedOutputTokenCount;

    await ApplyScenarioAsync(requestNumber, estimatedTotalTokenCount, cancellationToken);

    ChatFinishReason finishReason = ChatFinishReason.Stop;

    // Simulate the provider stopping early because it hit its max-output-tokens limit:
    // the answer is cut short and the finish reason reflects the truncation instead of Stop.
    if (options.Scenario == FakeChatClientScenario.TruncatedResponse)
    {
      answer = answer[..Math.Min(answer.Length, options.TruncatedResponseCharacterLimit)];
      estimatedOutputTokenCount = EstimateTokens(answer);
      estimatedTotalTokenCount = estimatedInputTokenCount + estimatedOutputTokenCount;
      finishReason = ChatFinishReason.Length;
    }

    Interlocked.Add(ref _estimatedInputTokenCount, estimatedInputTokenCount);
    Interlocked.Add(ref _estimatedOutputTokenCount, estimatedOutputTokenCount);

    ChatResponse response = new(new ChatMessage(ChatRole.Assistant, answer))
    {
      FinishReason = finishReason,
      Usage = new UsageDetails 
      {
        InputTokenCount = estimatedInputTokenCount, 
        OutputTokenCount = estimatedOutputTokenCount,
        TotalTokenCount = estimatedTotalTokenCount,
      },
    };

    return response;
  }

  public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? chatOptions = null,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    ChatResponse response = await GetResponseAsync(messages, chatOptions, cancellationToken);

    string[] words = response.Text.Split([' ', ',', '.', '!', '?'], StringSplitOptions.None);
    for (int i = 0; i < words.Length; i++)
    {
      string chunk = i == 0 ? words[i] : $" {words[i]}";
      yield return new ChatResponseUpdate(ChatRole.Assistant, chunk);

      if (options.StreamingChunkDelayMs > 0 && i < words.Length - 1)
      {
        await Task.Delay(TimeSpan.FromMilliseconds(options.StreamingChunkDelayMs), cancellationToken);
      }
    }

    yield return new ChatResponseUpdate(ChatRole.Assistant, string.Empty)
    {
      FinishReason = response.FinishReason,
    };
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
    await SimulateBaselineLatencyAsync(cancellationToken);

    switch (options.Scenario)
    {
      // No special behavior, just return the default response after the baseline latency.
      case FakeChatClientScenario.None:
        break;

      // Simulate a slow response that exceeds the timeout threshold of the caller, triggering
      // a timeout exception.
      case FakeChatClientScenario.SlowResponse:
        await Task.Delay(TimeSpan.FromMilliseconds(options.SlowLatencyMs), cancellationToken);
        break;

      // Simulate a random server error that occurs with a certain probability, causing the request
      // to fail with a 500 Internal Server Error.
      case FakeChatClientScenario.RandomServerError:
        if (Random.Shared.NextDouble() < options.Randomness)
        {
          throw CreateProviderException(
            status: 500,
            message: $"500 Internal Server Error using RANDOM SERVER ERROR for request {requestNumber}.");
        }
        break;

      // Simulate a cyclic server error that fails on most calls but succeeds every
      // CyclicInterval-th one, allowing the circuit to eventually recover.
      case FakeChatClientScenario.CyclicServerError:
        // Fails on most calls but succeeds every CyclicInterval-th one, so the circuit
        // can eventually recover: CLOSED → OPEN → HALF-OPEN → CLOSED when the probe lands on a success.
        if (requestNumber % options.CyclicInterval != 0)
        {
          throw CreateProviderException(
            status: 500,
            message: $"500 Internal Server Error using CYCLIC SERVER ERROR for request {requestNumber}.");
        }
        break;

      // Simulate a request rate limit error that occurs when the number of requests in the current
      // evaluation window exceeds the configured limit.
      case FakeChatClientScenario.RequestRateLimited:
        if (ShouldRateLimitRequest())
        {
          throw CreateProviderException(
            status: 429,
            message: $"429 Too Many Requests Error using REQUEST RATE LIMITED for request {requestNumber}. Too many requests were sent in the current {options.RequestEvaluationWindowSeconds}-second evaluation window.");
        }
        break;

      // Simulate a token rate limit error that occurs when the total estimated tokens for the
      // request exceed the configured token limit within the evaluation window.
      case FakeChatClientScenario.TokenRateLimited:
        if (ShouldRateLimitTokens(totalEstimatedTokensForRequest))
        {
          int projectedEstimatedTokensInCurrentWindow = _estimatedTokensInCurrentWindow + totalEstimatedTokensForRequest;
          throw CreateProviderException(
            status: 429,
            message: $"429 Too Many Requests Error using TOKEN RATE LIMITED for request {requestNumber}. The current request needed about {totalEstimatedTokensForRequest} tokens, the {options.EffectiveTokenEvaluationWindow.TotalSeconds:0}-second window already held about {_estimatedTokensInCurrentWindow} tokens, and the projected total {projectedEstimatedTokensInCurrentWindow} exceeded token limit {options.TokenLimit}.");
        }
        break;

      // Simulate a truncated response (FinishReason = Length). Unlike the other scenarios above,
      // this is a successful HTTP call, so no exception is thrown here; GetResponseAsync applies
      // the truncation and finish reason after this method returns.
      case FakeChatClientScenario.TruncatedResponse:
        break;

      // Simulate a connection drop or network failure that occurs before receiving any HTTP response.
      case FakeChatClientScenario.NoResponse:
        // Simulate a connection drop or network failure that occurs before receiving any HTTP response.
        // This represents scenarios like: connection reset, DNS failure, socket timeout at OS level.
        // Status 0 per IsTransient: exception.Status == 0
        throw CreateProviderException(
          status: 0,
          message: $"Simulated network failure using NO RESPONSE for request {requestNumber}. Connection was dropped or reset before receiving a response.");
    }
  }

  /// <summary>
  /// Builds a <see cref="ClientResultException"/> that mirrors what the real OpenAI SDK throws
  /// on a failed request, keeping the fake provider's failure shape realistic instead of relying
  /// on a transport-level exception the real client never surfaces to callers.
  /// </summary>
  private static ClientResultException CreateProviderException(int status, string message) => 
    new FakeClientResultException(message, status);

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

      int requestLimitForWindow = Math.Max(1,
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
    if (string.IsNullOrWhiteSpace(text)) return 0;

    return Math.Max(1, text.Length / 4);
  }
}
