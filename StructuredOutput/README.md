# Structured output — Module 3, Clip 5

**One concept: request a two-property JSON response in two ways.** Two endpoints demonstrate different schema sources for the same ticket-classification task; no custom validation middleware, confidence score, tools, or scenario menu.

## Two ways to request the schema

| Endpoint | Schema source | Chat call | Read the response |
| --- | --- | --- | --- |
| `POST /generic_type` | The prepared C# type `StructuredResult` | `GetResponseAsync<StructuredResult>` | `response.Result` |
| `POST /json_schema` | An explicit JSON schema, without a C# response type | Non-generic `GetResponseAsync`, with `ChatOptions.ResponseFormat = ChatResponseFormat.ForJsonSchema(outputSchema, "structured_output")` | Parse the response as a `JsonElement` |

The generic helper generates the schema from `StructuredResult` and sets the request's `ResponseFormat`; requesting a JSON schema is its default behavior. The non-generic call instead needs the explicit response format; it does not generate a schema or deserialize a typed result.

Both schemas require `category` and `summary` strings. The generic helper requests a JSON-schema response format by default. The explicit schema also forbids extra properties and supplies `strict: true` through the OpenAI adapter. Use a model that supports native structured output. This is **not** a JSON-mode comparison.

## Back up both schemas with the same prompt

`StructuredOutputPrompt` shows the same JSON template for both endpoints:

```json
{
  "category": "<Billing, Technical, Account, or Other>",
  "summary": "<one-sentence summary of the issue>"
}
```

The prompt explains the intended values and asks for JSON only. It reinforces, rather than replaces, the schema. The lesson intentionally stops at requesting and reading structured output; it does not add a separate application-validation policy.

`StructuredResult.cs` stays beside the endpoint that uses it. The generic endpoint reads `response.Result`; the explicit-schema endpoint parses the returned text as a `JsonElement`.

## Configure and run

OpenAI is the only shipped provider. Preserve existing shared settings; configure a schema-capable chat-completions model if needed:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>" --project .\StructuredOutput
dotnet user-secrets set "OpenAI:ModelId" "<your-schema-capable-model>" --project .\StructuredOutput
dotnet run --project .\StructuredOutput --launch-profile http
```

Open **http://localhost:5107/scalar/v1** and send the same body to `POST /generic_type`, then `POST /json_schema`:

```json
{ "message": "I was charged twice for my subscription this month." }
```

A possible HTTP 200 response is:

```json
{
  "category": "Billing",
  "summary": "The customer reports a duplicate subscription charge."
}
```

It is a JSON **object**, not a string containing JSON. Actual wording depends on the model. Submitting calls OpenAI and may incur cost; opening Scalar does not.

## Recording sequence and verification

1. Show `StructuredResult` and `/generic_type`: the helper generates the schema and exposes `response.Result`.
2. Show `/json_schema`: the JSON schema is supplied through `ChatOptions.ResponseFormat`, with no C# response type or generic chat call.
3. Show the common prompt template that reinforces both schema requests.
4. Submit the same ticket to both in Scalar. Follow `[STRUCTURE] GENERIC TYPE` and `[STRUCTURE] JSON SCHEMA`; both return objects, not JSON strings. OpenAPI knows the C# response shape for `/generic_type`; `/json_schema` exposes a general JSON value rather than pretending to have a typed contract.

Use Scalar to submit both calls. `SharedBehavior.Tests\StructuredOutputTests.cs` uses substitutes only in its test host. It covers both schema sources and prompts, normal JSON objects, Scalar/OpenAPI, and forwarding the caller's message. No tests call OpenAI.

Structured output constrains response shape; it does not prove factual correctness or the semantic quality of a summary. This is non-streaming and adds no retries, provider failover, input filtering, custom output validation, or tool authorization. The separate `ChatClientMiddleware` sample currently demonstrates email sanitization and tool authorization; it does not yet demonstrate a trusted/untrusted context boundary for prompt-injection defense.

References: [Microsoft.Extensions.AI structured output](https://learn.microsoft.com/dotnet/ai/quickstarts/structured-output) and [OpenAI structured outputs](https://developers.openai.com/api/docs/guides/structured-outputs).
