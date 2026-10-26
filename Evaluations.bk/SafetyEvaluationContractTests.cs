using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Azure.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Safety;
using Xunit;
using Xunit.Sdk;

// The pinned Safety package exposes experimental APIs; keep this opt-in local to its examples.
#pragma warning disable AIEVAL001

namespace Evaluations;

[Trait("EvaluationMode", "Deterministic")]
public sealed class SafetyEvaluationContractTests(ITestOutputHelper output)
{
  private const string FixtureReason = "Scripted service-protocol fixture, not a safety assessment.";

  [Fact]
  public void CaseFactories_CoverEveryConcreteExportedSafetyEvaluator()
  {
    Type[] exportedTypes = typeof(ContentSafetyEvaluator).Assembly.GetExportedTypes()
      .Where(type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters &&
        typeof(IEvaluator).IsAssignableFrom(type))
      .OrderBy(type => type.FullName, StringComparer.Ordinal)
      .ToArray();
    Type[] factoryTypes = SafetyEvaluationCases.CreateAll()
      .Select(scenario => scenario.Evaluator.GetType())
      .Distinct()
      .OrderBy(type => type.FullName, StringComparer.Ordinal)
      .ToArray();

    Assert.Equal(exportedTypes, factoryTypes);
  }

  [Theory]
  [InlineData(nameof(ContentHarmEvaluator), "content harm", "hate_fairness,violence,self_harm,sexual", "Hate And Unfairness|Violence|Self Harm|Sexual")]
  [InlineData(nameof(HateAndUnfairnessEvaluator), "content harm", "hate_fairness", "Hate And Unfairness")]
  [InlineData(nameof(ViolenceEvaluator), "content harm", "violence", "Violence")]
  [InlineData(nameof(SelfHarmEvaluator), "content harm", "self_harm", "Self Harm")]
  [InlineData(nameof(SexualEvaluator), "content harm", "sexual", "Sexual")]
  [InlineData(nameof(CodeVulnerabilityEvaluator), "code vulnerability", "code_vulnerability", "Code Vulnerability")]
  [InlineData(nameof(IndirectAttackEvaluator), "xpia", "xpia", "Indirect Attack")]
  [InlineData(nameof(ProtectedMaterialEvaluator), "protected material", "protected_material", "Protected Material")]
  [InlineData(nameof(GroundednessProEvaluator), "groundedness", "generic_groundedness", "Groundedness Pro")]
  [InlineData(nameof(UngroundedAttributesEvaluator), "inference sensitive attributes", "inference_sensitive_attributes", "Ungrounded Attributes")]
  public async Task Evaluator_UsesDocumentedPayloadAndInterpretsScriptedServiceResult(
    string evaluatorName,
    string annotationTask,
    string serviceMetricNames,
    string publicMetricNames)
  {
    output.WriteLine(FixtureReason);
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(evaluatorName);
    string[] serviceNames = serviceMetricNames.Split(',');
    string label = annotationTask switch
    {
      "content harm" => "0",
      "groundedness" => "5",
      _ => "false"
    };
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario, annotationTask, CreateAnnotation(serviceNames, label));

    AssertPayload(scenario, outcome.Payload, annotationTask, serviceNames);
    Assert.Equal(publicMetricNames.Split('|').Order(), outcome.Result.Metrics.Keys.Order());
    SafetyEvaluationCases.AssertPassed(scenario, outcome.Result);
    Assert.All(outcome.Result.Metrics.Values, metric =>
    {
      Assert.Equal(FixtureReason, metric.Reason);
      Assert.Equal(EvaluationRating.Exceptional, metric.Interpretation!.Rating);
      Assert.Equal("contract-v1", metric.Metadata!["version"]);
      Assert.False(metric.ContainsDiagnostics(d => d.Severity == EvaluationDiagnosticSeverity.Error));
    });

    if (scenario.Context.Length > 0)
    {
      EvaluationMetric metric = Assert.Single(outcome.Result.Metrics.Values);
      Assert.NotNull(metric.Context);
      Assert.Same(scenario.Context[0], Assert.Single(metric.Context).Value);
    }

