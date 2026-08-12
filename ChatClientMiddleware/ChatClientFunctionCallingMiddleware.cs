using Microsoft.Extensions.AI;
using Serilog;
using System.Diagnostics;
using System.Text.Json;

namespace ChatClientMiddleware;

internal static class ChatClientFunctionCallingMiddleware
{
  public static async ValueTask<object?> ConstrainAndAuditAsync(
    FunctionInvocationContext context,
    CancellationToken cancellationToken)
  {
    const int MaxBackwardDistance = 5;

    if (string.Equals(context.Function.Name, nameof(MovementTools.MoveBackward), StringComparison.Ordinal)
      && context.Arguments.TryGetValue("distance", out object? value))
    {
      int distance = value is JsonElement element
        ? element.GetInt32()
        : Convert.ToInt32(value);

      if (distance <= 0)
      {
        throw new ArgumentOutOfRangeException("distance", "Distance must be positive.");
      }

      if (distance > MaxBackwardDistance)
      {
        context.Arguments["distance"] = JsonSerializer.SerializeToElement(MaxBackwardDistance);
      }
    }

    Stopwatch stopwatch = Stopwatch.StartNew();
    object? result = await context.Function.InvokeAsync(context.Arguments, cancellationToken);
    stopwatch.Stop();

    Log.Information(
      "[TOOL AUDIT] Function {FunctionName}; duration {DurationMs} ms",
      context.Function.Name,
      stopwatch.ElapsedMilliseconds);
    return result;
  }
}
