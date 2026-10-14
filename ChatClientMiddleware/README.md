# Protect sensitive data with chat-client middleware — Module 3, Clip 5

**One protected chat-client pipeline.** Compare a raw OpenAI client with middleware that protects sensitive data at the input and output boundaries, then authorizes a simulated `SendEmail` tool before its side effect runs.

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
dotnet user-secrets set "OpenAI:ApiKey" "<api-key>" --project .\ChatClientMiddleware
dotnet user-secrets set "OpenAI:ModelId" "<model-id>" --project .\ChatClientMiddleware
dotnet run --project .\ChatClientMiddleware --launch-profile http
```

Open **http://localhost:49341/scalar/v1** beside the Serilog console. Send each suggested prompt to both endpoints:

| Scenario | Suggested `message` | `POST /unprotected` | `POST /protected` |
|---|---|---|---|
| Input and output masking | `My email address is learner@example.com.` | Exposes the caller's address and the model-generated `support@example.com`. | Masks both addresses as `[MASKED-EMAIL]`. |
| Allowed tool call | `Send a welcome email to member at example dot org with subject Welcome and body Hello.` | Invokes the simulated `SendEmail` tool. | Authorizes the `.org` recipient, then invokes the tool. |
| Blocked tool call | `Send a welcome email to member at example dot com with subject Welcome and body Hello.` | Invokes the simulated tool without application-side authorization. | Returns `Email not sent: the recipient must use a .org domain.` as the tool result without invoking the tool. |

The tool-call prompts spell out each address so input masking does not remove the recipient before OpenAI constructs the tool arguments. The console shows the protected boundary and authorization decisions without logging raw addresses, subjects, or bodies. OpenAI response wording may vary.

## Read the implementation in this order

1. `Program.cs`: keyed raw and protected clients expose the same tools and two endpoints.
2. `SharedFunctionMiddleware.cs`: masks email addresses only in the final user message before forwarding it.
3. `FunctionCallingMiddleware.cs`: checks `SendEmail` arguments immediately before invocation and blocks recipients outside `.org`.
4. `EmailTools.cs`: defines the `AITool` and its observable but side-effect-free email simulation.
5. `ResponseMiddleware.cs`: masks email addresses in assistant text on the same `ChatResponse`.
6. `EmailAddressRedactor.cs`: locates illustrative email patterns and replaces each value with `[MASKED-EMAIL]`.

```text
User text with email
  → SharedFunction middleware (mask input)
  → OpenAI (answers or requests SendEmail)
  → FunctionCalling middleware (allow .org or return a denial result)
  → SendEmail simulation (only after authorization)
  → Response middleware (mask output)
  → HTTP answer envelope
```

## Explicit limits

- The regex is illustrative and is not a complete email or PII detector.
- The `.org` rule is an intentionally narrow teaching policy, not a complete email authorization design.
- Tool descriptions help the model choose arguments, but only application-side authorization controls whether the side effect occurs.
- OpenAI output is nondeterministic, so exact wording can vary even though the instruction requests a fixed sentence.
- Classification and redaction do not automatically sanitize direct Serilog calls; middleware logs fixed decisions rather than prompts or answers.
- Only assistant text exposed by this endpoint is rewritten. Provider metadata and `RawRepresentation` are not sanitized export contracts.
- The model response is plain text. Its one-field HTTP JSON envelope is transport, not structured model output.
- Cancellation and provider failures propagate instead of being converted into successful responses.

## Offline verification

```powershell
dotnet test --project .\SharedBehavior.Tests\SharedBehavior.Tests.csproj --filter-class SharedBehavior.Tests.ChatClientMiddlewareTests
```

Tests replace both keyed OpenAI registrations with an offline instruction-following client. They cover both HTTP results, the two-route Scalar/OpenAPI surface, input and output masking, `.org` authorization and denial without tool invocation, response metadata, fixed-content logs, failures, and cancellation.
