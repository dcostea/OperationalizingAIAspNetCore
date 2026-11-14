using System.ClientModel;

namespace ResiliencyMiddleware;

/// <summary>
/// Classifies OpenAI API errors that may be transient.
/// </summary>
/// <remarks>HTTP 408, 429, 500, 502, 503, and 504 responses are transient, except HTTP 429 responses with the
/// error code "insufficient_quota".</remarks>
internal static class TransientFaultClassifier
{
  private const string ErrorCodeDataKey = "error.code";
  private const string InsufficientQuotaErrorCode = "insufficient_quota";

  internal static bool IsTransient(ClientResultException exception)
  {
    if (exception.Status == 429
      && string.Equals(
        exception.Data[ErrorCodeDataKey] as string,
        InsufficientQuotaErrorCode,
        StringComparison.Ordinal))
    {
      return false;
    }

    return exception.Status is 408 or 429 or 500 or 502 or 503 or 504;
  }
}
