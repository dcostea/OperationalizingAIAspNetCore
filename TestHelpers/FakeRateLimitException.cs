namespace TestHelpers;

[Serializable]
internal class FakeRateLimitException : Exception
{
  public FakeRateLimitException()
  {
  }

  public FakeRateLimitException(string message) : base(message)
  {
  }

  public FakeRateLimitException(string? message, Exception? innerException) : base(message, innerException)
  {
  }
}