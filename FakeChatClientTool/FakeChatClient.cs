using Microsoft.Extensions.AI;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace FakeChatClientTool;

public sealed class FakeChatClient(FakeChatClientOptions options) : IChatClient
{
  private readonly Lock _requestWindowLock = new();
  private readonly Lock _tokenWindowLock = new();
  private readonly Stopwatch _requestWindowStopwatch = new();
  private readonly Stopwatch _tokenWindowStopwatch = new();

  private int _totalCalls;
  private int _successfulCalls;
  private int _failedCalls;
  private int _callsInCurrentRequestWindow;
  private int _estimatedTokensInCurrentWindow;
  private int _estimatedInputTokenCount;
  private int _estimatedOutputTokenCount;

  public FakeChatClientScenario Scenario => options.Scenario;

  public FakeChatClientStats GetStats() => new(
    TotalCalls: _totalCalls,
    SuccessfulCalls: _successfulCalls,
    FailedCalls: _failedCalls,
    CallsInCurrentRequestWindow: _callsInCurrentRequestWindow,
    EstimatedTokensInCurrentWindow: _estimatedTokensInCurrentWindow,
    EstimatedInputTokenCount: _estimatedInputTokenCount,
    EstimatedOutputTokenCount: _estimatedOutputTokenCount);

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? chatOptions = null,
    CancellationToken cancellationToken = default)
  {
    string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
    int providerCallNumber = Interlocked.Increment(ref _totalCalls);

    try
    {
      // Echo the prompt to provide a deterministic baseline response that scenarios can modify.
      string answer = userPrompt;

      int estimatedInputTokenCount = EstimateTokens(userPrompt);
      int estimatedOutputTokenCount = EstimateTokens(answer);
      int estimatedTotalTokenCount = estimatedInputTokenCount + estimatedOutputTokenCount;

      await ApplyScenarioAsync(providerCallNumber, estimatedTotalTokenCount, cancellationToken);

      ChatFinishReason finishReason = ChatFinishReason.Stop;

      if (chatOptions?.MaxOutputTokens is int maxOutputTokens)
      {
        int maximumOutputCharacters = maxOutputTokens * 4;
        if (answer.Length > maximumOutputCharacters)
        {
          answer = answer[..maximumOutputCharacters];
          estimatedOutputTokenCount = EstimateTokens(answer);
          estimatedTotalTokenCount = estimatedInputTokenCount + estimatedOutputTokenCount;
          finishReason = ChatFinishReason.Length;
        }
      }

      // Simulate the provider stopping early because it hit its max-output-tokens limit:
      // the answer is cut short and the finish reason reflects the truncation instead of Stop.
      if (options.Scenario == FakeChatClientScenario.TruncatedResponse &&
          answer.Length > options.TruncatedResponseCharacterLimit)
      {
        answer = answer[..options.TruncatedResponseCharacterLimit];
        estimatedOutputTokenCount = EstimateTokens(answer);
        estimatedTotalTokenCount = estimatedInputTokenCount + estimatedOutputTokenCount;
        finishReason = ChatFinishReason.Length;
      }
      else if (options.Scenario == FakeChatClientScenario.ContentFilteredResponse)
      {
        answer = string.Empty;
        estimatedOutputTokenCount = 0;
        estimatedTotalTokenCount = estimatedInputTokenCount;
        finishReason = ChatFinishReason.ContentFilter;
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

      Interlocked.Increment(ref _successfulCalls);
      return response;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      throw;
    }
    catch
    {
      Interlocked.Increment(ref _failedCalls);
      throw;
    }
  }

  public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? chatOptions = null,
    [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    ChatResponse response = await GetResponseAsync(messages, chatOptions, cancellationToken);

    const int ChunkSize = 8;
    for (int offset = 0; offset < response.Text.Length; offset += ChunkSize)
    {
      int length = Math.Min(ChunkSize, response.Text.Length - offset);
      string chunk = response.Text.Substring(offset, length);
      yield return new ChatResponseUpdate(ChatRole.Assistant, chunk);

      if (options.StreamingChunkDelayMs > 0 && offset + length < response.Text.Length)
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

  public void Dispose() { }

  private async Task ApplyScenarioAsync(
    int providerCallNumber,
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
          throw new FakeClientResultException(
            "Error while processing random request.",
            500);
        }
        break;

      // Simulate a cyclic server error that fails on most calls but succeeds every
      // CyclicInterval-th one, allowing the circuit to eventually recover.
      case FakeChatClientScenario.CyclicServerError:
        // Fails on most calls but succeeds every CyclicInterval-th one, so the circuit
        // can eventually recover: CLOSED → OPEN → HALF-OPEN → CLOSED when the probe lands on a success.
        if (providerCallNumber % options.CyclicInterval != 0)
        {
          throw new FakeClientResultException(
            "Error while processing cyclic request.",
            500);
        }
        break;

      // Simulate a request rate limit error that occurs when the number of requests in the current
      // evaluation window exceeds the configured limit.
      case FakeChatClientScenario.RequestRateLimited:
        if (ShouldRateLimitRequest())
        {
          throw new FakeClientResultException(
            $"Rate limit reached for requests. Limit: {options.RequestPermitLimit} requests per {options.EffectiveRequestWindow} window.",
            429);
        }
        break;

      // Simulate a token rate limit error that occurs when the total estimated tokens for the
      // request exceed the configured token limit within the evaluation window.
      case FakeChatClientScenario.TokenRateLimited:
        if (ShouldRateLimitTokens(totalEstimatedTokensForRequest))
        {
          int projectedEstimatedTokensInCurrentWindow =
            _estimatedTokensInCurrentWindow + totalEstimatedTokensForRequest;
          throw new FakeClientResultException(
            $"Limit: {options.TokenLimit}; current: {_estimatedTokensInCurrentWindow}; requested: {totalEstimatedTokensForRequest}; projected: {projectedEstimatedTokensInCurrentWindow}.",
            429);
        }
        break;

      // Simulate an insufficient quota error that occurs when the user has exceeded their current quota.
      case FakeChatClientScenario.InsufficientQuota:
        throw new FakeClientResultException(
          "You exceeded your current quota. Please check your plan and billing details.",
          429,
          "insufficient_quota");

      // Simulate a service unavailable error that occurs when the provider is overloaded and cannot process the request.
      case FakeChatClientScenario.ServiceUnavailable:
        throw new FakeClientResultException(
          "The engine is currently overloaded. Please try again later.",
          503);

      // Simulate a truncated response (FinishReason = Length). Unlike the other scenarios above,
      // this is a successful HTTP call, so no exception is thrown here; GetResponseAsync applies
      // the truncation and finish reason after this method returns.
      case FakeChatClientScenario.TruncatedResponse:
        break;

      // Simulate a successful response whose generated content was omitted by the provider's
      // safety filters. This is not a transient API failure and should not be retried.
      case FakeChatClientScenario.ContentFilteredResponse:
        break;
    }
  }

  private bool ShouldRateLimitRequest()
  {
    lock (_requestWindowLock)
    {
      if (!_requestWindowStopwatch.IsRunning)
      {
        _requestWindowStopwatch.Start();
      }
      else if (_requestWindowStopwatch.Elapsed >= options.EffectiveRequestWindow)
      {
        _requestWindowStopwatch.Restart();
        _callsInCurrentRequestWindow = 0;
      }

      _callsInCurrentRequestWindow++;

      return options.RequestPermitLimit > 0 && _callsInCurrentRequestWindow > options.RequestPermitLimit;
    }
  }

  private bool ShouldRateLimitTokens(int totalEstimatedTokensForRequest)
  {
    lock (_tokenWindowLock)
    {
      if (!_tokenWindowStopwatch.IsRunning)
      {
        _tokenWindowStopwatch.Start();
      }
      else if (_tokenWindowStopwatch.Elapsed >= options.EffectiveTokenEvaluationWindow)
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

  private async Task SimulateBaselineLatencyAsync(CancellationToken cancellationToken)
  {
    if (options.LatencyMs > 0)
    {
      await Task.Delay(TimeSpan.FromMilliseconds(options.LatencyMs), cancellationToken);
    }
  }

  private static int EstimateTokens(string text)
  {
    if (string.IsNullOrWhiteSpace(text)) return 0;

    return Math.Max(1, text.Length / 4);
  }
}
