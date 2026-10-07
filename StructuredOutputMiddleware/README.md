# Structured-output Response middleware

Shared class library for Module 3, Clip 5. It is listed under the solution's **Shared** folder; the repository-root directory matches the existing middleware projects.

`TriageResult` has just two required strings: `Category` and `Summary`. It is used by the sample's `/generic_type` endpoint. `TriageResponseMiddleware.ValidateAsync` awaits the inner chat client, requires `FinishReason.Stop`, and parses the whole document with `JsonDocument` **without depending on `TriageResult`**. It checks the two required string properties, the allowed category, and a nonblank summary. Extra/missing properties, malformed JSON, trailing content, and unusable values are rejected with `InvalidStructuredOutputException`. Property-name matching remains case-insensitive, like the typed endpoint's `JsonSerializerOptions.Web`.

Register the response callback using `.Use(TriageResponseMiddleware.ValidateAsync, null)`. Valid responses pass unchanged, retaining metadata; options and cancellation are forwarded. The library knows nothing about HTTP. The [StructuredOutput sample](../StructuredOutput/README.md) demonstrates a schema generated from a C# type at `/generic_type` and a supplied JSON schema without a C# response type at `/json_schema`. Both supply the same prompt template and map rejection to 502. After acceptance, one reads `response.Result`; the other reads JSON directly.

Keep all output acceptance here rather than duplicating it in the endpoint. This focused guard is not a full JSON Schema engine or a factual-quality guarantee; it is a completed-response policy, not live streaming validation. Tests in `SharedBehavior.Tests\StructuredOutputTests.cs` run offline.
