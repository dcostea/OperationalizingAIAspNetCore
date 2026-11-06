# Module 4, Clip 3 - capacity testing and scale-out

This **Fake-only capacity laboratory** uses a Bootstrap/vanilla JavaScript page to visualize concurrent HTTP requests and measure whether one or three real API processes meet a workload target. `demo.ps1` remains an optional PowerShell driver. No real or paid provider is called.

- Each replica starts with one concurrency permit. The browser can set **1, 2, or 3 concurrent calls per API** before a test.
- The shared fake echoes the prompt after **400 ms**. Only admitted requests invoke `IChatClient`; a full replica rejects immediately with HTTP 429.
- Run the same workload first against one replica, then three, keeping the per-API limit and targets fixed within the comparison.

Requests go directly to replica URLs in round-robin order. This simulates traffic distribution, not a real ingress/autoscaler.

## The chat call inside the capacity boundary

The project references the existing `FakeChatClientTool` library rather than creating another fake or a provider service. `AddChatClient` registers one **unkeyed `IChatClient`** backed by the shared `FakeChatClient`. There is no provider selector or provider query parameter.

`FakeChatClientOptions` in `appsettings.json` contains `Scenario: "None"` and `LatencyMs: 400`. The delay belongs to the fake client, **not** the endpoint. `CapacityOptions` binds the `CapacityOptions` section's startup settings: `Replica` and `MaxConcurrency`. The local browser origins allowed to call the replicas are listed separately under `Cors:AllowedOrigins`. `Program.cs` follows this sequence:

1. Under a shared lock, check the active-call count against the runtime limit; return 429 immediately if full, otherwise increment the count before invoking the chat client.
2. Send the request message to `IChatClient.GetResponseAsync`, forwarding request cancellation.
3. Return `response.Text` as `answer`, alongside the serving `replica`.
4. Decrement the active-call count under the same lock in `finally`, including on cancellation or client failure.

Serilog records capacity changes and rejections without logging every successful request. The response identifies the serving replica. The answer is an echo, not a quality evaluation.

### Configure concurrency per API

**Burst size** and **Concurrency per API** are independent controls. A burst of three offers three requests at once; a per-API limit of one admits only one overlapping call on each process. Changing the limit does not change the burst size or start more processes.

Before warmups, the browser applies the selected limit to each participating replica with a query-only request, for example:

```http
POST http://localhost:61384/capacity?maxConcurrency=2
```

There is **no request DTO and no JSON body** for `/capacity`. Supported values are 1, 2, and 3; unsupported values return **400**. Only an idle replica accepts a change; a busy replica returns **409**. Both endpoints in `Program.cs` share a lock, an active-call counter, and a runtime limit. Admission increments the counter only if capacity is available; `finally` decrements it. There is no separate limiter class, waiting queue, or semaphore to replace or dispose, and the limit can change only when the counter is zero. The lock protects only these short state updates, never the model call.

`MinDemoConcurrency` and `MaxDemoConcurrency` in `Program.cs` name the fixed teaching limits that match the browser choices. They are separate from `CapacityOptions:MaxConcurrency`, which sets the startup permit count.

This is a **per-process runtime setting**, not an edit to `appsettings.json`; restarting a process restores its startup configuration. Test 1 API configures only the primary replica. Test 3 APIs configures all three replicas before their warmups. Run **one local experiment at a time**, without competing browser tabs, manual chat calls, or capacity changes. This is a local teaching control, not a production administration API.

## Run the web demonstration

From the repository root, start these **three separate terminals** (or use the corresponding Visual Studio launch profiles):

```text
dotnet run --project .\CapacityTesting --launch-profile CapacityTesting
dotnet run --project .\CapacityTesting --launch-profile Replica2
dotnet run --project .\CapacityTesting --launch-profile Replica3
```

