# Chat Context Reduction

## Course context

Module 2, Clip 4 contributes to T03 by controlling **conversation input sent to the model**. Compare unreduced, trimmed, and summarized input as three approaches to this one concern. Do not combine it with caching, token budgets, resilience, or provider switching.

`Program.cs` keeps three explicit in-memory lists: one history for each mode, shared across requests. The API owns that history; callers send only the latest message using the shared `ChatDomain.ChatRequest`. There are no conversation IDs or session-management abstractions.

All modes keep complete history locally for the comparison. `MessageCountingChatReducer` and `SummarizingChatReducer` change only the outgoing copy; they do not bound stored memory. `sentMessages`, counts, and existing Serilog logs are the evidence, not a separate statistics endpoint.

## Setup

Set `OpenAI:ApiKey` and `OpenAI:ModelId` with user secrets for this project. Chat answers and summaries both make real OpenAI calls and can incur cost. Do not put keys in source, screenshots, or request bodies.

Run `dotnet run --project .\ChatContextReduction\ChatContextReduction.csproj` from the repository root, or use its Visual Studio profile. Open Scalar at `https://localhost:49320/scalar` with a trusted development certificate, or `http://localhost:49321/scalar`.

## Main demonstration: Scalar

Keep `ChatContextOptions` at `RetainedMessageCount = 6` and `SummarizationThreshold = 4`. Use one sequential demo caller and wait for each response before the next turn. Start with empty histories by restarting the API or resetting each mode in Scalar.

1. Send the first turn to `POST /chat/unreduced` with `{"message":"My name is Morgan."}`.
2. Send the remaining five messages below to the same endpoint. Each request appends to that mode's history. Inspect the last response's `sentMessageCount` and `sentMessages` rather than reading every generated answer.
3. Repeat all six turns through `/chat/trimmed`, then `/chat/summarized`. Each mode has its own history, so the comparisons do not contaminate one another. Rehearse or prefill the early turns off-camera if needed; Scalar remains the demonstration surface.

| Turn | Message |
| --- | --- |
| 1 | My name is Morgan. |
| 2 | I am planning an API reliability workshop. |
| 3 | The workshop is in Seattle. |
| 4 | It starts on Thursday. |
| 5 | The audience already knows ASP.NET Core. |
| 6 | What details do you remember about my workshop? |

With one assistant message per completed turn, the pending input sizes are 1, 3, 5, 7, 9, and 11. The fourth trimmed request exceeds six messages. The sixth summarized request exceeds `6 + 4`, causing summary generation before the answer call. Inspect the actual counts if the provider emits a different number of messages.

- **Unreduced:** all pending history reaches the final model call.
- **Trimmed:** only the six most recent non-system messages are sent after reduction starts. The reducer needs no model call. Inspect whether early facts such as the name remain in `sentMessages`.
- **Summarized:** older messages are replaced in the outgoing copy by a generated summary plus retained recent messages. Summary text and recall quality vary; do not promise an exact count, wording, or perfect recall.

`storedMessageCount` is measured **after** appending the new answer; `sentMessageCount` describes input **before** that answer. The normal one-message difference in the unreduced case is not reduction. Character counts are text lengths, not tokenizer counts, bills, or total traffic across both model calls.

### Reset in Scalar

Use `DELETE /chat/{mode}` with mode `Unreduced`, `Trimmed`, or `Summarized` before repeating that mode. For example, `DELETE /chat/Trimmed` clears only the trimmed history and returns `mode` and `removedMessageCount`. Resetting an empty history returns zero. Reset only between requests.

Alternatively, restart the API to clear all three histories. Sending another message without clearing **appends**; it does not start a new conversation. All callers share the selected mode's history.

## Optional off-camera replay

Only when an automatic identical multi-mode replay is useful for rehearsal, run `.\ChatContextReduction\demo.ps1`. It clears each mode's **shared history**, including any turns entered through Scalar, before sending that mode's six messages sequentially. Do not send other requests during the replay. The script uses local HTTP and finite request timeouts and makes real chat and summary calls; it is not a prerequisite for the Scalar demo.

## MEAI and teaching boundaries

- MEAI 10.10.0 exposes these built-in reducers as experimental (`MEAI001`). The existing targeted opt-in is retained; no custom reducer or new library replaces them.
- The reducers preserve the first system message and filter tool-call/result content; this text-only lesson is not a tool-history reduction example. A message limit is not a hard token limit and does not necessarily preserve complete user/assistant pairs.
- Full history is retained deliberately. Summaries are not persisted as replacements, so later requests may summarize older material again. Input displayed for the final answer excludes summarizer input/output, so fewer displayed characters do not prove lower total cost.
- The three lists are intentionally shared demo state, not per-user conversations. Use one sequential caller and do not clear during a call. Session isolation, concurrent request handling, and persistent bounded storage are outside this lesson.
- Trimming can lose facts; summarization costs an extra call and can lose or distort details. This lesson demonstrates the tradeoff, not a measured latency or monetary improvement.
- Clip 5's `RagContextControl` applies input selection to external facts rather than conversation history.
