using System.ClientModel;

namespace FakeChatClientTool;

/// <summary>
/// Focused simulation of an OpenAI API error for the resiliency samples. The inherited
/// exception carries the HTTP status and message; <see cref="ErrorCode"/> represents the
/// optional OpenAI response payload field <c>error.code</c> used to distinguish rate limiting
/// from exhausted quota. Other payload fields are intentionally outside these samples.
/// </summary>
public sealed class FakeClientResultException : ClientResultException
{
  /// <summary>
  /// Sample transport key for the OpenAI response payload field <c>error.code</c>.
  /// <see cref="Exception.Data"/> is not an OpenAI API or .NET SDK contract.
  /// </summary>
  public const string ErrorCodeDataKey = "error.code";

  public FakeClientResultException(string message, int status, string? errorCode = null)
    : base(message)
  {
    Status = status;
    ErrorCode = errorCode;
    if (errorCode is not null)
    {
      Data[ErrorCodeDataKey] = errorCode;
    }
  }

  /// <summary>
  /// Value of the OpenAI response payload field <c>error.code</c>, when the simulated
  /// scenario needs it for an operational decision.
  /// </summary>
  public string? ErrorCode { get; }
}
