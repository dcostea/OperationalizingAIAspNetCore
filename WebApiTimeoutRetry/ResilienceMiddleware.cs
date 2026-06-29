using Microsoft.Extensions.AI;
using System.Net;

namespace WebApiTimeoutRetry;

/// <summary>
/// Pure delegate middleware strategies for IChatClient resilience.
///
/// Pattern: Use(Func&lt;messages, options, innerClient, ct, Task&lt;ChatResponse&gt;&gt;, null)
///
/// Each method directly implements the delegate signature — passed as a method group,
/// the same pattern as ChatClientResponses.EnforceTokenBudget.
///
/// Pipeline order when composed via .AsBuilder().Use() (first registered = outermost):
///   Retry   — retries transient faults with exponential back-off
///   Timeout — bounds each individual primary-provider call
/// </summary>
public class ResilienceMiddleware(IServiceProvider services)
{
  private readonly ResilientChatClientOptions _options =
    services.GetRequiredService<ResilientChatClientOptions>();
  private readonly ILoggerFactory _loggerFactory =
    services.GetRequiredService<ILoggerFactory>();

  // ----------------------------------------------------------------------------
  // Timeout
  // ----------------------------------------------------------------------------
  public async Task<ChatResponse> Timeout(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ILogger logger = _loggerFactory.CreateLogger("Resilience.Timeout");
    using CancellationTokenSource cts =
      CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    cts.CancelAfter(_options.AttemptTimeout);

    try
    {
      return await innerClient.GetResponseAsync(messages, options, cts.Token);
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
      logger.LogError("[TIMEOUT] Timeout fired after {Timeout}.", _options.AttemptTimeout);
      throw new TimeoutException($"The request timed out after {_options.AttemptTimeout}.");
    }
  }

  // ----------------------------------------------------------------------------
  // Retry
  // ----------------------------------------------------------------------------
  public async Task<ChatResponse> Retry(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ILogger logger = _loggerFactory.CreateLogger("Resilience.Retry");
    int attempt = 0;
    while (true)
    {
      try
      {
        return await innerClient.GetResponseAsync(messages, options, cancellationToken);
      }
      catch (Exception ex) when (
        IsTransient(ex) &&
        attempt < _options.MaxRetryAttempts &&
        !cancellationToken.IsCancellationRequested)
      {
        attempt++;
        TimeSpan delay = TimeSpan
          .FromMilliseconds(_options.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
        logger.LogWarning(
          "[RETRY] Attempt #{Attempt} scheduled. Delay: {DelayMs}ms. Reason: {Exception}",
          attempt, Math.Round(delay.TotalMilliseconds), ex.GetType().Name);
        await Task.Delay(delay, cancellationToken);
      }
    }
  }

  // ----------------------------------------------------------------------------
  // Private helpers
  // ----------------------------------------------------------------------------

  private static bool IsTransient(Exception ex)
    => ex is TimeoutException
    || ex is HttpRequestException { StatusCode: null or HttpStatusCode.TooManyRequests }
    || ex is HttpRequestException http && (int)http.StatusCode! >= 500;
}
