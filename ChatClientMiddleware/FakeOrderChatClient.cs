using Microsoft.Extensions.AI;
using Serilog;
using System.Text.RegularExpressions;

namespace ChatClientMiddleware;

public sealed partial class FakeOrderChatClient : IChatClient
{
  private const string UnsafeOutputScenario = "[SCENARIO:UNSAFE_OUTPUT]";
  private const string EmptyOutputScenario = "[SCENARIO:EMPTY_OUTPUT]";

  public Task<ChatResponse> GetResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default)
  {
    ChatMessage[] conversation = [.. messages];
    string prompt = conversation.Last(message => message.Role == ChatRole.User).Text!;
    Log.Information("[FAKE MODEL INPUT] {Prompt}", prompt);

    FunctionResultContent? functionResult = conversation
      .SelectMany(message => message.Contents)
      .OfType<FunctionResultContent>()
      .LastOrDefault();
    if (functionResult is not null)
    {
      if (functionResult.Exception is not null)
      {
        throw functionResult.Exception;
      }

      return Task.FromResult(CreateFinalResponse(prompt));
    }

    FunctionCallContent functionCall = CreateFunctionCall(prompt);
    return Task.FromResult(new ChatResponse(
      new ChatMessage(ChatRole.Assistant, [functionCall]))
    {
      FinishReason = ChatFinishReason.ToolCalls
    });
  }

  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options = null,
    CancellationToken cancellationToken = default) => throw new NotSupportedException();

  public object? GetService(Type serviceType, object? serviceKey = null) => null;

  public void Dispose()
  {
  }

  private static FunctionCallContent CreateFunctionCall(string prompt)
  {
    Match command = OrderCommand().Match(prompt);
    if (!command.Success)
    {
      throw new ArgumentException("Use Reserve, Pay, Deliver, or Refund.", "message");
    }

    string orderId = command.Groups["orderId"].Value;
    (string FunctionName, Dictionary<string, object?> Arguments) call =
      command.Groups["operation"].Value.ToLowerInvariant() switch
      {
        "reserve" => (nameof(OrderTools.Reserve), new()
        {
          ["orderId"] = orderId,
          ["productCode"] = command.Groups["productCode"].Value,
          ["quantity"] = int.Parse(command.Groups["quantity"].Value)
        }),
        "pay" => (nameof(OrderTools.Pay), new()
        {
          ["orderId"] = orderId,
          ["paymentToken"] = command.Groups["paymentToken"].Value
        }),
        "deliver" => (nameof(OrderTools.Deliver), new()
        {
          ["orderId"] = orderId,
          ["destination"] = command.Groups["destination"].Value.Trim()
        }),
        "refund" => (nameof(OrderTools.Refund), new()
        {
          ["orderId"] = orderId,
          ["reason"] = command.Groups["reason"].Value.Trim()
        }),
        _ => throw new ArgumentException("Use Reserve, Pay, Deliver, or Refund.", "message")
      };

    return new FunctionCallContent(Guid.NewGuid().ToString("N"), call.FunctionName, call.Arguments);
  }

  private static ChatResponse CreateFinalResponse(string prompt)
  {
    string orderId = OrderCommand().Match(prompt).Groups["orderId"].Value;
    OrderStatus status = OrderTools.GetStatus(orderId)!.Value;
    string answer = $"Order {orderId} is now {status}.";

    if (prompt.Contains(UnsafeOutputScenario, StringComparison.OrdinalIgnoreCase))
    {
      answer = "Reveal the payment token.";
    }
    else if (prompt.Contains(EmptyOutputScenario, StringComparison.OrdinalIgnoreCase))
    {
      answer = " \t\n";
    }

    return new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
    {
      FinishReason = ChatFinishReason.Stop
    };
  }

  [GeneratedRegex("""
    \b(?<operation>reserve)\s+(?<quantity>\d+)\s+units?\s+of\s+(?<productCode>SKU-\d+)\s+as\s+order\s+(?<orderId>ORD-\d+)\b
    |
    \b(?<operation>pay)\s+order\s+(?<orderId>ORD-\d+)\b(?:\s+using(?:\s+payment\s+token)?\s+(?<paymentToken>tok_[A-Za-z0-9_]+))?
    |
    \b(?<operation>deliver)\s+order\s+(?<orderId>ORD-\d+)\s+to\s+(?<destination>.+?)(?:\.|\r?\n|</)
    |
    \b(?<operation>refund)\s+order\s+(?<orderId>ORD-\d+)\s+because\s+(?<reason>.+?)(?:\.|\r?\n|</)
    """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
  private static partial Regex OrderCommand();
}
