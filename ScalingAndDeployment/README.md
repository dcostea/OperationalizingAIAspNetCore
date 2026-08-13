# Module 4, Clip 3 — scaling, deployment, and failover options

This clip must satisfy T08 without turning the course into a general cloud-deployment course or repeating Module 1 resilience. The central operational question is:

> What changes when the API scales independently from the model provider, and how does the deployed system behave when either layer reaches capacity or fails?

No implementation is selected yet. The following designs are viable.

## Option 1 — repeatable load baseline and horizontal scale-out

### Lesson flow

1. Deploy one API instance with a fixed CPU/memory limit and a deterministic fake or controlled provider.
2. Run one versioned load script and record throughput, p50/p95 latency, errors, active requests, and provider calls.
3. Repeat after increasing API replicas or enabling autoscale.
4. Replace the controlled provider with a quota-limited mode and show that adding API replicas does not increase upstream model capacity.

### Learning-objective coverage

- Strongest demonstration of performance measurement and horizontal scaling.
- Makes API saturation versus provider quota saturation observable.
- Connects directly to Clip 1 telemetry.
- Has limited regional-failover coverage unless extended.

### Trade-offs

| Factor | Assessment |
| --- | --- |
| Cloud dependency | Medium; local containers can teach the baseline, but credible scale-out is clearer on a managed platform |
| Recording complexity | Medium; requires synchronized telemetry and load output |
| Determinism | High with a fake provider; medium with a real provider |
| Cost | Low with fake provider; variable with real model calls |
| Overlap | Low; earlier clips do not compare capacity before and after scale-out |

### Candidate artifacts

- One small API project with readiness/health endpoints.
- One PowerShell load script with fixed concurrency and duration.
- Deployment configuration with one versus multiple replicas.
- A worksheet for before/after measurements.

## Option 2 — configuration-driven regional and provider failover

### Lesson flow

1. Run a primary region/provider and a secondary region/provider behind the same `IChatClient` capability.
2. Expose liveness separately from readiness; readiness reflects whether this instance can serve its configured route.
3. Inject primary-region or primary-provider unavailability.
4. Change routing/failover configuration and observe recovery, degraded quality, telemetry labels, and propagation delay.
5. Restore the primary and discuss controlled failback rather than immediate oscillation.

### Learning-objective coverage

- Strongest demonstration of regional/provider failover and deployment health behavior.
- Reinforces provider abstraction as an operational capability.
- Provides a practical disaster-recovery discussion.
- Has limited scale-out evidence unless paired with load.

### Trade-offs

| Factor | Assessment |
| --- | --- |
| Cloud dependency | High for a credible regional demonstration; medium if regions are simulated locally |
| Recording complexity | High; routing state and two deployments must be visible |
| Determinism | Medium; configuration propagation and real service health can vary |
| Cost | Medium to high if two live regional deployments and model endpoints are retained |
| Overlap | Medium; must focus on deployment routing and health, not repeat per-request Module 1 fallback |

### Candidate artifacts

- One provider-neutral API deployed twice with region labels.
- Configuration-driven primary/secondary routing.
- `/health/live` and `/health/ready` endpoints.
- Failure-injection and failback scripts.
- A runbook explaining recovery objectives and operator decisions.

## Option 3 — compact production-readiness deployment lab

### Lesson flow

1. Containerize one completed API sample.
2. Configure CPU/memory limits, secrets, liveness/readiness probes, minimum/maximum replicas, and concurrency controls.
3. Run a readiness checklist and deliberately break one setting at a time.
4. Observe deployment, probe, secret, quota, and scaling failures through platform and application telemetry.

### Learning-objective coverage

- Broadest deployment-readiness coverage.
- Makes production configuration concrete.
- Covers many failure modes but gives less depth to scaling measurements and regional failover.

### Trade-offs

| Factor | Assessment |
| --- | --- |
| Cloud dependency | Medium to high depending on the selected platform |
| Recording complexity | High because many independent settings compete for attention |
| Determinism | Medium; infrastructure provisioning and platform timing can vary |
| Cost | Medium |
| Overlap | Low with code clips, but risks becoming a platform checklist rather than an AI-operations lesson |

### Candidate artifacts

- Dockerfile and one deployment definition.
- Secret references rather than checked-in values.
- Health probes and replica/concurrency limits.
- A deliberately incomplete configuration used before the corrected version.
- A production-readiness checklist.

## Comparison

