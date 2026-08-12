using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

namespace AgentMiddleware;

internal static class AgentFunctionCallingMiddleware
{
  public static async ValueTask<object?> ConstrainBackwardDistanceAsync(
    AIAgent agent,
    FunctionInvocationContext context,
    Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> next,
    CancellationToken cancellationToken)
  {
    const int MaxBackwardDistance = 5;

    if (string.Equals(agent.Name, "MovementAgent", StringComparison.Ordinal)
      && string.Equals(context.Function.Name, nameof(MovementTools.MoveBackward), StringComparison.Ordinal)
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

    return await next(context, cancellationToken);
  }

  public static async ValueTask<object?> AuditAsync(
    AIAgent agent,
    FunctionInvocationContext context,
    Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> next,
    CancellationToken cancellationToken)
  {
    Stopwatch stopwatch = Stopwatch.StartNew();
    object? result = await next(context, cancellationToken);
    stopwatch.Stop();

    ILogger? logger = agent.GetService<ILoggerFactory>()?.CreateLogger("Agent.ToolAudit");
    logger?.LogInformation(
      "[TOOL AUDIT] Agent {AgentName}; function {FunctionName}; duration {DurationMs} ms",
      agent.Name,
      context.Function.Name,
      stopwatch.ElapsedMilliseconds);
    return result;
  }
}
