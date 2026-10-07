using Microsoft.Extensions.AI;
using System.Text.Json;

namespace StructuredOutputMiddleware;

public static class TriageResponseMiddleware
{
  private static readonly string[] AllowedCategories = ["Billing", "Technical", "Account", "Other"];

  public static async Task<ChatResponse> ValidateAsync(
    IEnumerable<ChatMessage> messages,
    ChatOptions? options,
    IChatClient innerClient,
    CancellationToken cancellationToken)
  {
    ChatResponse response = await innerClient.GetResponseAsync(messages, options, cancellationToken);
    string? category = null;
    string? summary = null;
    bool validTemplate = true;
    try
    {
      // Parse the whole document without requiring a C# response type.
      using JsonDocument document = JsonDocument.Parse(response.Text);
      validTemplate = document.RootElement.ValueKind == JsonValueKind.Object;
      if (validTemplate)
      {
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
          if (property.Value.ValueKind != JsonValueKind.String)
          {
            validTemplate = false;
            break;
          }

          // Match the generic path's JsonSerializerOptions.Web property-name handling.
          if (property.Name.Equals("category", StringComparison.OrdinalIgnoreCase))
            category = property.Value.GetString();
          else if (property.Name.Equals("summary", StringComparison.OrdinalIgnoreCase))
            summary = property.Value.GetString();
          else
            validTemplate = false;
        }
      }
    }
    catch (JsonException)
    {
      validTemplate = false;
    }

    if (response.FinishReason != ChatFinishReason.Stop
      || !validTemplate
      || !AllowedCategories.Contains(category)
      || string.IsNullOrWhiteSpace(summary))
    {
      throw new InvalidStructuredOutputException("The response did not match the ticket template.");
    }

    return response;
  }
}
