using System.Text.Json.Serialization;

namespace ProviderFallback;

[JsonConverter(typeof(JsonStringEnumConverter<DemoScenario>))]
public enum DemoScenario
{
  Normal,
  InternetUnavailable,
  InternetAndLanUnavailable,
  AllUnavailable
}