| Design | Scaling evidence | Deployment depth | Failover depth | Teaching focus | Main risk |
| --- | --- | --- | --- | --- | --- |
| Load and scale-out | Strong | Medium | Low | Measurement-driven capacity | Can omit regional resilience |
| Regional/provider failover | Medium | Strong | Strong | Recovery and routing | Infrastructure can dominate the lesson |
| Readiness lab | Medium | Strong | Medium | Deployment controls | Too many concerns in one clip |

The preferred direction is described in the next section after the options have been considered independently.

## Recommended direction — measured scale-out followed by failover

Use a deliberately narrow combination of Options 1 and 2. Keep deployment mechanics prepared in advance and spend recording time on observable behavior.

### Recommended sequence

1. **Establish one baseline.** Deploy one API instance and run a fixed load profile. Capture request rate, p50/p95 latency, errors, active requests, model calls, token rate, and fallback count through the telemetry from Clip 1.
2. **Scale the API.** Increase replicas or enable a simple autoscale rule, then run the identical load profile. Compare measurements rather than claiming that scale-out helped.
3. **Reach provider capacity.** Enable a deterministic provider quota/rate-limit mode. Show that more API replicas can increase pressure while model throughput remains bounded by the provider deployment's requests-per-minute, tokens-per-minute, concurrency, or regional capacity.
4. **Inject primary failure.** Make the primary region/provider unready or unreachable. Verify that liveness can remain healthy while readiness fails and routing moves to the configured secondary.
5. **Observe degraded service.** Compare latency, quality tier, capacity, error rate, and fallback telemetry for the secondary. A failover destination must have tested quota and scale; merely configuring it is insufficient.
6. **Recover deliberately.** Restore the primary and discuss health thresholds, stabilization time, and controlled failback to prevent routing oscillation.

### The essential distinction

API compute and model capacity are separate scaling planes:

- **API scale-out** adds HTTP-processing capacity, connection capacity, and in-process concurrency.
- **Provider capacity** is constrained independently by model deployments, requests/tokens per minute, concurrent requests, regional availability, and account quotas.
- Scaling only the API can leave throughput unchanged or increase 429 responses and cost pressure.
- A secondary provider or region needs independent capacity validation before it can be considered a reliable failover target.

### Suggested teaching project shape

Keep one project rather than creating separate scaling and failover applications:

```text
Module04/Clip03/
  ScalingAndFailover/
	ScalingAndFailover.csproj
	load.ps1
	failure-injection.ps1
	README.md
  PRODUCTION-READINESS-CHECKLIST.md
```

The API should remain provider-neutral and expose only:

- `/chat`;
- `/health/live` for process health;
- `/health/ready` for ability to serve the configured route;
- stable region, provider, replica, and fallback telemetry dimensions.

Avoid introducing a new resilience library or a complex control plane. Configuration can select primary and secondary routes, while scripts make load and failure injection repeatable.

## Production-readiness checklist for the clip

### Capacity and quotas

- Record API CPU, memory, concurrency, and replica limits.
- Record provider requests-per-minute, tokens-per-minute, concurrency, and regional quotas.
- Validate primary and secondary capacity using the same representative prompt/token distribution.
- Define load-shedding behavior before queues and retries amplify provider pressure.

### Health and routing

- Keep liveness independent from downstream provider health.
- Make readiness reflect whether the instance can serve its configured route.
- Prevent probes from sending billable model prompts.
- Define failure detection, routing propagation, stabilization, and failback behavior.

### Secrets and identity

- Keep provider credentials and endpoints outside images and source control.
- Prefer workload identity or an approved secret store in the eventual platform implementation.
- Verify that the secondary route has its own valid identity and permissions.

### Scaling controls

- Set minimum and maximum replicas and per-instance resource limits.
- Choose a scaling signal tied to saturation, such as concurrency or request latency, rather than CPU alone for long-running AI calls.
- Bound per-instance provider concurrency so API scale-out does not create an uncontrolled request multiplier.

### Telemetry and quality

- Compare p50/p95 latency, throughput, errors, tokens, and fallback use before and after each change.
- Tag telemetry with low-cardinality provider, region, replica, outcome, and fallback tier.
- Preserve trace/log correlation without recording prompts or responses by default.
- Evaluate secondary-provider quality as well as availability.

### Failover evidence

- Demonstrate primary success, primary saturation, primary failure, secondary service, and controlled recovery.
- Confirm that the secondary has enough quota for expected failover traffic.
- Record recovery objectives and the operator action required when automatic failover is unsafe.

## Platform decision intentionally deferred

Do not select Azure Container Apps, App Service, AKS, or another deployment target until the desired recording environment, course prerequisites, and acceptable cloud cost are known. The sequence and measurements above remain valid across those platforms; only the deployment and autoscale syntax changes.
