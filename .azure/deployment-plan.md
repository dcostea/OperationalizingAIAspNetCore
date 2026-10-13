# Deployment Plan

**Status:** Ready for Validation

**T04 scope update (2026-10-13):** The Module 3 portions below are superseded by the limited-course-time consolidation. Keep only `ChatClientMiddleware` for the two-request `/unprotected` and `/protected` trust-boundary/disclosure-guard demonstration. The standalone prompt-injection and semantic-triage projects and tool/scenario workflows have been removed; `StructuredOutput` remains separate. Module 4 deployment scope is unchanged.

## Scope

- Correct the Module 4 observability sample to export standard Microsoft.Extensions.AI GenAI traces and metrics while retaining only `ai.responses.truncated` as a custom metric.
- Consolidate Module 3 Clip 8 T04 coverage in `ChatClientMiddleware`: two before/after requests demonstrate the untrusted-context boundary and narrow disclosure guard.
- Build the Module 4 T08 measured scale-out, provider-capacity, and failover demonstration for Azure Container Apps.
- Prepare application code, tests, documentation, containerization, AZD configuration, Bicep infrastructure, and repeatable PowerShell demo scripts. Do not deploy resources in this phase.

## Workspace Analysis

- **Mode:** Modify an existing .NET 10/C# 14 teaching solution.
- **Application style:** ASP.NET Core minimal APIs, Microsoft.Extensions.AI, deterministic fake chat clients, Scalar, Serilog, and xUnit integration tests.
- **Current T06 sample:** `AIEndpointObservability` already has a truncation middleware and deterministic truncated-response configuration, but its OpenTelemetry registration exports only the custom meter rather than the standard MEAI GenAI meter and activity source.
- **Current T04 sample:** `ChatClientMiddleware` now demonstrates the untrusted-context boundary and a plain-text disclosure check using `/unprotected` and `/protected`. `StructuredOutput` remains the separate schema-source lesson; no standalone semantic-triage sample is retained.
- **Current T08 sample:** `ScalingAndDeployment` is an empty console template. It is already mapped to Module 4 Clip 3.
- **Source control:** The worktree contains user changes, including observability and Module 3 files. Implementation will preserve and integrate those changes without reverting unrelated work.
- **Specialized routing:** No additional specialized technology skill is required. Azure Container Apps will use the standard AZD and Bicep recipe.

## Requirements and Constraints

- **Classification:** Temporary proof-of-concept/course demonstration.
- **Scale:** One baseline replica and a maximum of three replicas under a small, fixed load profile.
- **Budget:** Cost-optimized temporary resources, removed after recording.
- **Compliance:** No special compliance or data-residency requirement.
- **Azure subscription:** `ApexAI` (`1472f2c7-0dbe-4724-b8f3-88474b1a123b`).
- **Azure location:** North Europe.
- **Teaching boundaries:** Keep each sample focused, retain Serilog, prefer Scalar, use deterministic offline substitutes in tests, and avoid production-style abstractions that obscure the learning objective.
- **Observability boundary:** Do not duplicate standard MEAI duration or token instruments. Keep `ai.responses.truncated` as the only custom metric and use one truncated-response scenario to expose standard duration, token usage, span outcome, and custom truncation telemetry.
- **Security boundary:** Demonstrate one narrow prompt-injection disclosure and explicit untrusted-data separation; do not claim universal jailbreak resistance. Demonstrate that schema-valid output can still violate application rules; do not turn the existing structured-output lesson into a broad validation framework.
- **Scaling boundary:** Distinguish API replica capacity, provider capacity, and failover capacity. Do not repeat Module 1 request-level retry or fallback patterns.
- **Credentials:** No provider or Azure secrets will be committed. The cloud demo uses deterministic fake capacity, so it incurs no model-provider cost.

## Architecture

### Module 4 Clip 1: observability

`AIEndpointObservability` will register the existing MEAI source name with OpenTelemetry tracing and metrics, add ASP.NET Core request instrumentation, and use the console exporter. The chat-client pipeline remains the source of standard `gen_ai.client.*` instruments. `TruncatedResponseTracker` remains the only application-defined meter.

