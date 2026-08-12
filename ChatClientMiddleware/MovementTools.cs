using System.ComponentModel;

namespace ChatClientMiddleware;

internal static class MovementTools
{
  [Description("Move the robot forward by the requested number of meters.")]
  public static string MoveForward([Description("Distance in meters.")] int distance) =>
    $"Moved forward {distance} meters.";

  [Description("Move the robot backward by the requested number of meters.")]
  public static string MoveBackward([Description("Distance in meters.")] int distance) =>
    $"Moved backward {distance} meters.";

  [Description("Stop the robot.")]
  public static string Stop() => "Robot stopped.";
}
