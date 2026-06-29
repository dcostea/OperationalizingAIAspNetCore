using Microsoft.Extensions.AI;

namespace WebApiTimeout;

/// <summary>
/// Pure delegate middleware strategies for IChatClient resilience.
///
/// Pattern: Use(Func&lt;messages, options, innerClient, ct, Task&lt;ChatResponse&gt;&gt;, null)
///
/// Each method directly implements the delegate signature — passed as a method group,
/// the same pattern as ChatClientResponses.EnforceTokenBudget.
///
/// Pipeline order when composed via .AsBuilder().Use() (first registered = outermost):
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
}
