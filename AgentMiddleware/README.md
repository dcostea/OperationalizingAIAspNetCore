# Agent middleware

This minimal API demonstrates the three Microsoft Agent Framework middleware forms around a tool-enabled `AIAgent`.

## Pipeline

```text
SharedFunction -> Response -> FunctionCalling -> MovementAgent/tools
```

| Type | Demonstration | Additional agent capability |
| --- | --- | --- |
| SharedFunction | Applies simulated operator policy and adds mission context | Reads `AgentSession.StateBag`; can short-circuit before the agent runs |
| Response | Adds an audit envelope to the completed answer | Sees `AIAgent.Name`, session state, and the full `AgentResponse` |
| FunctionCalling | Constrains backward distance and audits execution | Receives agent identity and a `next` delegate, so multiple tool middleware components are chainable |

The key distinction from `ChatClientMiddleware` is the additional agent context: middleware can use agent identity, session state, and a chainable tool-invocation pipeline. The request's `operator` field is teaching-only simulated policy input, not authentication.

## Run

```powershell
dotnet user-secrets --project AgentMiddleware set "OpenAI:ApiKey" "<api-key>"
dotnet run --project AgentMiddleware
```

Open `/scalar` or call the endpoint directly.

Authorized request:

```powershell
Invoke-RestMethod http://localhost:49351/agent -Method Post -ContentType application/json -Body '{"message":"Move backward 10 meters.","operator":"driver","mission":"warehouse-inspection"}'
```

Blocked request:

```powershell
Invoke-RestMethod http://localhost:49351/agent -Method Post -ContentType application/json -Body '{"message":"Move forward 2 meters.","operator":"observer","mission":"warehouse-inspection"}'
```

The blocked request never reaches the model or tools because SharedFunction middleware does not call `next`.