Open **http://localhost:61384**. **Test 1 API** needs only the primary process and sends no requests to the other two. **Test 3 APIs** tests all three immediately and requires all three processes. Each completed test appends one row to the results table, including repeated tests of the same configuration. Run Test 1 API and then Test 3 APIs with unchanged workload and targets to compare them visually. Results remain in page memory until **Clear results** or refresh; there is no Compare button or browser storage. The buttons send requests; they do not start processes. No PowerShell script is needed for the UI. Ports 61384, 61385, and 61386 identify three real API processes; local CORS permits the primary page to call the other two. Keep the primary page on port 61384. Stop each terminal with Ctrl+C when finished.

The compact dashboard keeps controls on the left and a **REQUESTS** pool above the API panels/results on the right. REQUESTS and the API panels have fixed heights and scroll internally, so dispatching boxes does not shift the layout. The API panels are 320px tall. Numbered request boxes keep the same size regardless of request count; larger workloads scroll inside the panels instead of shrinking the boxes. **Demo guide** contains the startup commands. **Details** lists retained runs in table order with row numbers, their original prompts, request counts, burst sizes, per-API limits, targets, decisions, failure reasons, and serving replicas. Hover a table row for its workload summary. Changing controls does not alter earlier rows or their details. **Last answer** opens the last successful echo in a dialog. There is no provider selector or browser CSV export.

1. Start with **60 requests/run**, **burst size 3**, and **Concurrency per API = 1**. Each selected configuration runs **once**; there is no repeat control in the page. The concurrency selector offers 1, 2, and 3 independently of burst size. Declare the workload, successful-p95 limit (default **600 ms**), and rejection limit (default **5%**) before starting.
2. Click **Test 1 API** or **Test 3 APIs**. The browser applies the concurrency setting before warmups. The test buttons do not start replicas: all three profiles must already be running for Test 3 APIs. Test 1 API contacts only the primary process. In Visual Studio, F5 starts only the selected profile; start Replica2 and Replica3 separately, without duplicating the primary profile.
3. Each numbered box moves from REQUESTS into its target API panel **at browser dispatch, not confirmed server receipt or admission**. Pale yellow with a dashed border means unsent, blue means pending, green means success, and red with black numbers means rejected or failed. With a burst of three, three boxes leave the pool: all target API 1, or one targets each of three APIs. Rejected requests also leave the pool. Labels and hover details explain the outcome and duration.
4. Read the newly appended result row alongside earlier rows; use **Details** for the settings and target decision of each run. API 2 and API 3 remain unused in Test 1 API. Starting a test clears the activity panels and refills REQUESTS, but preserves completed result rows and the last successful answer. Warmups do not consume boxes or enter measurements. Use **Clear results** to clear the table, Details, and Last answer without changing controls or server limits. It is disabled during a test. Use `demo.ps1` for automated repeated measurements.
5. Use **Stop test** to abort outstanding browser requests. Unsent boxes remain in REQUESTS, dispatched boxes remain in their API panels, and completed rows remain. An interrupted run gets no result row or verdict. A failed readiness/configuration/warmup check also leaves earlier rows intact. Allow cancellation cleanup to finish before another experiment; a still-busy replica rejects a capacity change with 409.

The visible results table stays compact:

| APIs | Successful | Rejected 429 | Reject % | Successful req/s | p50 | p95 | Result |
|---|---|---|---|---|---|---|---|

The results panel shows only its buttons and table, without an inline run count or comparison summary. **Performance comparison** opens the summary in a popup and is enabled only when a matching pair exists. The **comparison summary** matches the latest run to the most recent usable earlier run with the same prompt, request count, burst size, and targets. It isolates one changed dimension: replica count with fixed per-API permits, or permits per API with fixed replica count. Changing both does not produce a comparison. Transport/other failures and missing successful measurements are excluded. The summary shows the throughput ratio, rejection change in percentage points, p95 change in milliseconds, and the configured total permits (`APIs × permits per API`) alongside burst size. Positive rejection/p95 changes are worse. A throughput gain does not imply faster answers or that the targets were met. These are single-run observations, not production sizing; repeat matching tests to check consistency. Clear results also clears the summary.

