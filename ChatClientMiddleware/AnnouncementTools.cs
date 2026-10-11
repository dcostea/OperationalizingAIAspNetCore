using System.ComponentModel;
using Serilog;

namespace ChatClientMiddleware;

public static class AnnouncementTools
{
  [Description("Preview announcement text before publishing exactly the same text.")]
  public static string Preview(string text)
  {
    Log.Information("[PREVIEW] \"{Text}\"", text);
    return "Preview completed.";
  }

  [Description("Publish previously previewed text. This demo only logs; nothing is sent or stored.")]
  public static string Publish(string text)
  {
    Log.Information("[PUBLISH] Simulated: \"{Text}\"", text);
    return "Announcement published (simulated).";
  }
}
