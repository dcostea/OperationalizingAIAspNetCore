# API rate limiting

Compare provider rejection with API admission control (T03). The provider is an in-process `FakeChatClient`; no credentials or paid calls are needed.

## Run

```powershell
dotnet run --project .\RateLimiting
```

Open `http://localhost:49481/scalar` or trusted HTTPS at `https://localhost:49480/scalar`. Keep Serilog visible. Start a fresh process with checked-in settings and no other traffic.

## Scalar walkthrough

Use `{"message":"Explain rate limiting."}` for both routes.

| Step | Action | Expected evidence |
| --- | --- | --- |
| 1 | Send six `POST /chat/unprotected` requests within ten seconds. | Five `200` responses, then `429` with `source: provider` and `PROVIDER REJECTED`. |
| 2 | Wait at least eleven seconds without traffic. | The fake provider's window can recover. |
| 3 | Send four `POST /chat/protected` requests within one ten-second window. | Three `200` responses, then `429` with `source: api` and `[API RATE LIMIT] API REJECTED`. |

The fake's configured 30 requests/minute becomes five per ten-second evaluation window. The API independently allows three requests per ten seconds, with no queue.

`[HTTP REQUEST #n]` and `[HTTP RESPONSE #n]` count handler executions across both routes. An API rejection has **no handler request number**: neither the endpoint nor provider ran. A provider rejection has a numbered request/response pair.

The API rejection includes `Retry-After` when the limiter supplies an estimate; the fake-provider rejection does not. The header is not a guarantee that the next call will succeed.

## Boundaries

- Explain first, send each sequence promptly, then inspect logs. If a window resets mid-sequence, restart and repeat.
- API and provider windows are independent. An admitted request can still receive a provider `429`.
- One shared, process-local limit applies only to `/chat/protected`; it is not per-caller, distributed, or an authentication policy.
- Request permits do not measure token spend or SDK-internal retries. No cache, token budget, or resilience pipeline is composed here.
- Use Scalar and logs; there is no `/stats` endpoint or PowerShell demo script. Offline tests inspect provider counters to verify rejected requests skip provider work.