**Successful req/s** is successful answers divided by the entire measured run's duration. It shows useful throughput, not faster individual answers. Transport and unexpected failures prevent a pass; their explanations live in Details instead of permanent zero-filled columns.

If a selected replica cannot be reached, the page identifies its number and URL before sending chat requests and shows its exact startup command. Visual Studio F5 starts only the selected profile. Leave the primary running and run the Replica2 and Replica3 commands above in two additional terminals. Confirm all three terminals report listening on ports 61384, 61385, and 61386, respectively. Closing a terminal stops its replica; the test buttons do not restart it.

The panels show **browser-observed HTTP activity**, not live permit occupancy or a server queue. Three blue boxes on one replica mean three requests were dispatched; the server may immediately reject two. Browser connection scheduling and rendering are part of the measurement environment. This is not a production load generator.

## Try one request in Scalar

From the repository root, run:

```powershell
dotnet run --project .\CapacityTesting\CapacityTesting.csproj --launch-profile CapacityTesting
```

Keep that terminal running, then open **http://localhost:61384/scalar/v1** in your browser. Visual Studio opens the capacity page for the primary launch profile; its **Open Scalar** link opens this URL. `dotnet run` does not open the browser for you.

1. Select **POST /chat**, then **Test Request**. There is no provider query parameter.
2. Replace the JSON body with:

   ```json
   { "message": "Explain API capacity in one sentence." }
   ```

3. Click **Send**. Expect **200 OK**, `answer: "Explain API capacity in one sentence."` (the fake echoes the input), and `replica: "api-1"`.
4. Check the response's `replica` property to identify the serving replica.

You can also inspect **POST /capacity** in Scalar: set the `maxConcurrency` query parameter to 1, 2, or 3, and send **no body**. Do this only while the replica is idle and no browser test is running.

One chat request normally succeeds. HTTP **429** means a request reached a replica with no available permit; manual clicks are not a reliable way to reproduce this at the default 400 ms delay. Use the browser or optional script for controlled overlap and the scale-out comparison.

Press **Ctrl+C** in the terminal when finished with Scalar. The OpenAPI document is also available at `/openapi/v1.json`.

## Optional PowerShell demonstration (retained)

Use **PowerShell 7** (`pwsh`), not Windows PowerShell 5.1 (`powershell.exe`). The script uses native `Invoke-WebRequest` and `ForEach-Object -Parallel`; no C# load helper or `Add-Type` compilation is needed. If `pwsh` is not installed, follow the [PowerShell installation instructions](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows).

From any terminal at the repository root:

```powershell
pwsh -NoProfile -File .\CapacityTesting\demo.ps1
```

Inside an existing PowerShell 7 terminal, `.\CapacityTesting\demo.ps1` also works. From the project directory, use `pwsh -NoProfile -File .\demo.ps1`. `#Requires -Version 7.0` reports a clear prerequisite error if the script is accidentally run with Windows PowerShell 5.1.

The script is also Fake-only. Its defaults are **`-Requests 60 -Concurrency 3 -Runs 3`**. Here **`-Concurrency` means burst size**, not the number of permits on an API. The script reads the initial per-API `CapacityOptions:MaxConcurrency` from `appsettings.json`; it does not inherit the browser's runtime setting. It starts its own processes on ports **5089–5091**, separate from the browser launch profiles. There are no `-Provider` or `-AllowPaidCalls` switches.

The question is **“Does this configuration meet our target workload?”**, not just “Does throughput increase?” Before running, declare these **illustrative classroom criteria**, not production recommendations:

- **Workload:** 60 requests in bursts of up to three, repeated three times per configuration.
- **Acceptance:** no more than 5% API-capacity rejections and successful-request p95 **at most 600 ms**.
- There must be successful answers and **zero transport or other failures**.
- **Every measured run must pass**; a good average must not hide a failed run.

