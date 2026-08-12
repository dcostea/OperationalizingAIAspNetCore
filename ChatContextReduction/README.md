# Chat Context Reduction

## Course context

Module 2, Clip 3 demonstrates the operational cost of conversational context growth. Every endpoint stores every user and assistant turn, but each mode prepares provider context differently:

1. `POST /chat/unreduced` sends the complete history.
2. `POST /chat/trimmed` applies `MessageCountingChatReducer` and keeps only recent messages.
3. `POST /chat/summarized` applies `SummarizingChatReducer` and replaces older turns with a summary.

The response exposes stored and sent message/character counts so context growth is visible without relying on a provider dashboard.

## Connection to earlier and later clips

`RateLimiting` bounded incoming request count, and `SemanticPromptCache` avoided generation for reusable prompts. This clip handles conversations that still need generation by reducing accumulated history before the provider call.

The next `RagContextControl` clip applies the same "send only what is needed" principle to external knowledge. `TokenBudgetControl` then enforces the final chat-token boundary.

## Configure OpenAI

The sample uses OpenAI for the chat response and for summaries. Store configuration in user secrets:

```powershell
dotnet user-secrets set "OpenAI:ApiKey" "YOUR_API_KEY" --project ChatContextReduction
dotnet user-secrets set "OpenAI:ModelId" "YOUR_MODEL_ID" --project ChatContextReduction
```

## Run

```powershell
dotnet run --project ChatContextReduction
```

The API listens on `https://localhost:49320` and opens Scalar at `/scalar`.

In another terminal, compare all three modes:

```powershell
./ChatContextReduction/demo.ps1
```

Each mode uses a separate conversation ID and history. Watch `storedMessageCount` continue to grow while `sentMessageCount` is bounded or compacted for the reducer modes.

## Configuration

```json
"ChatContextOptions": {
  "RetainedMessageCount": 6,
  "SummarizationThreshold": 4
}
```

`RetainedMessageCount` is the target number of recent non-system messages. The summarizer runs when the history exceeds that target by `SummarizationThreshold` messages.

## What to observe

- The API owns conversation state; `IChatClient` remains stateless.
- Full history is retained in process for comparison, even when less context is sent.
- Trimming is cheap and predictable, but forgotten details cannot influence the answer.
- Summarization retains compressed meaning, but crossing the threshold causes an additional model call with extra latency and token cost.
- Histories are process-local and disappear when the application restarts.
- Requests for the same conversation are serialized to preserve turn order.

## Experimental API

Chat reduction is currently marked experimental by `Microsoft.Extensions.AI` as `MEAI001`. This project suppresses only that warning because reducers are the concept being demonstrated.

## Clear a conversation

```powershell
Invoke-RestMethod https://localhost:49320/chat/trimmed/demo-trimmed `
  -Method Delete `
  -SkipCertificateCheck
```
