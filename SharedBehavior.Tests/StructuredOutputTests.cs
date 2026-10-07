using ChatDomain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StructuredOutputMiddleware;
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
    Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
    Assert.Equal(endpoint == "/generic_type" ? nameof(TriageResult) : "ticket_triage", format.SchemaName);
    Assert.Equal(true, stub.Options?.AdditionalProperties?["strict"]);
    Assert.Null(stub.Options?.Tools);
    Assert.Equal(2, stub.Messages.Length);
    Assert.Equal(ChatRole.System, stub.Messages[0].Role);
    Assert.Contains("\"category\":", stub.Messages[0].Text, StringComparison.Ordinal);
    Assert.Contains("\"summary\":", stub.Messages[0].Text, StringComparison.Ordinal);
    Assert.Contains("Billing, Technical, Account, or Other", stub.Messages[0].Text, StringComparison.Ordinal);
    Assert.Equal(Message, stub.Messages[1].Text);
    Assert.True(stub.Token.CanBeCanceled);
  }

  [Theory]
  [InlineData("")]
  [InlineData("This is not JSON.")]
  [InlineData("{}")]
  [InlineData("{\"category\":\"Billing\"}")]
  [InlineData("{\"summary\":\"A duplicate charge was reported.\"}")]
  [InlineData("{\"category\":42,\"summary\":\"A duplicate charge was reported.\"}")]
  [InlineData("{\"category\":\"Sales\",\"summary\":\"A duplicate charge was reported.\"}")]
  [InlineData("{\"category\":null,\"summary\":\"A duplicate charge was reported.\"}")]
  [InlineData("{\"category\":\"Billing\",\"summary\":null}")]
  [InlineData("{\"category\":\"Billing\",\"summary\":\" \"}")]
  [InlineData("{\"category\":\"Billing\",\"summary\":\"A duplicate charge was reported.\",\"extra\":true}")]
  [InlineData("{\"category\":\"Billing\",\"summary\":\"A duplicate charge was reported.\"} Extra commentary")]
  [InlineData("{\"category\":\"Billing\",\"summary\":\"A duplicate charge was reported.\"} {\"category\":\"Other\",\"summary\":\"Another result.\"}")]
  [InlineData("[{\"category\":\"Billing\",\"summary\":\"A duplicate charge was reported.\"}]")]
  [InlineData("null")]
  public async Task SharedResponseMiddleware_RejectsInvalidTemplateBeforeEndpointReturnsIt(string text)
  {
    foreach (string endpoint in new[] { "/generic_type", "/json_schema" })
    {
      using RecordingClient stub = new() { Text = text };
      await using OutputFactory factory = new(stub);
      using HttpClient client = factory.CreateClient();
      using HttpResponseMessage response = await client.PostAsJsonAsync(endpoint, new ChatRequest(Message), TestToken);
      JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestToken);

      Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
      Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
      Assert.Equal("Invalid structured output", problem.GetProperty("title").GetString());
      Assert.False(problem.TryGetProperty("category", out _));
      Assert.False(problem.TryGetProperty("summary", out _));
    }
  }

  [Fact]
  public async Task SharedMiddleware_RejectsInvalidOutputWithoutAnEndpointGuard()
  {
    using RecordingClient stub = new() { Text = "{\"category\":\"Billing\",\"summary\":\" \"}" };

    InvalidStructuredOutputException exception = await Assert.ThrowsAsync<InvalidStructuredOutputException>(() =>
      TriageResponseMiddleware.ValidateAsync([new(ChatRole.User, Message)], null, stub, TestToken));

    Assert.Equal("The response did not match the ticket template.", exception.Message);
  }

  [Theory]
  [InlineData("/generic_type", false)]
  [InlineData("/generic_type", true)]
  [InlineData("/json_schema", false)]
  [InlineData("/json_schema", true)]
  public async Task SharedMiddleware_RejectsIncompleteResponseEvenWhenJsonIsValid(string endpoint, bool filtered)
  {
    using RecordingClient stub = new()
    {
      FinishReason = filtered ? ChatFinishReason.ContentFilter : ChatFinishReason.Length
    };
    await using OutputFactory factory = new(stub);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsJsonAsync(endpoint, new ChatRequest(Message), TestToken);

    Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
  }

  [Fact]
  public async Task SharedMiddleware_PreservesResponseAndForwardsOptionsAndCancellation()
  {
    using RecordingClient stub = new();
    ChatOptions options = new() { ResponseFormat = ChatResponseFormat.ForJsonSchema<TriageResult>() };
    ChatMessage[] messages = [new(ChatRole.User, Message)];

    ChatResponse response = await TriageResponseMiddleware.ValidateAsync(messages, options, stub, TestToken);

    Assert.Same(stub.Response, response);
    Assert.Same(stub.Response!.Usage, response.Usage);
    Assert.Same(stub.Response.AdditionalProperties, response.AdditionalProperties);
    Assert.Equal("test-response", response.ResponseId);
    Assert.Same(options, stub.Options);
    Assert.Equal(messages, stub.Messages);
    Assert.Equal(TestToken, stub.Token);
  }

  [Fact]
  public async Task SharedMiddleware_PreservesWebStyleCaseInsensitivePropertyMatching()
  {
    using RecordingClient stub = new()
    {
      Text = """{"CATEGORY":"Billing","SuMmArY":"The customer reports a duplicate charge."}"""
    };

    ChatResponse response = await TriageResponseMiddleware.ValidateAsync([new(ChatRole.User, Message)], null, stub, TestToken);

    Assert.Same(stub.Response, response);
    TriageResult? typedResult = JsonSerializer.Deserialize<TriageResult>(response.Text, JsonSerializerOptions.Web);
    Assert.Equal("Billing", typedResult?.Category);
    Assert.Equal("The customer reports a duplicate charge.", typedResult?.Summary);
  }

  [Fact]
  public async Task SharedMiddleware_DoesNotConvertCancellationIntoOutputRejection()
  {
    using RecordingClient stub = new();
    using CancellationTokenSource cancellation = new();
    cancellation.Cancel();

    OperationCanceledException exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      TriageResponseMiddleware.ValidateAsync([new(ChatRole.User, Message)], null, stub, cancellation.Token));

    Assert.Equal(cancellation.Token, exception.CancellationToken);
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
    Assert.False(paths.TryGetProperty("/triage", out _));
    JsonElement genericOperation = paths.GetProperty("/generic_type").GetProperty("post");
    JsonElement jsonOperation = paths.GetProperty("/json_schema").GetProperty("post");
    Assert.False(genericOperation.TryGetProperty("parameters", out _));
    Assert.False(jsonOperation.TryGetProperty("parameters", out _));
    JsonElement genericResponse = genericOperation.GetProperty("responses").GetProperty("200")
      .GetProperty("content").GetProperty("application/json").GetProperty("schema");
    Assert.Equal("#/components/schemas/TriageResult", genericResponse.GetProperty("$ref").GetString());
    JsonElement jsonResponse = jsonOperation.GetProperty("responses").GetProperty("200")
      .GetProperty("content").GetProperty("application/json").GetProperty("schema");
    Assert.Equal("#/components/schemas/JsonElement", jsonResponse.GetProperty("$ref").GetString());
    JsonElement untypedSchema = document.GetProperty("components").GetProperty("schemas").GetProperty("JsonElement");
    Assert.False(untypedSchema.TryGetProperty("properties", out _));
    JsonElement schema = document.GetProperty("components").GetProperty("schemas").GetProperty("TriageResult");
    Assert.Equal(2, schema.GetProperty("properties").EnumerateObject().Count());
    Assert.Null(stub.Options);
  }

  [Theory]
  [InlineData("/generic_type")]
  [InlineData("/json_schema")]
  public async Task BlankInput_DoesNotCallTheProvider(string endpoint)
  {
    using RecordingClient stub = new();
    await using OutputFactory factory = new(stub);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsJsonAsync(endpoint, new ChatRequest(" "), TestToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Null(stub.Options);
  }

  [Theory]
  [InlineData("/generic_type")]
  [InlineData("/json_schema")]
  public async Task ProviderFailure_IsNotReportedAsTemplateRejection(string endpoint)
  {
    using RecordingClient stub = new() { Fail = true };
    await using OutputFactory factory = new(stub);
    using HttpClient client = factory.CreateClient();
    using HttpResponseMessage response = await client.PostAsJsonAsync(endpoint, new ChatRequest(Message), TestToken);
    string problem = await response.Content.ReadAsStringAsync(TestToken);

    Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    Assert.DoesNotContain("private provider detail", problem, StringComparison.Ordinal);
    Assert.DoesNotContain("Invalid structured output", problem, StringComparison.Ordinal);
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
        services.AddChatClient(stub)
          .Use(TriageResponseMiddleware.ValidateAsync, null);
      });
    }
  }

  private sealed class RecordingClient : IChatClient
  {
    public string Text { get; init; } = """{"category":"Billing","summary":"The customer reports a duplicate charge."}""";
    public ChatFinishReason FinishReason { get; init; } = ChatFinishReason.Stop;
    public bool Fail { get; init; }
    public ChatOptions? Options { get; private set; }
    public ChatMessage[] Messages { get; private set; } = [];
    public CancellationToken Token { get; private set; }
    public ChatResponse? Response { get; private set; }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Options = options;
      Messages = [.. messages];
      Token = cancellationToken;
      if (Fail) throw new InvalidOperationException("private provider detail");
      Response = new ChatResponse(new ChatMessage(ChatRole.Assistant, Text))
      {
        FinishReason = FinishReason,
        ResponseId = "test-response",
        Usage = new() { InputTokenCount = 10, OutputTokenCount = 20 },
        AdditionalProperties = new() { ["test-metadata"] = "preserved" }
      };
      return Task.FromResult(Response);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
  }
}
