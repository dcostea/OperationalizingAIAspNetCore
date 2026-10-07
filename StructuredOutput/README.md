# Structured output — Module 3, Clip 5

**One concept: request a two-property JSON response and guard it with Response middleware.** Two endpoints demonstrate different schema sources for the same ticket-classification task; no confidence score, tools, or scenario menu.

## Two ways to request the schema

| Endpoint | Schema source | Chat call | Read the accepted response |
| --- | --- | --- | --- |
| `POST /generic_type` | The prepared C# type `TriageResult` | `GetResponseAsync<TriageResult>` | `response.Result` |
| `POST /json_schema` | An explicit JSON schema, without a C# response type | Non-generic `GetResponseAsync`, with `ChatOptions.ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "ticket_triage")` | `JsonDocument`, then return a cloned `JsonElement` |

The generic helper generates the schema from `TriageResult` and sets the request's `ResponseFormat`. `useJsonSchemaResponseFormat: true` makes that choice explicit. Do not also set `ResponseFormat` for this call: the helper replaces it. The non-generic call instead needs the explicit response format; it does not generate a schema or deserialize a typed result.

Both schemas require `category` and `summary` strings and forbid extra properties. Both request `strict: true` through the OpenAI adapter; use a model that supports native structured output. This is **not** a JSON-mode comparison. Setting the generic helper's `useJsonSchemaResponseFormat` to `false` would request JSON mode and add schema instructions to the prompt, rather than provider-enforced schema compliance; that fallback is not demonstrated here.

## Back up both schemas with the same prompt

`TriagePrompt` shows the same JSON template for both endpoints:

```json
{
  "category": "<Billing, Technical, Account, or Other>",
  "summary": "<one-sentence summary of the issue>"
}
```

The prompt explains the intended values and asks for JSON only. It reinforces, rather than replaces, the schema. Allowed category values and a nonblank summary remain application-level checks; the requested schemas only constrain the shape and types.

## Guard both responses in shared middleware

Register `.Use(TriageResponseMiddleware.ValidateAsync, null)` once. The guard requires a normally completed response, parses the whole document with `JsonDocument` **without deserializing `TriageResult`**, checks the required string properties and allowed category, and requires a nonblank summary. Missing/extra properties, wrong types, malformed JSON, multiple JSON objects, trailing commentary, and incomplete output are rejected before returning from either chat call.

```text
Prompt + schema request -> OpenAI -> shared Response middleware -> accepted ChatResponse
                                               |                         |
                                               |             +-----------+-----------+
                                               |             |                       |
                                               |       response.Result        JsonDocument
                                               |        /generic_type         /json_schema
                                               |             |                       |
                                               |             +----> JSON object <----+
                                               +-> exception -> endpoint maps HTTP 502
```

**All output acceptance belongs to the middleware.** Neither endpoint repeats finish, shape, category, or summary checks. The typed endpoint converts accepted JSON into `TriageResult`; the schema endpoint reads accepted JSON into a cloned `JsonElement` that remains valid after the document is disposed. Both catch `InvalidStructuredOutputException` to produce 502 ProblemDetails.

The second JSON read in each endpoint is conversion for the HTTP response, not another acceptance policy. The guard keeps case-insensitive property-name matching consistent with the typed path's `JsonSerializerOptions.Web`. It preserves the original `ChatResponse` and provider metadata. This focused policy checks the ticket template; it is not an arbitrary JSON Schema validator.

## Shared project layout

`StructuredOutputMiddleware\StructuredOutputMiddleware.csproj` is listed under the solution's **Shared** folder, like `CostControlMiddleware` and `ResiliencyMiddleware`. Its source directory is at the repository root, following those projects' existing layout.

- `TriageResult.cs`: the two-property contract used by the generic endpoint.
- `TriageResponseMiddleware.cs`: completed-response parsing and value checks.
- `InvalidStructuredOutputException.cs`: one rejection signal; no ASP.NET Core dependency.

`StructuredOutput` references this library. The library does not depend on the web project, and HTTP status mapping stays in `Program.cs`.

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

1. Show `TriageResult` and `/generic_type`: the helper generates the schema and exposes `response.Result`.
2. Show `/json_schema`: the JSON schema is supplied through `ChatOptions.ResponseFormat`, with no C# response type or generic chat call.
3. Show the common prompt template and shared Response middleware; neither endpoint owns acceptance checks.
4. Submit the same ticket to both in Scalar. Follow `[STRUCTURE] GENERIC TYPE` and `[STRUCTURE] JSON SCHEMA`; both return objects, not JSON strings. OpenAPI knows the C# response shape for `/generic_type`; `/json_schema` exposes a general JSON value rather than pretending to have a typed contract.
5. Inspect deterministic malformed-JSON/unknown-category/blank-summary tests for rejection in both endpoints. The middleware throws; each endpoint maps that to **502**, title `Invalid structured output`, without inventing a result.

Use Scalar to submit both calls and check blank-input rejection. `SharedBehavior.Tests\StructuredOutputTests.cs` uses substitutes only in its test host, with the same shared middleware. It covers both schema sources and prompts, normal JSON objects, complete output rejection, metadata preservation, cancellation, Scalar/OpenAPI, and HTTP mapping. No tests call OpenAI.

The guard enforces this template and selected values, not factual correctness or the semantic quality of a summary. This is non-streaming and adds no retries, provider failover, input filtering, or tool authorization. Cancellation and provider failures propagate; they are not converted into accepted output. Provider failures remain separate generic 500 errors. The separate `ChatClientMiddleware` sample still introduces middleware forms using plain-text responses.

References: [Microsoft.Extensions.AI structured output](https://learn.microsoft.com/dotnet/ai/quickstarts/structured-output) and [OpenAI structured outputs](https://developers.openai.com/api/docs/guides/structured-outputs).
