# Structured Response Validation

This .NET 10 ASP.NET Core sample requests a typed, schema-constrained response from the model and then applies application-level validation that the schema cannot express. It supports the course objective of applying output validation strategies to secure AI-enabled endpoints.

## What the sample demonstrates

- `GetResponseAsync<TriageResult>` asks the model for structured output matching a C# type — the schema constrains the **shape** of the response.
- `TryGetResult` catches malformed JSON without throwing, mapping parse failures to a `502 Bad Gateway` problem response.
- `TriageResultValidator` applies semantic checks the schema cannot enforce:
  - the category must belong to a fixed whitelist;
  - the confidence must be inside the `[0, 1]` range;
  - the summary must not be empty and must not merely echo the input back.
- Validation failures are logged with stable violation codes and surfaced as generic `502` problem details. Raw model output and model-provided values are not logged or returned.

The interactive sample uses a real OpenAI client. Automated tests can inject scripted malformed and semantically invalid responses to verify failure paths deterministically.

## Configure the provider

Store credentials with user secrets:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<your-api-key>"
dotnet user-secrets set "OpenAI:ModelId" "<your-model-id>"
```

## Run the sample

```powershell
dotnet run --project StructuredResponseValidation
```

Call the endpoint:

```powershell
curl.exe -X POST "http://localhost:5107/triage" -H "Content-Type: application/json" -d '{ "message": "I was charged twice for my subscription this month." }'
```

Expected response:

```json
{
  "category": "Billing",
  "confidence": 0.95,
  "summary": "The customer reports a duplicate subscription charge."
}
```

## Why schema alone is not enough

Structured output guarantees that a response parses into the requested type, but a well-formed answer can still be semantically invalid: a category outside the supported set, a confidence of `1.7`, or a "summary" that just repeats the user's text. Treating model output as untrusted input — parse first, then validate content — is the same defensive posture applied to any external system, and it prevents invalid model output from flowing into downstream business logic.
