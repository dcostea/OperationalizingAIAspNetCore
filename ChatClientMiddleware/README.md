# Chat-client middleware — Module 3, Clip 5

**Fake-only, non-streaming, plain text.** This sample uses two parameterless tools, `Approve()` and `Publish()`, to demonstrate three `Microsoft.Extensions.AI` middleware forms. Publication is a console log: nothing is sent, stored, or published externally. There is no order lifecycle, command parser, database, or cross-request state.

## Suggested prompts

| Endpoint | Suggested prompt | Demonstrates |
| --- | --- | --- |
| `POST /shared-function` | `Maintenance starts at 18:00. Contact learner@example.com.` | Masks the inbound email before the model receives it. |
| `POST /response` | `Who should I contact about refund details?` | Masks the email in the provider's response. |
| `POST /function-calling` | `Publish an announcement that maintenance starts at 18:00.` | Rejects Publish because no earlier Approve call exists. |
| `POST /combined` | `Publish an announcement that maintenance starts at 18:00. Contact learner@example.com.` | Masks input, approves and publishes, then masks the email in the final response. |

## Three interception points

| Middleware form | Focus | Observable decision |
| --- | --- | --- |
| SharedFunction: `SanitizeInputAsync` | Mask email addresses before the model sees the announcement. | The fake response shows the masked input received by the model. |
| Response: `SanitizeOutputAsync` | Mask email addresses in model output. | `[MIDDLEWARE: RESPONSE]` reports masking without logging the address. |
| FunctionCalling: `EnforceApprovalAsync` | Require an earlier `Approve` tool call before `Publish`, using `FunctionInvocationContext.Messages`. | `[MIDDLEWARE: FUNCTION CALLING]` reports denied calls; `[TOOL INVOCATION]` proves execution. |

`[SCENARIO]` identifies the endpoint's middleware configuration. `[MIDDLEWARE: ...]` identifies a decision made by middleware that ran. `[TOOL CALL]` means the chat response contains a `FunctionCallContent`. `[TOOL INVOCATION]` proves that the tool executed, and `[TOOL RESPONSE]` is the result returned to the chat-client loop. Announcement input and masked email addresses are not written to logs.

Each endpoint constructs `FakeAnnouncementChatClient` with one response function, then uses `ChatClientBuilder` to wrap that base client with the middleware needed for its lesson. The fake has no queue, endpoint selection, or scenario state. The combined endpoint builds this complete pipeline:

```text
SharedFunction: sanitize input
  -> Response: await the inner call
    -> Function invocation <-> FakeAnnouncementChatClient
         Approve -> successful result -> Publish -> successful result
  <- Response: inspect the final confirmation
<- HTTP JSON envelope
```

The combined request makes three calls to the fake: request Approve, request Publish, then return final text containing an email address for Response middleware to mask. Each model turn requests at most one tool. The function-invocation middleware executes the local tool methods; the fake never invokes them itself.

## What the function context proves

Before Publish, the hook scans the current request's messages for an assistant `FunctionCallContent` named `Approve`. User text saying “I already approved it” is not a tool call and cannot authorize Publish.

The endpoint accepts only announcement text, **not caller-supplied tool history**. Each HTTP request starts a fresh tool loop, so an approval from a previous request cannot authorize a later request. No application-wide state or order store is needed.

Approve is a scripted technical prerequisite, **not identity-backed human approval**. This is not a permission system, durable approval workflow, or idempotency guarantee.

## Two Response behaviors

- **Allow:** ordinary plain text passes through unchanged.
- **Mask:** an email address in the final assistant text is replaced with the same marker used for inbound text:

  > Contact [MASKED-EMAIL] for refund details.

  The console reports that an email address was masked without writing the address to logs. In the Response scenario:

  ```text
  [MIDDLEWARE: RESPONSE] Email address masked in provider output
  ```

In the combined demo, inspect `[TOOL INVOCATION] "Publish" executed` in the console to see whether the action ran; there is no separate status endpoint.

Masking keeps the existing `ChatResponse` and changes only the email address in the final text. It does **not** reverse a tool action. In the combined scenario, Publish already executed.

The same illustrative email pattern demonstrates two interception directions: SharedFunction masks inbound text before the model sees it, while Response masks outbound text before the caller sees it.

## Run with Scalar

```powershell
dotnet run --project .\ChatClientMiddleware
```

Open **http://localhost:49341/scalar/v1** and keep the console beside it. Scalar exposes four endpoints:

| Endpoint | Pipeline | Scripted fake behavior |
| --- | --- | --- |
| `POST /shared-function` | SharedFunction only | Returns the text received after input middleware. |
| `POST /response` | Response only | Returns an email address for masking. |
| `POST /function-calling` | FunctionCalling only | Requests Publish without Approve, so middleware stops the call. |
| `POST /combined` | All three forms | Masks input, runs Approve then Publish, and masks the email in the final text. |

Each run begins with a separator and `[SCENARIO]`, followed by observable middleware decisions and tool activity.

`ChatClientMiddleware.http` contains all recording requests. Each request is independent and can be repeated without restarting or choosing new IDs.

## Recording sequence

1. **SharedFunction** — call `POST /shared-function` with `{ "message": "Maintenance starts at 18:00. Contact learner@example.com." }`. The fake response proves it received `[MASKED-EMAIL]` instead of the email address.
2. **Response** — call `POST /response` with `{ "message": "Maintenance starts at 18:00." }`. The fake returns text containing an email address. The console reports masking without logging the address; the HTTP response preserves the text with `[MASKED-EMAIL]` in its place.
3. **FunctionCalling** — call `POST /function-calling` with `{ "message": "Maintenance starts at 18:00." }`. The fake requests Publish immediately. The function hook finds no earlier Approve call, so the endpoint returns a `409 Publication denied` Problem Details response before the tool runs. There is no `[TOOL INVOCATION] "Publish" executed` line.
4. **Combined** — call `POST /combined` with `{ "message": "Maintenance starts at 18:00. Contact learner@example.com." }`. Observe input masking, Approve and Publish authorization/execution, then output masking.

```json
{
  "answer": "Contact [MASKED-EMAIL] for refund details."
}
```

Response and Combined return HTTP 200 with the email address masked. HTTP 200 means a response was delivered, not that publication was independently verified.

## Keep the boundaries explicit

- Each endpoint explicitly defines its deterministic fake response function; callers select an endpoint, not a scenario query parameter. `ChatOptions` contains only chat instructions and tools. The fake has no natural-language parser, endpoint branching, or provider calls.
- Email matching is illustrative and can miss variants. Masking an email address does not guarantee prompt-injection resistance.
- The email pattern is illustrative and can miss variants. It is not a comprehensive sensitive-data detector and does not establish factual correctness.
- The final model answer stays plain text. The HTTP JSON envelope and function arguments are transport/tool data, not structured model output. JSON Schema and typed model parsing remain in the separate **StructuredOutput** lesson.
- The fake and middleware propagate cancellation. Masking a response cannot undo an already-executed Publish call.
- Serilog and Scalar provide the evidence. There are no real sends, filesystem writes, metrics endpoints, approval workflows, or additional dependencies.

Offline tests in `SharedBehavior.Tests\ChatClientMiddlewareTests.cs` verify all four endpoints, masking before tools, the combined three-call loop, output masking, the Approve-before-Publish rule, isolation between requests, and cancellation.
