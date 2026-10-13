targetScope = 'resourceGroup'

@minLength(3)
@maxLength(20)
param environmentName string
param location string = resourceGroup().location
param imageTag string = 'latest'

var token = toLower(uniqueString(subscription().id, resourceGroup().id, environmentName))
var registryName = take(replace('cr${environmentName}${token}', '-', ''), 50)
var environmentResourceName = take('cae-${environmentName}-${token}', 32)
var apiAppName = take('api-${environmentName}-${token}', 32)
var providerAppName = take('provider-${environmentName}-${token}', 32)
var workspaceName = take('log-${environmentName}-${token}', 63)
var imageName = 'scaling-and-deployment'
var image = '${registry.properties.loginServer}/${imageName}:${imageTag}'
var acrPullRoleDefinitionId = subscriptionResourceId(
  'Microsoft.Authorization/roleDefinitions',
  '7f951dda-4ed3-4680-a7ca-43fe172d538d')

resource registryIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${environmentName}-${token}'
  location: location
}

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: registryName
  location: location
  sku: {
	name: 'Basic'
  }
  properties: {
	adminUserEnabled: false
	anonymousPullEnabled: false
	publicNetworkAccess: 'Enabled'
  }
}

resource registryPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, registryIdentity.id, acrPullRoleDefinitionId)
  scope: registry
  properties: {
	principalId: registryIdentity.properties.principalId
	principalType: 'ServicePrincipal'
	roleDefinitionId: acrPullRoleDefinitionId
  }
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
  name: workspaceName
  location: location
  properties: {
	retentionInDays: 30
	sku: {
	  name: 'PerGB2018'
	}
  }
}

resource containerEnvironment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: environmentResourceName
  location: location
  properties: {
	appLogsConfiguration: {
	  destination: 'log-analytics'
	  logAnalyticsConfiguration: {
		customerId: workspace.properties.customerId
		sharedKey: workspace.listKeys().primarySharedKey
	  }
	}
  }
}

resource providerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: providerAppName
  location: location
  identity: {
	type: 'UserAssigned'
	userAssignedIdentities: {
	  '${registryIdentity.id}': {}
	}
  }
  properties: {
	managedEnvironmentId: containerEnvironment.id
	configuration: {
	  activeRevisionsMode: 'Single'
	  ingress: {
		external: false
		targetPort: 8080
		transport: 'http'
		allowInsecure: false
	  }
	  registries: [
		{
		  server: registry.properties.loginServer
		  identity: registryIdentity.id
		}
	  ]
	}
	template: {
	  containers: [
		{
		  name: 'provider'
		  image: image
		  env: [
			{ name: 'ApplicationRole', value: 'Provider' }
			{ name: 'ProviderSimulator__MaxConcurrency', value: '2' }
			{ name: 'ProviderSimulator__PrimaryLatencyMs', value: '400' }
			{ name: 'ProviderSimulator__SecondaryLatencyMs', value: '700' }
		  ]
		  resources: {
			cpu: json('0.25')
			memory: '0.5Gi'
		  }
		  probes: [
			{
			  type: 'Liveness'
			  httpGet: { path: '/health/live', port: 8080, scheme: 'HTTP' }
			  initialDelaySeconds: 5
			  periodSeconds: 10
			}
			{
			  type: 'Readiness'
			  httpGet: { path: '/health/ready', port: 8080, scheme: 'HTTP' }
			  initialDelaySeconds: 2
			  periodSeconds: 5
			}
		  ]
		}
	  ]
	  scale: {
		minReplicas: 1
		maxReplicas: 1
	  }
	}
  }
  dependsOn: [registryPull]
}

resource apiApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: apiAppName
  location: location
  identity: {
	type: 'UserAssigned'
	userAssignedIdentities: {
	  '${registryIdentity.id}': {}
	}
  }
  properties: {
	managedEnvironmentId: containerEnvironment.id
	configuration: {
	  activeRevisionsMode: 'Single'
	  ingress: {
		external: true
		targetPort: 8080
		transport: 'http'
		allowInsecure: false
	  }
	  registries: [
		{
		  server: registry.properties.loginServer
		  identity: registryIdentity.id
		}
	  ]
	}
	template: {
	  containers: [
		{
		  name: 'api'
		  image: image
		  env: [
			{ name: 'ApplicationRole', value: 'Api' }
			{ name: 'Deployment__ProviderBaseUrl', value: 'https://${providerApp.properties.configuration.ingress.fqdn}' }
			{ name: 'Deployment__PrimaryReady', value: 'true' }
			{ name: 'Deployment__Region', value: location }
		  ]
		  resources: {
			cpu: json('0.25')
			memory: '0.5Gi'
		  }
		  probes: [
			{
			  type: 'Liveness'
			  httpGet: { path: '/health/live', port: 8080, scheme: 'HTTP' }
			  initialDelaySeconds: 5
			  periodSeconds: 10
			}
			{
			  type: 'Readiness'
			  httpGet: { path: '/health/ready', port: 8080, scheme: 'HTTP' }
			  initialDelaySeconds: 2
			  periodSeconds: 5
			}
		  ]
		}
	  ]
	  scale: {
		minReplicas: 1
		maxReplicas: 3
		rules: [
		  {
			name: 'http-concurrency'
			http: {
			  metadata: {
				concurrentRequests: '4'
			  }
			}
		  }
		]
	  }
	}
  }
  dependsOn: [registryPull]
}

output AZURE_CONTAINER_REGISTRY_ENDPOINT string = registry.properties.loginServer
output AZURE_CONTAINER_REGISTRY_NAME string = registry.name
output API_APP_NAME string = apiApp.name
output PROVIDER_APP_NAME string = providerApp.name
output API_URI string = 'https://${apiApp.properties.configuration.ingress.fqdn}'
