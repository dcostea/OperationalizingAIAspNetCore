using System.Text.RegularExpressions;

namespace ResiliencyMiddleware;

internal static class SemanticCachePromptCompatibility
{
  private static readonly Regex WordPattern = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled);

  private static readonly HashSet<string> TemporalWords = new(StringComparer.OrdinalIgnoreCase)
  {
    "current",
    "currently",
    "latest",
    "now",
    "today",
    "tomorrow",
    "tonight",
    "yesterday"
  };

  public static bool HaveMatchingAnchors(string firstPrompt, string secondPrompt) =>
    ExtractAnchors(firstPrompt).SetEquals(ExtractAnchors(secondPrompt));

  private static HashSet<string> ExtractAnchors(string prompt)
  {
    HashSet<string> anchors = new(StringComparer.OrdinalIgnoreCase);

    foreach (string line in prompt.Split('\n'))
    {
      int separatorIndex = line.IndexOf(':');
      string content = separatorIndex >= 0 ? line[(separatorIndex + 1)..] : line;
      MatchCollection words = WordPattern.Matches(content);

      for (int index = 0; index < words.Count; index++)
      {
        string word = words[index].Value;
        string normalizedWord = word.ToLowerInvariant();

        if (TemporalWords.Contains(normalizedWord))
        {
          anchors.Add($"time:{normalizedWord}");
        }
        else if (word.All(char.IsDigit))
        {
          anchors.Add($"number:{word}");
        }
        else if (index > 0 && char.IsUpper(word[0]))
        {
          anchors.Add($"name:{normalizedWord}");
        }
      }
    }

    return anchors;
  }
}
