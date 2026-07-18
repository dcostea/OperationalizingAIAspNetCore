using System.ClientModel;

namespace FakeChatClientKit;

public sealed class FakeClientResultException : ClientResultException
{
  public FakeClientResultException(string message, int status, string? errorCode = null)
    : base(message)
  {
    Status = status;
    ErrorCode = errorCode;
    Data["openai.error.code"] = errorCode;
  }

  public string? ErrorCode { get; }
}
