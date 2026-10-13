param(
  [Parameter(Mandatory)]
  [string]$ResourceGroup,

  [Parameter(Mandatory)]
  [string]$ApiAppName,

  [Parameter(Mandatory)]
  [ValidateSet("Baseline", "ScaleOut", "Failover", "Failback")]
  [string]$Step
)

switch ($Step) {
  "Baseline" {
	az containerapp update --resource-group $ResourceGroup --name $ApiAppName `
	  --min-replicas 1 --max-replicas 1 `
	  --set-env-vars "Deployment__PrimaryReady=true"
  }
  "ScaleOut" {
	az containerapp update --resource-group $ResourceGroup --name $ApiAppName `
	  --min-replicas 3 --max-replicas 3 `
	  --set-env-vars "Deployment__PrimaryReady=true"
  }
  "Failover" {
	az containerapp update --resource-group $ResourceGroup --name $ApiAppName `
	  --set-env-vars "Deployment__PrimaryReady=false"
  }
  "Failback" {
	az containerapp update --resource-group $ResourceGroup --name $ApiAppName `
	  --set-env-vars "Deployment__PrimaryReady=true"
  }
}

if ($LASTEXITCODE -ne 0) {
  throw "Container App update failed."
}
