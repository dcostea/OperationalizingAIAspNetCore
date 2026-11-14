using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Timeout;

namespace ResiliencyMiddleware;

/// <summary>
/// The pipeline is built ONCE when UseTimeout is called and captured by the middleware
/// closure, so every request flows through the same strategy instance.
/// </summary>
public static class TimeoutExtensions
{
  /// <summary>
  /// Adds a timeout policy to chat response calls.
  /// </summary>
  /// <remarks>The timeout policy applies to non-streaming response calls.</remarks>
  /// <param name="builder">The chat client builder to configure.</param>
  /// <param name="timeout">The maximum duration allowed for a provider response attempt.</param>
  /// <param name="logger">The optional logger used to record timeout warnings.</param>
  /// <returns>The chat client builder with the timeout policy configured.</returns>
  /// <exception cref="TimeoutRejectedException">The provider response attempt exceeds the specified timeout.</exception>

  public static ChatClientBuilder UseTimeout(
    this ChatClientBuilder builder, 
    TimeSpan timeout, 
    ILogger? logger = null)
  {
    string timeoutMessage = $"Provider attempt timed out after {timeout.TotalSeconds:0.###} s.";
    ResiliencePipeline<ChatResponse> pipeline = new ResiliencePipelineBuilder<ChatResponse>()
      .AddTimeout(new TimeoutStrategyOptions
      {
        Timeout = timeout,
        OnTimeout = args =>
        {
          logger?.LogWarning("[TIMEOUT] [504 Gateway Timeout] {Message}", timeoutMessage);
          return ValueTask.CompletedTask;
        }
      })
      .Build();

    return builder.Use(
      getResponseFunc: async (messages, options, innerClient, cancellationToken) =>
      {
        try
        {
          ChatResponse response = await pipeline.ExecuteAsync(
            async token => await innerClient.GetResponseAsync(messages, options, token),
            cancellationToken);

          return response;
        }
        catch (TimeoutRejectedException exception)
        {
          throw new TimeoutRejectedException(timeoutMessage, exception);
        }
      },
      getStreamingResponseFunc: null);
  }
}
