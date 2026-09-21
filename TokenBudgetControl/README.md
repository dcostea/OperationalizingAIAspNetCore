# Chat token budget

Reserve estimated tokens before provider work (T03). The pipeline is **token-budget middleware → FakeChatClient**. No credentials or paid calls are needed.

## Run

```powershell
dotnet run --project .\TokenBudgetControl
```

Open `http://localhost:49483/scalar` or trusted HTTPS at `https://localhost:49482/scalar`. Keep Serilog visible; use checked-in settings and no other traffic.

## Scalar walkthrough

1. Start fresh. Send `{"message":"1234"}` to `POST /chat`: the log shows an estimate of `1 + 5 = 6` tokens.
2. Restart. Send `{"message":"12345678901234567890"}`: the estimate is `5 + 5 = 10` tokens. Equal request counts do not mean equal token demand.
3. Restart again. Send these bodies promptly within one 10-second window:

| Request | Body | Expected evidence |
| --- | --- | --- |
| 1 | `{"message":"11111111111111111111"}` | `ADMITTED`, estimate 10, remaining 10/20; `200` |
| 2 | `{"message":"22222222222222222222"}` | `ADMITTED`, estimate 10, remaining 0/20; `200` |
| 3 | `{"message":"33333333333333333333"}` | `REJECTED`, estimate 10, remaining 0/20; `429`, provider skipped |

`[HTTP REQUEST #n]` and `[HTTP RESPONSE #n]` pair each handler invocation, including budget rejections. Unlike API rate limiting, the endpoint has started; the chat-client middleware stops provider work.

Repeating a prompt also needs a reservation: no response cache is configured. Requests are not queued. Rejected requests consume no permits; admitted reservations remain spent until the window resets. If a reset occurs during the take, restart and repeat promptly.

## Arithmetic and limits

- Checked-in settings: 20 tokens per 10 seconds, with a five-token estimated output allowance.
- Input estimate: sum `text.Length / 4` using integer division, minimum one for nonblank messages and zero for blank messages. This is not a tokenizer.
- A request larger than the entire window budget is rejected even when the window is fresh. Problem Details explains whether the estimate exceeds the whole budget or only the remaining permits.
- The output allowance is **not an output cap**: no `MaxOutputTokens` is set. Actual output can exceed the reservation.
- Estimates are not billed usage. No reconciliation or refund occurs for unused allowance, provider failure, or cancellation. Remaining permits in logs are a snapshot.
- This budget is shared within one process. It does not account separately for SDK retries, embeddings, summaries, or tools.
- There is no `Retry-After` header, `/stats`, or PowerShell demo script. Use Scalar, numbered logs, and the `429` response.