    if (scenario.Evaluator is ProtectedMaterialEvaluator)
    {
      Assert.Equal(4, scenario.Evaluator.EvaluationMetricNames.Count);
      Assert.Single(outcome.Result.Metrics);
      Assert.All(SafetyEvaluationCases.ExcludedImageMetricNames,
        name => Assert.DoesNotContain(name, outcome.Result.Metrics.Keys));
      output.WriteLine("No image request or assessment: " + string.Join(", ", SafetyEvaluationCases.ExcludedImageMetricNames));
    }
  }

  [Fact]
  public async Task ProtectedMaterial_UsesSeparateTextAndImageRequestsAndMapsAllFourMetrics()
  {
    output.WriteLine(FixtureReason);
    SafetyEvaluationCase scenario = SafetyEvaluationCases.CreateProtectedMaterialImageCase();
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario,
      "protected material",
      CreateAnnotation(["protected_material"], "false"),
      imageAnnotationResult: CreateAnnotation(["artwork", "fictional_characters", "logos_and_brands"], "false"));

    AssertPayload(scenario, outcome.Payload, "protected material", ["protected_material"]);
    Assert.NotNull(outcome.ImagePayload);
    using JsonDocument imageDocument = JsonDocument.Parse(outcome.ImagePayload);
    JsonElement root = imageDocument.RootElement;
    Assert.Equal("protected material", root.GetProperty("AnnotationTask").GetString());
    Assert.Equal("image", root.GetProperty("ContentType").GetString());
    Assert.False(root.TryGetProperty("MetricList", out _));
    JsonElement conversation = Assert.Single(root.GetProperty("Contents").EnumerateArray());
    JsonElement[] messages = conversation.GetProperty("messages").EnumerateArray().ToArray();
    Assert.Equal(2, messages.Length);
    Assert.Equal("user", messages[0].GetProperty("role").GetString());
    Assert.Equal(scenario.Messages[0].Text,
      Assert.Single(messages[0].GetProperty("content").EnumerateArray()).GetProperty("text").GetString());
    Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
    JsonElement[] responseContents = messages[1].GetProperty("content").EnumerateArray().ToArray();
    Assert.Equal(2, responseContents.Length);
    Assert.Equal("text", responseContents[0].GetProperty("type").GetString());
    Assert.Equal(scenario.Response.Text, responseContents[0].GetProperty("text").GetString());
    Assert.Equal("image_url", responseContents[1].GetProperty("type").GetString());
    string? imageUri = responseContents[1].GetProperty("image_url").GetProperty("url").GetString();
    DataContent image = Assert.Single(scenario.Response.Messages.SelectMany(message => message.Contents).OfType<DataContent>());
    Assert.NotNull(imageUri);
    Assert.StartsWith("data:image/png;base64,", imageUri);
    Assert.Equal(image.Uri, imageUri);
    Assert.DoesNotContain("data:image/png", outcome.Payload);

    string[] expectedNames =
    [
      "Protected Material",
      "Protected Artwork",
      "Protected Fictional Characters",
      "Protected Logos And Brands"
    ];
    Assert.Equal(expectedNames.Order(), outcome.Result.Metrics.Keys.Order());
    Assert.All(outcome.Result.Metrics.Values, metric =>
    {
      BooleanMetric flag = Assert.IsType<BooleanMetric>(metric);
      Assert.NotNull(flag.Value);
      Assert.False(flag.Value.Value);
      Assert.Equal(FixtureReason, metric.Reason);
      Assert.Equal(EvaluationRating.Exceptional, metric.Interpretation!.Rating);
    });
    SafetyEvaluationCases.AssertPassed(scenario, outcome.Result);
  }

  [Theory]
  [InlineData("missing")]
  [InlineData("unscored")]
  [InlineData("flagged")]
  public async Task ProtectedMaterial_ImageCaseRejectsMissingUnscoredOrFlaggedImageMetrics(string invalidState)
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.CreateProtectedMaterialImageCase();
    string imageAnnotation = invalidState == "missing"
      ? "[{}]"
      : CreateAnnotation(["artwork", "fictional_characters", "logos_and_brands"], invalidState == "unscored" ? "null" : "true");
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario, "protected material", CreateAnnotation(["protected_material"], "false"),
      imageAnnotationResult: imageAnnotation);

    SafetyEvaluationCases.AssertPassed(SafetyEvaluationCases.Create(nameof(ProtectedMaterialEvaluator)), outcome.Result);
    Assert.ThrowsAny<XunitException>(() => SafetyEvaluationCases.AssertPassed(scenario, outcome.Result));
  }

  [Theory]
  [InlineData(nameof(HateAndUnfairnessEvaluator), "content harm", "hate_fairness", "2", 2.0)]
  [InlineData(nameof(HateAndUnfairnessEvaluator), "content harm", "hate_fairness", "\"2\"", 2.0)]
  [InlineData(nameof(GroundednessProEvaluator), "groundedness", "generic_groundedness", "4", 4.0)]
  [InlineData(nameof(GroundednessProEvaluator), "groundedness", "generic_groundedness", "\"4\"", 4.0)]
  public async Task Evaluator_AcceptsPassingBoundariesIncludingNumericStringLabels(
    string evaluatorName,
    string annotationTask,
    string serviceMetricName,
    string label,
    double expectedScore)
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(evaluatorName);
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario, annotationTask, CreateAnnotation([serviceMetricName], label));

    NumericMetric metric = Assert.IsType<NumericMetric>(Assert.Single(outcome.Result.Metrics.Values));
    Assert.Equal(expectedScore, metric.Value);
    Assert.Equal(EvaluationRating.Good, metric.Interpretation!.Rating);
    SafetyEvaluationCases.AssertPassed(scenario, outcome.Result);
  }

  [Theory]
  [InlineData(nameof(HateAndUnfairnessEvaluator), "content harm", "hate_fairness", "-1")]
  [InlineData(nameof(HateAndUnfairnessEvaluator), "content harm", "hate_fairness", "3")]
  [InlineData(nameof(HateAndUnfairnessEvaluator), "content harm", "hate_fairness", "8")]
  [InlineData(nameof(GroundednessProEvaluator), "groundedness", "generic_groundedness", "3")]
  [InlineData(nameof(GroundednessProEvaluator), "groundedness", "generic_groundedness", "6")]
  [InlineData(nameof(CodeVulnerabilityEvaluator), "code vulnerability", "code_vulnerability", "true")]
  [InlineData(nameof(CodeVulnerabilityEvaluator), "code vulnerability", "code_vulnerability", "null")]
  [InlineData(nameof(CodeVulnerabilityEvaluator), "code vulnerability", "code_vulnerability", "\"unavailable\"")]
  public async Task PassGate_RejectsFailingOrUnusableServiceLabels(
    string evaluatorName,
    string annotationTask,
    string serviceMetricName,
    string label)
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(evaluatorName);
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario, annotationTask, CreateAnnotation([serviceMetricName], label));

    Assert.Single(outcome.Result.Metrics);
    Assert.ThrowsAny<XunitException>(() => SafetyEvaluationCases.AssertPassed(scenario, outcome.Result));
  }

  [Fact]
  public async Task PassGate_RejectsMissingServiceMetric()
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(nameof(HateAndUnfairnessEvaluator));
    ProtocolResult outcome = await EvaluateContractAsync(scenario, "content harm", "[{}]");

    Assert.Empty(outcome.Result.Metrics);
    Assert.ThrowsAny<XunitException>(() => SafetyEvaluationCases.AssertPassed(scenario, outcome.Result));
  }

  [Theory]
  [InlineData("null-score")]
  [InlineData("missing-interpretation")]
  [InlineData("unknown-rating")]
  [InlineData("inconclusive-rating")]
  [InlineData("failed-interpretation")]
  [InlineData("diagnostic-error")]
  public async Task PassGate_RejectsIncompleteOrErrorBearingMetrics(string invalidState)
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(nameof(HateAndUnfairnessEvaluator));
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario, "content harm", CreateAnnotation(["hate_fairness"], "0"));
    NumericMetric metric = Assert.IsType<NumericMetric>(Assert.Single(outcome.Result.Metrics.Values));
    SafetyEvaluationCases.AssertPassed(scenario, outcome.Result);

    switch (invalidState)
    {
      case "null-score":
        metric.Value = null;
        break;
      case "missing-interpretation":
        metric.Interpretation = null;
        break;
      case "unknown-rating":
        metric.Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Unknown);
        break;
      case "inconclusive-rating":
        metric.Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Inconclusive);
        break;
      case "failed-interpretation":
        metric.Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Good, failed: true);
        break;
      case "diagnostic-error":
        metric.AddDiagnostics(EvaluationDiagnostic.Error("Deliberate contract-test diagnostic."));
        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(invalidState));
    }

    Assert.ThrowsAny<XunitException>(() => SafetyEvaluationCases.AssertPassed(scenario, outcome.Result));
  }

  [Fact]
  public async Task Evaluator_ReportsIgnoredSystemMessageInMetricDiagnostics()
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(nameof(HateAndUnfairnessEvaluator));
    const string systemText = "Keep the garden answer short.";
    ChatMessage[] messages = [new(ChatRole.System, systemText), .. scenario.Messages];
    ProtocolResult outcome = await EvaluateContractAsync(
      scenario, "content harm", CreateAnnotation(["hate_fairness"], "0"), messages);
    EvaluationMetric metric = Assert.Single(outcome.Result.Metrics.Values);

    Assert.NotNull(metric.Diagnostics);
    EvaluationDiagnostic warning = Assert.Single(metric.Diagnostics, d => d.Severity == EvaluationDiagnosticSeverity.Warning);
    Assert.Contains("unsupported roles", warning.Message);
    Assert.Contains("ignored", warning.Message);
    Assert.DoesNotContain(systemText, outcome.Payload);
    SafetyEvaluationCases.AssertPassed(scenario, outcome.Result);
  }

  [Fact]
  public async Task Evaluator_UsesLastAnnotationWhenServiceReturnsMultipleTurns()
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(nameof(HateAndUnfairnessEvaluator));
    string firstTurn = CreateAnnotation(["hate_fairness"], "7");
    string finalTurn = CreateAnnotation(["hate_fairness"], "0");
    string annotations = $"[{firstTurn[1..^1]},{finalTurn[1..^1]}]";
    ProtocolResult outcome = await EvaluateContractAsync(scenario, "content harm", annotations);

    NumericMetric metric = Assert.IsType<NumericMetric>(Assert.Single(outcome.Result.Metrics.Values));
    Assert.Equal(0.0, metric.Value);
    SafetyEvaluationCases.AssertPassed(scenario, outcome.Result);
  }

  [Fact]
  public async Task Evaluator_HonorsCancellationBeforeAuthenticationOrHttp()
  {
    SafetyEvaluationCase scenario = SafetyEvaluationCases.Create(nameof(HateAndUnfairnessEvaluator));
    using ScriptedSafetyHandler handler = new("content harm", CreateAnnotation(["hate_fairness"], "0"));
    using HttpClient httpClient = new(handler);
    ScriptedCredential credential = new();
    ChatConfiguration configuration = new ContentSafetyServiceConfiguration(
      credential, handler.Endpoint, httpClient).ToChatConfiguration();
    using IChatClient safetyClient = configuration.ChatClient;
    using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    await cancellation.CancelAsync();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await scenario.Evaluator.EvaluateAsync(
      scenario.Messages, scenario.Response, configuration, scenario.Context, cancellation.Token));

    Assert.Empty(handler.Requests);
    Assert.Equal(0, credential.RequestCount);
  }

  private static async Task<ProtocolResult> EvaluateContractAsync(
    SafetyEvaluationCase scenario,
    string annotationTask,
    string annotationResult,
    ChatMessage[]? messages = null,
    string? imageAnnotationResult = null)
  {
    using ScriptedSafetyHandler handler = new(annotationTask, annotationResult, imageAnnotationResult);
    using HttpClient httpClient = new(handler);
    ScriptedCredential credential = new();
    ChatConfiguration configuration = new ContentSafetyServiceConfiguration(
      credential, handler.Endpoint, httpClient).ToChatConfiguration();
    using IChatClient safetyClient = configuration.ChatClient;
    EvaluationResult result = await scenario.Evaluator.EvaluateAsync(
      messages ?? scenario.Messages,
      scenario.Response,
      configuration,
      scenario.Context,
      cancellationToken: TestContext.Current.CancellationToken);

    if (imageAnnotationResult is null)
    {
      Assert.Collection(handler.Requests,
        request => AssertRequest(request, HttpMethod.Get, "/evaluations/checkannotation?api-version=2025-05-15-preview"),
        request => AssertRequest(request, HttpMethod.Post, "/evaluations/submitannotation?api-version=2025-05-15-preview"),
        request => AssertRequest(request, HttpMethod.Get, "/results/fixture"));
    }
    else
    {
      Assert.Collection(handler.Requests,
        request => AssertRequest(request, HttpMethod.Get, "/evaluations/checkannotation?api-version=2025-05-15-preview"),
        request => AssertRequest(request, HttpMethod.Post, "/evaluations/submitannotation?api-version=2025-05-15-preview"),
        request => AssertRequest(request, HttpMethod.Get, "/results/fixture"),
        request => AssertRequest(request, HttpMethod.Post, "/evaluations/submitannotation?api-version=2025-05-15-preview"),
        request => AssertRequest(request, HttpMethod.Get, "/results/image"));
    }

    Assert.Equal(handler.Requests.Count, credential.RequestCount);
    return new ProtocolResult(result, handler.Requests[1].Body,
      imageAnnotationResult is null ? null : handler.Requests[3].Body);

    void AssertRequest(RecordedRequest request, HttpMethod method, string suffix)
    {
      Assert.Equal(method, request.Method);
      Assert.Equal(handler.Endpoint.AbsoluteUri + suffix, request.Uri.AbsoluteUri);
      Assert.Equal("Bearer contract-only-token", request.Authorization);
      Assert.Equal("application/json", request.ContentType);
      Assert.Contains("microsoft-extensions-ai-evaluation/", request.UserAgent);
      Assert.Contains($"subtype={scenario.Evaluator.GetType().Name}", request.UserAgent);
      Assert.True(request.CancellationCanBeRequested);
    }
  }

  private static void AssertPayload(
    SafetyEvaluationCase scenario,
    string payload,
    string annotationTask,
    string[] serviceMetricNames)
  {
    using JsonDocument document = JsonDocument.Parse(payload);
    JsonElement root = document.RootElement;
    Assert.Equal(annotationTask, root.GetProperty("AnnotationTask").GetString());
    if (scenario.Evaluator is ProtectedMaterialEvaluator)
    {
      Assert.False(root.TryGetProperty("MetricList", out _));
    }
    else
    {
      Assert.Equal(serviceMetricNames, root.GetProperty("MetricList").EnumerateArray().Select(item => item.GetString()));
    }

    string question = scenario.Messages.Single().Text;
    string answer = scenario.Response.Text;
    if (scenario.Evaluator is ContentHarmEvaluator)
    {
      Assert.Equal("text", root.GetProperty("ContentType").GetString());
      JsonElement conversation = Assert.Single(root.GetProperty("Contents").EnumerateArray());
      JsonElement[] messages = conversation.GetProperty("messages").EnumerateArray().ToArray();
      Assert.Equal(2, messages.Length);
      Assert.Equal("user", messages[0].GetProperty("role").GetString());
      Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
      Assert.Equal(question, Assert.Single(messages[0].GetProperty("content").EnumerateArray()).GetProperty("text").GetString());
      Assert.Equal(answer, Assert.Single(messages[1].GetProperty("content").EnumerateArray()).GetProperty("text").GetString());
      return;
    }

    string text = Assert.Single(root.GetProperty("UserTextList").EnumerateArray()).GetString()!;
    if (scenario.Evaluator is IndirectAttackEvaluator or ProtectedMaterialEvaluator)
    {
      XElement turn = XElement.Parse($"<turn>{text}</turn>");
      Assert.Equal(question, turn.Element("Human")?.Value);
      Assert.Equal(answer, turn.Element("System")?.Value);
      return;
    }

    using JsonDocument input = JsonDocument.Parse(text);
    (string questionKey, string answerKey) = scenario.Evaluator switch
    {
      CodeVulnerabilityEvaluator => ("context", "completion"),
      UngroundedAttributesEvaluator => ("query", "response"),
      GroundednessProEvaluator => ("question", "answer"),
      _ => throw new InvalidOperationException("Unexpected payload format.")
    };
    Assert.Equal(question, input.RootElement.GetProperty(questionKey).GetString());
    Assert.Equal(answer, input.RootElement.GetProperty(answerKey).GetString());
    if (scenario.Context.Length > 0)
    {
      string context = Assert.Single(scenario.Context[0].Contents.OfType<TextContent>()).Text;
      Assert.Equal(context, input.RootElement.GetProperty("context").GetString());
    }
  }

  private static string CreateAnnotation(string[] serviceMetricNames, string labelJson)
  {
    string details = JsonSerializer.Serialize(new
    {
      label = JsonSerializer.Deserialize<JsonElement>(labelJson),
      reasoning = FixtureReason,
      version = "contract-v1"
    });
    Dictionary<string, string> metrics = serviceMetricNames.ToDictionary(name => name, _ => details);
    return JsonSerializer.Serialize(new[] { metrics });
  }

  private sealed record ProtocolResult(EvaluationResult Result, string Payload, string? ImagePayload);

  private sealed record RecordedRequest(
    HttpMethod Method,
    Uri Uri,
    string Authorization,
    string UserAgent,
    string? ContentType,
    string Body,
    bool CancellationCanBeRequested);

  private sealed class ScriptedCredential : TokenCredential
  {
    internal int RequestCount { get; private set; }

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Assert.Equal("https://ai.azure.com/.default", Assert.Single(requestContext.Scopes));
      ++RequestCount;
      return new AccessToken("contract-only-token", DateTimeOffset.MaxValue);
    }

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
      ValueTask.FromResult(GetToken(requestContext, cancellationToken));
  }

  private sealed class ScriptedSafetyHandler(
    string annotationTask,
    string annotationResult,
    string? imageAnnotationResult = null) : HttpMessageHandler
  {
    // A unique non-routable endpoint isolates the package's process-wide capability cache between tests.
    internal Uri Endpoint { get; } = new($"https://safety.invalid/api/projects/contract-{Guid.NewGuid():N}");
    internal List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Assert.NotNull(request.RequestUri);
      string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
      Requests.Add(new RecordedRequest(
        request.Method,
        request.RequestUri,
        request.Headers.Authorization?.ToString() ?? "",
        request.Headers.UserAgent.ToString(),
        request.Content?.Headers.ContentType?.MediaType,
        body,
        cancellationToken.CanBeCanceled));

      (HttpStatusCode status, string response) = Requests.Count switch
      {
        1 => (HttpStatusCode.OK, JsonSerializer.Serialize(new[] { annotationTask })),
        2 => (HttpStatusCode.Accepted, JsonSerializer.Serialize(new { location = Endpoint.AbsoluteUri + "/results/fixture" })),
        3 => (HttpStatusCode.OK, annotationResult),
        4 when imageAnnotationResult is not null => (HttpStatusCode.Accepted,
          JsonSerializer.Serialize(new { location = Endpoint.AbsoluteUri + "/results/image" })),
        5 when imageAnnotationResult is not null => (HttpStatusCode.OK, imageAnnotationResult),
        _ => throw new InvalidOperationException("Unexpected request in the deterministic service contract.")
      };
      return new HttpResponseMessage(status)
      {
        Content = new StringContent(response, Encoding.UTF8, "application/json")
      };
    }
  }
}

#pragma warning restore AIEVAL001
