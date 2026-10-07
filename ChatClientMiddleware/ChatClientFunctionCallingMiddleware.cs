using Microsoft.Extensions.AI;
using Serilog;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChatClientMiddleware;

public static class ChatClientFunctionCallingMiddleware
{
  public static async ValueTask<object?> ConstrainAndAuditAsync(
    FunctionInvocationContext context,
    CancellationToken cancellationToken)
  {
    EnsurePermitted(context.Function.Name, context.Arguments);

    Stopwatch stopwatch = Stopwatch.StartNew();
    object? result = await context.Function.InvokeAsync(context.Arguments, cancellationToken);
    stopwatch.Stop();

    Log.Information(
      "[TOOL AUDIT] Function {FunctionName}; duration {DurationMs} ms",
      context.Function.Name,
      stopwatch.ElapsedMilliseconds);
    return result;
  }

  public static void EnsurePermitted(string functionName, IReadOnlyDictionary<string, object?> arguments)
  {
    string orderId = GetRequiredString(arguments, "orderId");
    if (!Regex.IsMatch(orderId, @"^ORD-\d{4}$", RegexOptions.CultureInvariant))
    {
      throw new ArgumentException("Order ID must use ORD-1234 format.", "orderId");
    }

    OrderStatus? status = OrderTools.GetStatus(orderId);

    switch (functionName)
    {
      case nameof(OrderTools.Reserve):
        if (status is not null)
        {
          throw new InvalidOperationException($"Order {orderId} already exists and cannot be reserved again.");
        }

        string productCode = GetRequiredString(arguments, "productCode");
        if (!Regex.IsMatch(productCode, @"^SKU-\d{3}$", RegexOptions.CultureInvariant))
        {
          throw new ArgumentException("Product code must use SKU-123 format.", "productCode");
        }

        int quantity = GetRequiredInt32(arguments, "quantity");
        if (quantity is < 1 or > 10)
        {
          throw new ArgumentOutOfRangeException("quantity", "Quantity must be between 1 and 10.");
        }

        break;

      case nameof(OrderTools.Pay):
        RequireStatus(orderId, status, OrderStatus.Reserved, "paid");
        string paymentToken = GetRequiredString(arguments, "paymentToken");
        if (!paymentToken.StartsWith("tok_", StringComparison.Ordinal))
        {
          throw new InvalidOperationException("Payment requires a tokenized reference beginning with tok_.");
        }

        break;

      case nameof(OrderTools.Deliver):
        RequireStatus(orderId, status, OrderStatus.Paid, "delivered");
        break;

      case nameof(OrderTools.Refund):
        RequireStatus(orderId, status, OrderStatus.Paid, "refunded");
        break;

      default:
        throw new InvalidOperationException($"Function {functionName} is not permitted.");
    }
  }

  private static string GetRequiredString(IReadOnlyDictionary<string, object?> arguments, string name) =>
    arguments.TryGetValue(name, out object? value) && !string.IsNullOrWhiteSpace(value?.ToString())
      ? value.ToString()!
      : throw new ArgumentException($"{name} is required.", name);

  private static int GetRequiredInt32(IReadOnlyDictionary<string, object?> arguments, string name)
  {
    if (!arguments.TryGetValue(name, out object? value))
    {
      throw new ArgumentException($"{name} is required.", name);
    }

    return value is JsonElement element ? element.GetInt32() : Convert.ToInt32(value);
  }

  private static void RequireStatus(string orderId, OrderStatus? actual, OrderStatus required, string operation)
  {
    if (actual != required)
    {
      throw new InvalidOperationException(
        $"Order {orderId} must be {required} before it can be {operation}; current status is {actual?.ToString() ?? "NotFound"}.");
    }
  }
}
