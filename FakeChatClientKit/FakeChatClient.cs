using Microsoft.Extensions.AI;
using System.Diagnostics;
using System.Net;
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
  private int _maxObservedConcurrency;

  public FakeChatClientStats GetStats() => new()
  {
    TotalCalls = _totalCalls,
    SuccessfulCalls = _successfulCalls,
    RequestRateLimitedCalls = _requestRateLimitedCalls,
    TokenRateLimitedCalls = _tokenRateLimitedCalls,
    TransientServerErrorCalls = _transientServerErrorCalls,
    NonTransientErrorCalls = _nonTransientErrorCalls,
    RequestsInCurrentWindow = _requestsInCurrentWindow,
    EstimatedTokensInCurrentWindow = _estimatedTokensInCurrentWindow,
    EstimatedPromptTokens = _estimatedPromptTokens,
    EstimatedCompletionTokens = _estimatedCompletionTokens,
    InFlight = _inFlight,
    MaxObservedConcurrency = _maxObservedConcurrency
  };

  public async Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    string userPrompt = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
    int requestNumber = Interlocked.Increment(ref _totalCalls);
    int inFlight = Interlocked.Increment(ref _inFlight);

    UpdateMaxObservedConcurrency(inFlight);

    try
    {
      await SimulateLatencyAsync(cancellationToken);

      int estimatedPromptTokens = EstimateTokens(userPrompt);
      string answer = CreateAnswer(userPrompt, requestNumber);
      int estimatedCompletionTokens = EstimateTokens(answer);
      int totalEstimatedTokensForRequest = estimatedPromptTokens + estimatedCompletionTokens;

      ThrowIfScenarioRequiresFailure(requestNumber, totalEstimatedTokensForRequest);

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

  private async Task SimulateLatencyAsync(CancellationToken cancellationToken)
  {
    if (options.Scenario == FakeChatClientScenario.SlowResponse
        && options.FailureProbability > 0
        && Random.Shared.NextDouble() >= options.FailureProbability)
    {
      // Fast path: this request is not slow.
      return;
    }

    int delayMs = options.Scenario == FakeChatClientScenario.SlowResponse && options.LatencyMs == 0
      ? 10_000
      : options.LatencyMs;

    if (delayMs > 0)
    {
      await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken);
    }
  }

  private void ThrowIfScenarioRequiresFailure(int requestNumber, int totalEstimatedTokensForRequest)
  {
    switch (options.Scenario)
    {
      case FakeChatClientScenario.RequestRateLimited when ShouldRateLimitRequest(requestNumber):
        Interlocked.Increment(ref _requestRateLimitedCalls);
        throw new HttpRequestException(
          $"Simulated provider request-rate 429 for request {requestNumber}. Too many requests were sent in the current {options.RequestEvaluationWindowSeconds}-second evaluation window.",
          inner: null,
          statusCode: HttpStatusCode.TooManyRequests);

      case FakeChatClientScenario.TokenRateLimited when ShouldRateLimitTokens(totalEstimatedTokensForRequest):
        Interlocked.Increment(ref _tokenRateLimitedCalls);
        int projectedEstimatedTokensInCurrentWindow = _estimatedTokensInCurrentWindow + totalEstimatedTokensForRequest;
        throw new HttpRequestException(
          $"Simulated provider token-rate 429 for request {requestNumber}. The current request needed about {totalEstimatedTokensForRequest} tokens, the 60-second window already held about {_estimatedTokensInCurrentWindow} tokens, and the projected total {projectedEstimatedTokensInCurrentWindow} exceeded token limit {options.TokenLimit}.",
          inner: null,
          statusCode: HttpStatusCode.TooManyRequests);

      case FakeChatClientScenario.TransientServerError:
        Interlocked.Increment(ref _transientServerErrorCalls);
        throw new HttpRequestException(
          $"Simulated provider 500 Internal Server Error for request {requestNumber}.",
          inner: null,
          statusCode: HttpStatusCode.InternalServerError);

      case FakeChatClientScenario.IntermittentServerError:
        // Fails on most calls but succeeds every 4th one, so the circuit can eventually
        // recover: CLOSED → OPEN → HALF-OPEN → CLOSED when the probe lands on a success.
        if (requestNumber % 4 != 0)
        {
          Interlocked.Increment(ref _transientServerErrorCalls);
          throw new HttpRequestException(
            $"Simulated provider 500 Internal Server Error for request {requestNumber}.",
            inner: null,
            statusCode: HttpStatusCode.InternalServerError);
        }
        break;

      case FakeChatClientScenario.RandomServerError:
        if (Random.Shared.NextDouble() < options.FailureProbability)
        {
          Interlocked.Increment(ref _transientServerErrorCalls);
          throw new HttpRequestException(
            $"Simulated provider 500 Internal Server Error for request {requestNumber}.",
            inner: null,
            statusCode: HttpStatusCode.InternalServerError);
        }
        break;

      case FakeChatClientScenario.NonTransientError:
        Interlocked.Increment(ref _nonTransientErrorCalls);
        throw new HttpRequestException(
          $"Simulated provider 400 Bad Request for request {requestNumber}.",
          inner: null,
          statusCode: HttpStatusCode.BadRequest);
    }
  }

  private string CreateAnswer(string userPrompt, int requestNumber)
  {
    return string.Format(options.DefaultAssistantResponseTemplate, userPrompt, requestNumber);
  }

  private bool ShouldRateLimitRequest(int requestNumber)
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
      if (_tokenWindowStopwatch.Elapsed >= TimeSpan.FromSeconds(60))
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

  private void UpdateMaxObservedConcurrency(int inFlight)
  {
    int currentMaxObservedConcurrency;
    do
    {
      currentMaxObservedConcurrency = _maxObservedConcurrency;
      if (inFlight <= currentMaxObservedConcurrency)
      {
        break;
      }
    }
    while (Interlocked.CompareExchange(ref _maxObservedConcurrency, inFlight, currentMaxObservedConcurrency) != currentMaxObservedConcurrency);
  }
}
