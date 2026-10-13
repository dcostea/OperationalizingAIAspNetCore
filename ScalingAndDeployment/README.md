# Module 4, Clip 3 — scaling, deployment, and failover

This sample evaluates three independent operational limits for an AI API:

- **API capacity** — the public Azure Container App can run one to three replicas.
- **Provider capacity** — every API replica calls one internal provider-simulator app with two shared concurrency permits.
- **Failover capacity** — configuration moves traffic from the faster primary route to the slower secondary route.

The deterministic provider makes the comparison repeatable and free of model cost. This is deployment-level routing, not a repeat of Module 1 per-request fallback.

## API surface

| Endpoint | Role | Purpose |
| --- | --- | --- |
| `POST /chat` | API | Forward work to the configured primary or secondary route |
| `GET /health/live` | Both | Show that the process is running |
| `GET /health/ready` | Both | Show the role and route currently able to serve |
| `POST /provider/{route}/chat` | Provider | Internal deterministic capacity simulation |

`/chat` responses include route, provider, region, and API replica evidence. Console logs show capacity rejection and route decisions. There is intentionally no `/stats` endpoint.

## Local demonstration

Run the provider and API roles in separate terminals:

```powershell
$env:ApplicationRole = "Provider"
$env:ASPNETCORE_URLS = "http://localhost:5088"
dotnet run --project .\ScalingAndDeployment --no-launch-profile
```

```powershell
$env:ApplicationRole = "Api"
$env:Deployment__ProviderBaseUrl = "http://localhost:5088"
$env:ASPNETCORE_URLS = "http://localhost:5089"
dotnet run --project .\ScalingAndDeployment --no-launch-profile
```

Run the fixed profile:

```powershell
.\ScalingAndDeployment\load.ps1 -BaseUrl http://localhost:5089 -Requests 30 -Concurrency 6
```

The provider accepts only two concurrent calls. Increasing API processes or cloud replicas cannot increase that upstream ceiling.

## Azure Container Apps recording sequence

The AZD/Bicep topology deploys the same image in two roles in North Europe: an external API app that can scale to three replicas and one fixed internal provider app.

1. Run `configure-demo.ps1` with `-Step Baseline`, then run `load.ps1` and record successes, 429s, and p50/p95 latency.
2. Use `-Step ScaleOut` and repeat the identical load. Observe changing API replica values while the provider's two shared permits still bound throughput.
3. Use `-Step Failover` and repeat. Compare the secondary route's higher latency and capacity.
4. After a deliberate stabilization pause, use `-Step Failback` to restore the primary.

```powershell
.\ScalingAndDeployment\configure-demo.ps1 `
  -ResourceGroup <group> -ApiAppName <api-app> -Step Baseline
```

## Production-readiness discussion

- Record API CPU, memory, concurrency, and replica limits separately from provider requests/tokens per minute and concurrency.
- Keep liveness independent from downstream health; readiness and route configuration answer whether this deployment can serve.
- Do not send billable prompts from probes.
- Validate the secondary's quota and representative output quality before calling it a failover target.
- Use workload identity and an approved secret store for real providers; this fake requires no credentials.
- Compare throughput, p50/p95 latency, errors, token rate, and output quality under the same prompt distribution.
- Define failure detection, configuration propagation, stabilization, and controlled failback to avoid oscillation.

The included Azure resources are temporary teaching infrastructure. Deploy only through the validated Azure workflow and remove them after recording with separate destructive-action approval.
