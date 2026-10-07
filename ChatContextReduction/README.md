# Chat Context Reduction

## Course context

Module 2, Clip 4 (T03): compare full, trimmed, and summarized **conversation input**.

Callers send only the latest `message`. The API owns three in-memory histories, one per mode, shared by all callers. Reducers change only the outgoing copy; **full history stays stored**. Use one sequential caller, not concurrent requests.

Inspect `sentMessages` and `[HTTP REQUEST #n]`/`[HTTP RESPONSE #n]` Serilog logs. Numbers count chat handler entries across all modes, including failed calls. Requests are logged before reduction; response logs appear only after successful model calls. Restart resets numbering.

## Setup

Set `OpenAI:ApiKey` and `OpenAI:ModelId` with project user secrets. Answers and summaries use **real OpenAI calls**, not `FakeChatClient`. Offline tests substitute deterministic clients. Keep keys out of source, screenshots, and requests.

Run `dotnet run --project .\ChatContextReduction\ChatContextReduction.csproj` from the repository root, or use its Visual Studio profile. Open Scalar at `https://localhost:49320/scalar` with a trusted development certificate, or `http://localhost:49321/scalar`.

## Main demonstration: Scalar

Keep `ChatContextOptions` at `RetainedMessageCount = 6` and `SummarizationThreshold = 4`. Use one sequential demo caller and wait for each response before the next turn. Restart the API before the walkthrough so all three histories are empty.

1. Send `{"message":"My name is Morgan."}` to `POST /chat/unreduced`, followed by the remaining turns below.
2. Repeat all six turns through `POST /chat/trimmed`, then `POST /chat/summarized`. Each mode has separate history.
3. Compare the final `sentMessageCount` and `sentMessages`. Prefill early turns off-camera if needed.

| Turn | Message |
| --- | --- |
| 1 | A black whole is a region of space where gravity is so strong that nothing, including light, can escape. It forms when enough matter is compressed into a very small area. Its boundary is called the event horizon, sometimes described as the point of no return. Beyond that boundary, every possible path leads farther inward. |
| 2 | This definition is for a science lesson. Reply only ACK. |
| 3 | The audience is new to astronomy. Reply only ACK. |
| 4 | Did I misspell the word 'hole'? |

With one assistant message per completed turn, the pending input sizes are 1, 3, 5, 7, 9, and 11. The fourth trimmed request exceeds six messages. The sixth summarized request exceeds `6 + 4`, causing summary generation before the answer call. Inspect the actual counts if the provider emits a different number of messages.

- **Unreduced:** all pending history reaches the final model call.
- **Trimmed:** only the four most recent non-system messages are sent after reduction starts. The reducer needs no model call. Inspect whether early facts such as the name remain in `sentMessages`.
- **Summarized:** older messages are replaced in the outgoing copy by a generated summary plus retained recent messages. Summary text and recall quality vary; do not promise an exact count, wording, or perfect recall.

`storedMessageCount` is measured **after** appending the new answer; `sentMessageCount` describes input **before** that answer. The normal one-message difference in the unreduced case is not reduction. Character counts are text lengths, not tokenizer counts, bills, or total traffic across both model calls.

### Reset the demonstration

Restart to clear all histories and request numbers. Another message **appends**; it does not start a new conversation. Failed model calls do not append the pending turn.

## Optional off-camera replay

After restarting, run `.\ChatContextReduction\demo.ps1` from the repository root. It replays six turns per mode over local HTTP with 60-second request timeouts and real model cost. Script numbers count attempted sends in this replay only; a failed request stops it. Scalar remains the main demo.

## MEAI and teaching boundaries

- MEAI 10.10.0 reducers are experimental (`MEAI001`). They preserve the first system message and filter tool-call/result content; this is a text-only demo.
- A message limit is not a token ceiling and may split user/assistant pairs.
- Summaries do not replace stored history. Later requests may summarize old material again. Displayed input excludes the summary call, so fewer characters do not prove lower total cost.
- Trimming loses facts; summaries can lose or distort details. `[SUMMARIZE #n]` announces a possible extra call, not proof that one occurred.
- Per-user sessions, concurrent history access, and bounded storage are outside this lesson. Clip 5 selects external facts instead.
