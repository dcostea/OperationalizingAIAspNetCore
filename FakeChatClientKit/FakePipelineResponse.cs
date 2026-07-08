using System.ClientModel.Primitives;

namespace FakeChatClientKit;

/// <summary>
/// Minimal empty header collection backing <see cref="FakePipelineResponse"/>. The fake
/// provider never needs to simulate response headers — only the status-driven failure
/// shape that <see cref="System.ClientModel.ClientResultException"/> exposes.
/// </summary>
internal sealed class FakePipelineResponseHeaders : PipelineResponseHeaders
{
  public override IEnumerator<KeyValuePair<string, string>> GetEnumerator() =>
    Enumerable.Empty<KeyValuePair<string, string>>().GetEnumerator();

  public override bool TryGetValue(string name, out string? value)
  {
    value = null;
    return false;
  }

  public override bool TryGetValues(string name, out IEnumerable<string>? values)
  {
    values = null;
    return false;
  }
}

/// <summary>
/// Minimal <see cref="PipelineResponse"/> implementation so <see cref="FakeChatClient"/> can
/// throw a status-bearing <see cref="System.ClientModel.ClientResultException"/>, mirroring what
/// the real OpenAI SDK surfaces on provider failures instead of a fake-only exception type.
/// </summary>
internal sealed class FakePipelineResponse(int status, string reasonPhrase) : PipelineResponse
{
  public override int Status { get; } = status;

  public override string ReasonPhrase { get; } = reasonPhrase;

  protected override PipelineResponseHeaders HeadersCore { get; } = new FakePipelineResponseHeaders();

  public override Stream? ContentStream { get; set; }

  public override BinaryData Content => BinaryData.Empty;

  public override BinaryData BufferContent(CancellationToken cancellationToken = default) => BinaryData.Empty;

  public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) =>
    ValueTask.FromResult(BinaryData.Empty);

  public override void Dispose()
  {
  }
}