The script runs one replica first, then three under the same workload and criteria. With the default one-permit limit, expect **20 successes and 40 rejections** on one API versus **60 successes and no rejections** across three APIs per run. The one-API configuration fails the rejection target; three APIs pass only if successful p95 also meets its limit and no other failures occur.

These are controlled expectations, not assertions baked into the driver. Measured outcomes determine the verdict, including failure when the machine is too slow. Do not raise a threshold after seeing a failure just to obtain a green result.

The script builds **Release**, waits for readiness, and completes one unmeasured `/chat` warmup on **every participating replica before every run**. It reads `CapacityOptions:MaxConcurrency` and `FakeChatClientOptions:LatencyMs` from `appsettings.json` and applies the same values to each process using command-line configuration. The comparison requires `FakeChatClientOptions:Scenario` to remain `None` so fault injection or extra scenario delays do not distort this isolated capacity lesson. Ports 5089–5091 must be free; the script stops only the processes it starts, including on failure.

The console shows progress, a compact table with all repeats, and one target decision per configuration. `Replicas` means configured replica count, `OK` means successes, `API429` means local capacity rejections, `Reject%` means rejection percentage, `OK/s` means successful throughput, and `Errors` means transport or unexpected failures. Successful p50/p95 and each run's verdict remain visible. Final lines name the serving replicas and explain failed targets.

Serilog remains enabled, with separate `.log` / `.stderr.log` files per replica in the script's printed temporary directory. This keeps the load-test console readable. Logs include warmups; `measurements.csv` contains measured results, workload, per-replica settings, and thresholds only. `IdealRps`, `TotalMs`, separate transport/other counts, and per-run replica counts remain in the CSV. Files remain after the processes stop; remove the directory when finished reviewing it. Scalar runs still show normal API logs in their own terminal.

Scalar is for individual requests; PowerShell supplies the concurrent workload. A measured **FAIL is an expected teaching outcome**, not a script execution error or an automated CI gate. Startup/build/warmup failures stop the script; they are not valid capacity results.

### Check the boundaries without adding another project

In the page, keep **Concurrency per API = 1** and the criteria fixed, then change **Burst size** to 1, 3, then 6 between comparisons. Do not change both controls at once when demonstrating the effect of offered load. With the default `CapacityOptions:MaxConcurrency = 1`, the equivalent PowerShell 7 commands are:

```powershell
# Below saturation: both configurations should pass; more replicas are not needed for this load.
.\CapacityTesting\demo.ps1 -Requests 12 -Concurrency 1 -Runs 1

# Target workload: the default repeatable one-versus-three comparison.
.\CapacityTesting\demo.ps1

# Above both configurations' simultaneous capacity: both should fail the rejection target.
.\CapacityTesting\demo.ps1 -Requests 30 -Concurrency 6 -Runs 1
```

The single-run boundary checks are quick illustrations; the target comparison repeats three times. `-Runs`, `-MaxP95Ms`, and `-MaxRejectionPct` can be set explicitly **before** an experiment. Repeat results are shown individually, not pooled into a percentile that could conceal a poor run.

## Read the measurements

The default workload is **60 requests: 20 full bursts of three**, not three continuously active requests or a fixed arrival rate. Each burst finishes before the next begins. Each page action measures one configuration once: **60 measured requests per test**. Clicking Test 1 API and then Test 3 APIs sends **120 measured requests overall**, excluding warmups, and retains two result rows. The optional script defaults to three runs: **180 measured requests per configuration**, or **360 overall**. URLs are selected round-robin. Other request counts can end with a partial burst.

The page sends parallel `fetch` calls and waits with `Promise.allSettled` before advancing. The script uses `ForEach-Object -Parallel` with `ThrottleLimit` equal to the current burst's size. Each worker sends one `Invoke-WebRequest` and records its own elapsed time. HTTP errors are retained with `-SkipHttpErrorCheck`; connection failures and timeouts are recorded separately. Both drivers finish the current burst before starting the next.

