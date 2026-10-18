using System.Text.Json.Serialization;

namespace ProviderFallback;

[JsonConverter(typeof(JsonStringEnumConverter<FallbackScenario>))]
public enum FallbackScenario
{
  Normal,
  InternetUnavailable,
  InternetAndLanUnavailable,
  AllUnavailable
}
