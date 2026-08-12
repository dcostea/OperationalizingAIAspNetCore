using Microsoft.Extensions.AI;

namespace ChatClientMiddleware;

internal static class ChatClientResponseMiddleware
{
  public static async Task<ChatResponse> AddOperationalMetadataAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);

    response.AdditionalProperties ??= [];
    response.AdditionalProperties["middleware.received_at"] = DateTimeOffset.UtcNow;
    response.AdditionalProperties["middleware.total_tokens"] = response.Usage?.TotalTokenCount;

    return response;
  }
}