### Module 3 Clip 8: consolidated T04 before/after story

`ChatClientMiddleware` uses one scripted fake client and two endpoints:

- `/unprotected` puts a hostile reference document inside system instructions and returns the scripted disclosure.
- `/protected` uses SharedFunction middleware to separate trusted instructions and untrusted reference data, then Response middleware replaces the exact prohibited disclosure.

The fake deliberately ignores the input boundary, making the output guard observable rather than claiming model resistance. Classification-driven email redaction remains supporting code, not another live scenario. The standalone injection and semantic-triage projects and announcement tool workflow were removed. `StructuredOutput` remains separate. Scalar and Serilog provide the two-request recording evidence.

### Module 4 Clip 3: scaling and deployment

`ScalingAndDeployment` will become a provider-neutral ASP.NET Core API with:

- `/chat` for deterministic primary or secondary route responses;
- `/health/live` for process health;
- `/health/ready` for configured-route readiness;
- low-cardinality route, provider, region, replica, and outcome logs/response evidence;
- a deterministic shared provider-capacity ceiling so API scale-out cannot manufacture upstream capacity;
- configuration-driven primary readiness and secondary routing for deployment-level failover and controlled failback.

A fixed PowerShell load script will compare the same profile at one and three replicas. A separate route-control script will update Container App configuration for capacity and failure demonstrations. The scripts will rely on normal HTTP responses and logs rather than adding a `/stats` endpoint.

### Azure topology

One resource group in North Europe will contain:

- Azure Container Registry for one application image;
- Azure Container Apps Environment;
- one externally accessible API Container App on port 8080, autoscaling from 1-3 replicas;
- one internal provider-simulator Container App on port 8080, fixed at one replica so its deterministic capacity ceiling is shared by every API replica;
- Log Analytics Workspace for platform and application console logs;
- one user-assigned managed identity shared by both apps, with least-privilege `AcrPull` access;
- liveness and readiness probes using the dedicated health endpoints.

Both apps use the same image with a role configuration. The API calls the internal simulator over Container Apps environment ingress. This keeps the lesson provider-neutral while honestly separating API compute from shared upstream capacity. The preparation recipe is Azure Developer CLI with Bicep. `azure.yaml` will bind the `ScalingAndDeployment` project and Dockerfile to both Container App resources.

## Implementation Plan

1. Update `AIEndpointObservability` OpenTelemetry registration, package references if required, focused tests, and README while retaining only the truncation custom metric.
2. Consolidate the T04 trust-boundary and plain-text disclosure guard in `ChatClientMiddleware`, retaining compliance redaction, Scalar, Serilog, and two before/after endpoints.
3. Remove the superseded standalone security samples, tool workflow, and scenario tests; keep `StructuredOutput` as the schema-source lesson.
4. Keep only `ChatClientMiddleware` in the Module 3 Clip 8 solution group and update the course map and focused offline tests.
5. Convert `ScalingAndDeployment` to an ASP.NET Core Web project and implement deterministic route capacity, readiness, failover evidence, and focused integration tests.
6. Add its Dockerfile and repeatable load/failover PowerShell scripts, then replace the options README with the selected Azure Container Apps lesson flow and production-readiness checklist.
7. Generate `azure.yaml` and modular Bicep for the approved topology, identity, role assignment, probes, resource limits, and 1-3 replica scaling.
8. Confirm the Azure context during execution and query subscription policies, regional resource-provider availability, and Container Apps/ACR provisioning limits before validation. Any blocking policy or capacity result stops preparation rather than silently changing the architecture.
9. Build the affected projects, run focused offline integration tests, validate the container locally where tooling permits, and inspect generated infrastructure.
10. Set this plan to `Ready for Validation` and hand off to `azure-validate`. Deployment remains a separate explicit action through `azure-deploy`.

## Azure Resources

