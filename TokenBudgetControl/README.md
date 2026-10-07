# Provider token limit and API token budget

Compare a provider-owned token limit with an API-owned token budget (T03). `/chat/unprotected` calls `FakeChatClient` directly. `/chat/protected` uses **token-budget middleware → FakeChatClient**. No credentials or paid calls are needed.

## Run

```powershell
dotnet run --project .\TokenBudgetControl
```

Open `http://localhost:49483/scalar` or trusted HTTPS at `https://localhost:49482/scalar`. Keep Serilog visible; use checked-in settings and no other traffic.

## Scalar walkthrough

Use `{"message":"Are you AI?"}` for every request. The fake provider estimates two input and two output tokens, while the API reserves two input plus a five-token output allowance.

1. Start fresh. Send four requests promptly to `POST /chat/unprotected`:

| Request | Body | Expected evidence |
| --- | --- | --- |
| 1–3 | `{"message":"Are you AI?"}` | Provider admits four estimated tokens; `200` |
| 4 | `{"message":"Are you AI?"}` | Provider returns `429` with `source: provider`; provider call already happened |

2. Restart. Send three requests promptly to `POST /chat/protected`:

| Request | Body | Expected evidence |
| --- | --- | --- |
| 1 | `{"message":"Are you AI?"}` | API reserves 7 tokens, 13/20 remain; provider returns `200` |
| 2 | `{"message":"Are you AI?"}` | API reserves 7 tokens, 6/20 remain; provider returns `200` |
| 3 | `{"message":"Are you AI?"}` | API returns `429` with `source: api`; provider skipped |

`[HTTP REQUEST #n]` and `[HTTP RESPONSE #n]` pair each handler invocation, including budget rejections. Unlike API rate limiting, the endpoint has started; the chat-client middleware stops provider work.

Repeating a prompt also needs a reservation: no response cache is configured. Requests are not queued. Rejected requests consume no permits; admitted reservations remain spent until the window resets. If a reset occurs during the take, restart and repeat promptly.

## Arithmetic and limits

- Checked-in provider limit: 12 estimated tokens per 10 seconds. The fake echo provider estimates both input and output from text length.
- Checked-in API budget: 20 estimated tokens per 10 seconds, with a five-token estimated output allowance.
- Input estimate: sum `text.Length / 4` using integer division, minimum one for nonblank messages and zero for blank messages. This is not a tokenizer.
- A request larger than the entire window budget is rejected even when the window is fresh. Problem Details explains whether the estimate exceeds the whole budget or only the remaining permits.
- The output allowance is **not an output cap**: no `MaxOutputTokens` is set. Actual output can exceed the reservation.
- Estimates are not billed usage. No reconciliation or refund occurs for unused allowance, provider failure, or cancellation. Remaining permits in logs are a snapshot.
- This budget is shared within one process. It does not account separately for SDK retries, embeddings, summaries, or tools.
- There is no `Retry-After` header, `/stats`, or PowerShell demo script. Use Scalar, numbered logs, and the `429` response.
