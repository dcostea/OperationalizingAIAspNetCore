using System.Text.Json.Serialization;

namespace ProviderFallback;

[JsonConverter(typeof(JsonStringEnumConverter<FallbackStage>))]
public enum FallbackStage
{
  Normal,
  InternetUnavailable,
  InternetAndLanUnavailable,
  AllUnavailable
}
