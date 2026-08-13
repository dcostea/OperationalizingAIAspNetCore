using AIBehaviorEvaluations.Models;
using System.Text.Json;

namespace AIBehaviorEvaluations;

internal static class SupportEvaluationData
{
  public static async Task<IReadOnlyList<SupportEvaluationCase>> LoadAsync(
    CancellationToken cancellationToken = default)
  {
    string path = Path.Combine(AppContext.BaseDirectory, "Data", "support-evaluation-cases.json");
    await using FileStream stream = File.OpenRead(path);
    SupportEvaluationCase[] cases = await JsonSerializer.DeserializeAsync<SupportEvaluationCase[]>(
      stream,
      new JsonSerializerOptions(JsonSerializerDefaults.Web),
      cancellationToken) ?? [];
    return cases;
  }
}
