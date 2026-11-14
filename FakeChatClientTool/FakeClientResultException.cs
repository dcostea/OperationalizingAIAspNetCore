using System.ClientModel;

namespace FakeChatClientTool;

/// <summary>
/// Represents a simulated client-result exception with an HTTP status and an optional error code. 
/// </summary>
public sealed class FakeClientResultException : ClientResultException
{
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

  public string? ErrorCode { get; }
}