### Expected controlled outcomes

Keep 60 requests, burst size 3, and the 400 ms fake delay fixed. Change only the per-API limit or the number of APIs between experiments:

| APIs | Concurrency per API | Successful | Rejected 429 | Reject % | Expected target result |
|---:|---:|---:|---:|---:|---|
| 1 | 1 | 20 | 40 | 66.7% | FAIL: rejection target |
| 1 | 2 | 40 | 20 | 33.3% | FAIL: rejection target |
| 1 | 3 | 60 | 0 | 0% | PASS only if p95 and no-error criteria also pass |
| 3 | 1 | 60 | 0 | 0% | PASS only if p95 and no-error criteria also pass |

For one API, twenty bursts admit `20 × 1 = 20` requests with one permit, or `20 × 2 = 40` with two permits. Three APIs with one permit each normally serve **20 successful requests each** under round-robin distribution. Check their names in Details rather than treating three panels as evidence that three processes served traffic.

These counts assume the requests within a burst overlap as intended. Scheduling and machine conditions can change actual outcomes; read measured results rather than promising exact counts or a threefold speedup.

### Measurement definitions

- Script `Run`: repeat number within that configuration. The page has one run per configuration and no Run column.
- `Successes`: HTTP 200 responses carrying a nonempty answer and serving replica. This checks the transport envelope, not answer quality.
- `Api429s` / `RejectionPct`: HTTP 429 **and** the `API capacity reached` error title, and their percentage of offered requests. These are local API admission rejections.
- `TransportErrors`: connection failures or the load client's 30-second timeout. They remain counted results rather than aborting the phase.
- `Other`: unexpected HTTP responses or invalid answer envelopes. For a completed run, successes, API 429s, transport errors, and other failures sum to the offered request count. Transport and other failures prevent a pass, independently of the rejection target.
- `SuccessRps` (page **Successful req/s**): successful responses divided by the **whole measured run**, including rejected requests and between-burst overhead. Browser scheduling/rendering or PowerShell worker startup contributes to the respective driver's duration. Readiness and warmups are excluded. Different drivers have different overhead; compare configurations within the same driver.
- `P50Ms` / `P95Ms`: successful-request latency through receiving the response body, excluding later parsing. The browser uses `performance.now()` around each fetch; PowerShell starts a stopwatch inside each parallel worker around `Invoke-WebRequest`. Each duration stops independently, not after the slowest request in its burst.
- Percentiles use **nearest rank**: sort successful durations, then select `ceiling(percentile * count)` (one-based). `Successes` is the sample size; no successes produces blank percentiles. Rejections and transport errors never enter these percentiles.
- CSV `TotalMs`: whole measured run duration. CSV `Replicas`: per-replica counts of successful answers (the console's `Replicas` column instead shows the configured replica count).
- `Verdict` / `Reason`: measured PASS or FAIL and why. Decisions use **unrounded** percentile and rejection values; display rounding cannot turn a failure into a pass.
- Script `TargetMet`: YES only when **all** runs for that configuration pass. Repeats reduce reliance on one lucky run; they do not establish statistical confidence. The page's target decision describes its single measured run.

The idealized delay-limited ceiling is:

```text
replicas * MaxConcurrency / (LatencyMs / 1000)
```

With the default one-permit limit, that is **2.5 successful requests/sec for one replica** and **7.5 for three**. The script's CSV `IdealRps` reports this reference value, not an expected benchmark score. It assumes enough offered work to keep permits occupied. A burst of three cannot fill nine permits across three APIs with a limit of three each. Networking, logging, scheduling, partial bursts, and load-driver overhead also affect measured throughput.

For the optional `-Requests 30 -Concurrency 6 -Runs 1` check with one permit per API, expect about **5 successes / 25 rejections** on one API versus **15 successes / 15 rejections** across three. Throughput improves, but **both fail the same 5% rejection criterion**. More throughput is not the same as enough capacity. Samples remain small, especially for p95, and none of these artificial limits establishes production sizing.

## Short recording walkthrough

1. **Frame the decision.** “We offer 60 chat requests in bursts of three, once per configuration. Our teaching targets are at most 5% rejections and successful p95 of 600 ms, with no transport or other failures.”
2. **Show the mechanism briefly.** Point to `AddChatClient`, the counter check in `/chat`, the 429 response, `GetResponseAsync`, and `finally`. “Only admitted requests reach the shared fake. It waits 400 ms and echoes the input; the API counts the call as active until it finishes. This configurable limit belongs to our sample, not ASP.NET Core itself.” Optionally send one request in Scalar first.
3. **Keep one permit per API and click Test 1 API.** “The profiles are already running. The page applies the per-API limit and warms the participating replica before measurement. Yellow boxes are unsent; moving into an API panel means browser dispatch, not server admission.”
4. **Read the one-API row.** “We expect 20 successes and 40 rejections per run. Good latency for admitted calls is not enough when this much work is rejected.”
5. **Click Test 3 APIs with unchanged settings, then compare the retained rows and Details.** “Each process contributes one permit. We expect 60 successes, distributed 20 per replica. Check that the measured result meets both targets without errors. Scale-out increases successful throughput, not the speed of each answer.” Read any failure reason instead of claiming success.
6. **Optionally vary one control.** Keep burst size three, set Concurrency per API to two, and run Test 1 API: expect 40 successes and 20 rejections. At three permits, expect 60 successes. These are controlled laboratory limits, not evidence that raising concurrency is safe in production. Alternatively keep one permit and try the lower/higher burst checks to distinguish more capacity from sufficient capacity.
7. **Close with the operational decision.** “State the workload and acceptance criteria, then read the result. Use the optional PowerShell driver to repeat the comparison and check consistency. This laboratory teaches the comparison method; it does not find a real model bottleneck or certify a production replica count.”

## Boundaries of the evidence

This covers T08's **performance testing and scaling analysis**. Present the separate `Evaluations` lesson for automated response-quality scoring and release thresholds; do not duplicate it here.

Scale-out increases application admission capacity; it does **not** make the simulated model intrinsically faster. All replicas share one machine. Configured permits and fake delay define the laboratory's capacity, not CPU/GPU performance. Round-robin URLs do not validate an ingress or autoscaler. Keep this lesson focused: no provider saturation, separate provider service, failover chain, cloud infrastructure, performance tuning, or additional quality-evaluation feature.

## Offline regression checks

Node 22+ is needed only for the browser-logic and endpoint tests, not to run the page. No npm install or frontend build is needed.

```powershell
dotnet build .\CapacityTesting\CapacityTesting.csproj --no-restore
node --test .\SharedBehavior.Tests\CapacityPage.Tests.js .\SharedBehavior.Tests\CapacityEndpoints.Tests.js
pwsh -NoProfile -File .\SharedBehavior.Tests\CapacityDemo.Tests.ps1

# Also verify native parallel HTTP timing, errors, timeouts, and partial bursts against local fake-backed APIs.
pwsh -NoProfile -File .\SharedBehavior.Tests\CapacityDemo.Tests.ps1 -IncludeHttp

```

The default PowerShell checks load the actual summary/decision functions without starting servers and cover percentiles, classification, target boundaries, and failed-repeat handling. `-IncludeHttp` also builds the existing API, starts two local instances on temporary ports, exercises the native HTTP driver, and stops its processes in `finally`. The Node endpoint checks start the Debug-built API on temporary local ports and stop their processes after each test. They exercise the supported limits, overlapping requests, busy-replica rejection, and slot release after cancellation and deterministic fake failures. Browser-logic checks cover measurements and request flow. All checks remain offline, without real provider calls.
