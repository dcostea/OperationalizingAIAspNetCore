using System.ClientModel;

namespace FakeChatClientKit;

/// <summary>
/// Status-bearing <see cref="ClientResultException"/> thrown by <see cref="FakeChatClient"/> to
/// mirror what the real OpenAI SDK surfaces on provider failures, instead of a fake-only exception
/// type. <see cref="ClientResultException.Status"/> has a <c>protected</c> setter on the base
/// class, so this tiny subclass can set it directly — no
/// <see cref="System.ClientModel.Primitives.PipelineResponse"/> implementation is needed, since
/// nothing in this sample calls <see cref="ClientResultException.GetRawResponse"/> to inspect one.
/// </summary>
internal sealed class FakeClientResultException : ClientResultException
{
  public FakeClientResultException(string message, int status)
    : base(message)
  {
    Status = status;
  }
}