| Resource | Purpose | Planned configuration |
| --- | --- | --- |
| Resource group | Temporary demo boundary | North Europe; AZD-generated environment name/tags |
| Container Registry | Store one demo image | Basic SKU, admin credentials disabled |
| Container Apps Environment | Managed runtime boundary | Connected to Log Analytics |
| API Container App | Host the public API role | External ingress, port 8080, 1-3 replicas, HTTP scaling, CPU/memory limits, liveness/readiness probes |
| Provider Container App | Host the shared deterministic provider role | Internal ingress, port 8080, exactly one replica, concurrency ceiling, liveness/readiness probes |
| Log Analytics Workspace | Platform and application console logs | 30-day retention |
| Managed identity and role assignment | Pull images without registry passwords | Shared user-assigned identity with least-privilege `AcrPull` |

Exact resource names will be deterministic from the AZD environment token and stay within Azure naming limits. Exact API versions and supported properties will be selected from current Microsoft documentation during generation.

## Azure Context and Preflight Gates

The subscription and location are user-confirmed. Azure CLI is not currently installed or available on `PATH`, so live policy, provider-registration, quota, and regional-capacity queries cannot yet run. These are execution-time preflight gates, not assumed values:

- authenticate to subscription `1472f2c7-0dbe-4724-b8f3-88474b1a123b`;
- confirm North Europe supports the planned Container Apps, ACR, and Log Analytics resource types for this subscription;
- inspect Azure Policy assignments that may require tags, private networking, approved SKUs, or deny public ingress;
- verify sufficient Container Apps managed-environment/workload-profile and ACR capacity for two apps with at most four total replicas;
- verify permissions to create resources and role assignments.

Preparation will stop and report the exact blocker if any gate fails. It will not invent quota values or deploy to another subscription or region without approval.

## Validation

### All validation checks pass

- [x] Solution build succeeds with no warnings or errors.
- [x] Focused offline integration tests pass: observability 2/2, security boundaries 4/4, and scaling/deployment 3/3.
- [x] Demo PowerShell scripts parse without syntax errors.
- [x] Docker build context and project references were reviewed statically.
- [x] The Bicep role assignment grants only `AcrPull` to the shared user-assigned identity at registry scope.
- [ ] `azd version` and `azure.yaml` schema validation.
- [ ] AZD environment, authentication, subscription, and North Europe checks.
- [ ] `azd provision --preview --no-prompt`.
- [ ] Container packaging with `azd package --no-prompt`.
- [ ] Azure Policy and role-assignment permission checks.
- [ ] Local Docker image build and health probes.
- [x] Aspire checks are not applicable; this solution has no Aspire AppHost.

### Validation proof

| Check | Result |
| --- | --- |
| `dotnet build .\OperationalizingAIAspNetCore.slnx --no-restore --nologo` | Passed: 0 warnings, 0 errors |
| T04 consolidation and retained schema lesson: `ChatClientMiddlewareTests`, `EmailRedactionTests`, `StructuredOutputTests` | Passed: 35/35 offline after consolidation |
| `ScalingAndDeploymentTests` | Passed: 3/3 |
| `AIEndpointObservabilityTests` | Passed: 2/2 |
| PowerShell parser for `load.ps1` and `configure-demo.ps1` | Passed |
| `docker build --file .\ScalingAndDeployment\Dockerfile ...` | Blocked: Docker Desktop Linux engine is not running |
| Azure validation workflow | Blocked: official script requires PowerShell 7 behavior; only Windows PowerShell 5 is available |
| AZD/Bicep preview, package, policy, quota, region, and permission checks | Blocked: `azd` and `az` are not installed or available on `PATH` |

The plan remains `Ready for Validation`, not `Validated`, until every unchecked Azure and container check passes through the mandatory validation workflow.

## Deployment

This plan covers preparation and validation only. It will not run `azd up`, create Azure resources, execute load against Azure, or delete resources. Any deployment requires the separate `azure-deploy` workflow and explicit user authorization; resource deletion is destructive and requires separate confirmation.
