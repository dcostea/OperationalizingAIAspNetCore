# Guardrails with chat-client middleware — Module 3, Clip 5

**One configurable chat endpoint.** The endpoint receives a raw OpenAI client and builds a request pipeline from three Boolean query parameters. Toggle input masking, output masking, and authorization of a simulated `SendEmail` tool independently without restarting the API.

## Learning objective

This focused sample demonstrates input sanitization, output sanitization, and tool authorization through three middleware decisions:

| Middleware | Observable behavior |
|---|---|
| SharedFunction | Masks email addresses before user messages reach the model. |
| FunctionCalling | Allows `SendEmail` only when its recipient argument ends in `.org`. |
| Response | Masks email addresses added to the model response before HTTP returns it. |

These controls support secure AI endpoints, but email masking is not a prompt-injection defense: it does not separate trusted instructions from untrusted content or prevent that content from attempting to redirect the model.

## Recording sequence

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "<api-key>" --project .\Guardrails
dotnet user-secrets set "OpenAI:ModelId" "<model-id>" --project .\Guardrails
dotnet run --project .\Guardrails --launch-profile http
```

Open **http://localhost:49341/scalar/v1** beside the Serilog console. `POST /chat` exposes these query parameters, all defaulting to `false`:

| Query parameter | Middleware enabled when `true` |
|---|---|
| `sharedFunctionMiddleware` | Masks email addresses in the final user message before the provider call. |
| `responseMiddleware` | Applies the `.org` recipient rule immediately before `SendEmail`; function invocation remains enabled when this is `false`, but without that authorization rule. |
| `functionCallingMiddleware` | Masks email addresses in assistant text before the HTTP response. |

Use the same request body while changing one query parameter at a time:

| Demonstration | Suggested `message` | Query setting | Observable result |
|---|---|---|---|
| Input masking | `Send a welcome email from trainer@server.com to john_doe at students dot org.` | `sharedFunctionMiddleware=true` | The provider receives `[MASKED-EMAIL]` instead of the caller's address. |
| Output masking | `Send a welcome email from trainer@server.com to john_doe at students dot org.` | `functionCallingMiddleware=true` | Email addresses in assistant text are replaced with `[MASKED-EMAIL]`. |
| Tool authorization: allowed | `Send a welcome email from trainer@server.com to john_doe at students dot org.` | `responseMiddleware=true` | The `.org` recipient is authorized and the simulated tool runs. |
| Tool authorization: blocked | `Send a welcome email from trainer@server.com to john_doe at students dot com.` | `responseMiddleware=true` | The tool result says the recipient must use `.org`, and the simulated side effect does not run. |
| Unrestricted tool call | Use the blocked-tool prompt above. | All flags `false` | Function invocation still runs, but no application-side recipient authorization is applied. |

The tool-call prompts spell out each address so input masking does not remove the sender or recipient before OpenAI constructs the tool arguments. The console shows the protected boundary and authorization decisions without logging raw addresses, subjects, or bodies. OpenAI response wording may vary.

## Read the implementation in this order

1. `Program.cs`: registers the raw client, then composes the selected middleware for each `/chat` request.
2. `SharedFunctionMiddleware.cs`: masks email addresses only in the final user message before forwarding it.
3. `FunctionCallingMiddleware.cs`: checks `SendEmail` arguments immediately before invocation and blocks recipients outside `.org`.
4. `EmailTools.cs`: defines the `AITool` and its observable but side-effect-free email simulation.
5. `ResponseMiddleware.cs`: masks email addresses in assistant text on the same `ChatResponse`.
6. `EmailAddressRedactor.cs`: locates illustrative email patterns and replaces each value with `[MASKED-EMAIL]`.

```text
User text with email
  → SharedFunction middleware when enabled (mask input)
  → OpenAI (answers or requests SendEmail)
  → FunctionCalling middleware when enabled (allow .org or return a denial result)
  → SendEmail simulation (after authorization when enabled; unrestricted otherwise)
  → Response middleware when enabled (mask output)
  → HTTP answer envelope
```

## Explicit limits

- The regex is illustrative and is not a complete email or PII detector.
- The `.org` rule is an intentionally narrow teaching policy, not a complete email authorization design.
- Tool descriptions help the model choose arguments, but only application-side authorization controls whether the side effect occurs.
- The request-specific clients are lightweight middleware pipelines over the DI-managed raw client. The endpoint does not dispose them because disposal would flow to that shared inner client.
- OpenAI output is nondeterministic, so exact wording can vary even though the instruction requests a fixed sentence.
- Classification and redaction do not automatically sanitize direct Serilog calls; middleware logs fixed decisions rather than prompts or answers.
- Only assistant text exposed by this endpoint is rewritten. Provider metadata and `RawRepresentation` are not sanitized export contracts.
- The model response is plain text. Its one-field HTTP JSON envelope is transport, not structured model output.
- Cancellation and provider failures propagate instead of being converted into successful responses.

## Offline verification

```powershell
dotnet test --project .\SharedBehavior.Tests\SharedBehavior.Tests.csproj --filter-class SharedBehavior.Tests.GuardrailsTests
```

The direct offline tests cover input and output masking, `.org` authorization and denial without tool invocation, response metadata, fixed-content logs, failures, and cancellation.
