using ChatDomain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StructuredOutput;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace SharedBehavior.Tests;

public sealed class StructuredOutputTests
{
  private const string Message = "I was charged twice for my subscription this month.";
  private static CancellationToken TestToken => TestContext.Current.CancellationToken;

  [Theory]
  [InlineData("/generic_type")]
  [InlineData("/json_schema")]
  public async Task Endpoints_SupplyTwoPropertySchemaAndMatchingPromptTemplate(string endpoint)
  {
    using RecordingClient stub = new();
    await using OutputFactory factory = new(stub);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsJsonAsync(endpoint, new ChatRequest(Message), TestToken);
    JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    Assert.Equal(JsonValueKind.Object, body.ValueKind);
    Assert.Equal("Billing", body.GetProperty("category").GetString());
    Assert.Equal("The customer reports a duplicate charge.", body.GetProperty("summary").GetString());
    Assert.Equal(2, body.EnumerateObject().Count());

    ChatResponseFormatJson format = Assert.IsType<ChatResponseFormatJson>(stub.Options?.ResponseFormat);
    JsonElement schema = format.Schema!.Value;
    Assert.Equal("object", schema.GetProperty("type").GetString());
    JsonElement properties = schema.GetProperty("properties");
    Assert.Equal(2, properties.EnumerateObject().Count());
    Assert.Equal("string", properties.GetProperty("category").GetProperty("type").GetString());
    Assert.Equal("string", properties.GetProperty("summary").GetProperty("type").GetString());
    Assert.Equal(["category", "summary"], schema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
    Assert.Equal(endpoint == "/generic_type" ? nameof(StructuredResult) : "structured_output", format.SchemaName);
    if (endpoint == "/generic_type")
    {
      Assert.Null(stub.Options?.AdditionalProperties);
    }
    else
    {
      Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
      Assert.Equal(true, stub.Options?.AdditionalProperties?["strict"]);
    }
    Assert.Null(stub.Options?.Tools);
    Assert.Equal(2, stub.Messages.Length);
    Assert.Equal(ChatRole.System, stub.Messages[0].Role);
    Assert.Contains("\"category\":", stub.Messages[0].Text, StringComparison.Ordinal);
    Assert.Contains("\"summary\":", stub.Messages[0].Text, StringComparison.Ordinal);
    Assert.Contains("Billing, Technical, Account, or Other", stub.Messages[0].Text, StringComparison.Ordinal);
    Assert.Equal(Message, stub.Messages[1].Text);
    Assert.True(stub.Token.CanBeCanceled);
  }

  [Fact]
  public async Task ScalarAndOpenApi_ExposeOnlyTheSmallContractWithoutCallingProvider()
  {
    using RecordingClient stub = new();
    await using OutputFactory factory = new(stub);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage scalar = await client.GetAsync("/scalar/v1", TestToken);
    using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json", TestToken);
    JsonElement document = await openApi.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);

    Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
    Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
    JsonElement paths = document.GetProperty("paths");
    Assert.Equal(2, paths.EnumerateObject().Count());
    JsonElement genericOperation = paths.GetProperty("/generic_type").GetProperty("post");
    JsonElement jsonOperation = paths.GetProperty("/json_schema").GetProperty("post");
    Assert.False(genericOperation.TryGetProperty("parameters", out _));
    Assert.False(jsonOperation.TryGetProperty("parameters", out _));
    Assert.Equal(["200"], genericOperation.GetProperty("responses").EnumerateObject().Select(response => response.Name));
    Assert.Equal(["200"], jsonOperation.GetProperty("responses").EnumerateObject().Select(response => response.Name));
    JsonElement genericResponse = genericOperation.GetProperty("responses").GetProperty("200")
      .GetProperty("content").GetProperty("application/json").GetProperty("schema");
    Assert.Equal("#/components/schemas/StructuredResult", genericResponse.GetProperty("$ref").GetString());
    JsonElement jsonResponse = jsonOperation.GetProperty("responses").GetProperty("200")
      .GetProperty("content").GetProperty("application/json").GetProperty("schema");
    Assert.Equal("#/components/schemas/JsonElement", jsonResponse.GetProperty("$ref").GetString());
    JsonElement untypedSchema = document.GetProperty("components").GetProperty("schemas").GetProperty("JsonElement");
    Assert.False(untypedSchema.TryGetProperty("properties", out _));
    JsonElement schema = document.GetProperty("components").GetProperty("schemas").GetProperty("StructuredResult");
    Assert.Equal(2, schema.GetProperty("properties").EnumerateObject().Count());
    Assert.Null(stub.Options);
  }

  [Theory]
  [InlineData("/generic_type")]
  [InlineData("/json_schema")]
  public async Task BlankInput_IsForwardedToTheProvider(string endpoint)
  {
    using RecordingClient stub = new();
    await using OutputFactory factory = new(stub);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsJsonAsync(endpoint, new ChatRequest(" "), TestToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal(" ", stub.Messages[1].Text);
  }

  private sealed class OutputFactory(RecordingClient stub) : WebApplicationFactory<StructuredOutput.Program>
  {
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
      builder.UseEnvironment("Testing");
      builder.ConfigureAppConfiguration((_, configuration) =>
      {
        configuration.Sources.Clear();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
          ["Serilog:MinimumLevel:Default"] = "Warning"
        });
      });
      builder.ConfigureTestServices(services =>
      {
        services.RemoveAll<IChatClient>();
        services.AddChatClient(stub);
      });
    }
  }

  private sealed class RecordingClient : IChatClient
  {
    public string Text { get; init; } = """{"category":"Billing","summary":"The customer reports a duplicate charge."}""";
    public ChatOptions? Options { get; private set; }
    public ChatMessage[] Messages { get; private set; } = [];
    public CancellationToken Token { get; private set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Options = options;
      Messages = [.. messages];
      Token = cancellationToken;
      ChatResponse response = new(new ChatMessage(ChatRole.Assistant, Text))
      {
        FinishReason = ChatFinishReason.Stop
      };
      return Task.FromResult(response);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }
}
