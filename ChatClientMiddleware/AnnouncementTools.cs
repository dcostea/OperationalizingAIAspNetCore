using System.ComponentModel;
using Serilog;

namespace ChatClientMiddleware;

public static class AnnouncementTools
{
  [Description("Approve an announcement before publishing.")]
  public static string Approve()
  {
    Log.Information("[TOOL INVOCATION] \"Approve\" executed");
    return "Announcement approved.";
  }

  [Description("Publish an approved announcement. This demo only logs; nothing is sent or stored.")]
  public static string Publish()
  {
    Log.Information("[TOOL INVOCATION] \"Publish\" executed");
    return "Announcement published.";
  }
}
