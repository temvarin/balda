targetScope = 'resourceGroup'

@description('Short unique name prefix (lowercase alphanumeric, 3-12 chars).')
param appPrefix string = 'balda'

@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('Microsoft Entra ID tenant ID.')
param entraTenantId string

@description('Microsoft Entra ID App Registration client ID.')
param entraClientId string

@description('Entra Object ID (oid) for player 1.')
param player1ObjectId string

@description('Display name for player 1 (Russian).')
param player1DisplayName string = 'Артём'

@description('Entra Object ID (oid) for player 2.')
param player2ObjectId string

@description('Display name for player 2 (Russian).')
param player2DisplayName string = 'Львенок'

@description('Optional VAPID subject (mailto:you@example.com).')
param vapidSubject string = ''

@description('Optional VAPID public key (base64url).')
param vapidPublicKey string = ''

@secure()
@description('Optional VAPID private key (base64url).')
param vapidPrivateKey string = ''

@description('Optional Azure SignalR Service connection string if scaling beyond App Service F1 5-WebSocket limit.')
@secure()
param azureSignalRConnectionString string = ''

@description('Provision optional Log Analytics + Application Insights (0.1 GB/day cap, within 5 GB/mo free grant).')
param enableAppInsights bool = false

var suffix = uniqueString(resourceGroup().id, appPrefix)
var storageName = toLower(take('${replace(appPrefix, '-', '')}${suffix}', 24))
var planName = 'asp-${appPrefix}-free'
var webAppName = 'app-${appPrefix}-${take(suffix, 8)}'

// Storage Blob Data Contributor built-in role ID
var storageBlobDataContributorRoleId = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    accessTier: 'Hot'
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    isVersioningEnabled: true
    deleteRetentionPolicy: {
      enabled: true
      days: 30
    }
  }
}

resource gamesContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'games'
  properties: { publicAccess: 'None' }
}

resource dictionaryContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'dictionary'
  properties: { publicAccess: 'None' }
}

resource pushContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'push'
  properties: { publicAccess: 'None' }
}

resource dpContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: 'dataprotection'
  properties: { publicAccess: 'None' }
}

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = if (enableAppInsights) {
  name: 'log-${appPrefix}-${take(suffix, 6)}'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: json('0.1')
    }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = if (enableAppInsights) {
  name: 'appi-${appPrefix}-${take(suffix, 6)}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalytics.id
  }
}

// Azure App Service Free F1 (Linux): $0/mo compute, native WebSockets (5 concurrent), does NOT consume Container App Environment quota.
resource plan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: planName
  location: location
  kind: 'linux'
  sku: {
    name: 'F1'
    tier: 'Free'
  }
  properties: {
    reserved: true
  }
}

var baseAppSettings = [
  { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
  { name: 'Balda__AuthMode', value: 'EntraId' }
  { name: 'Balda__AllowedPlayers__0__ObjectId', value: player1ObjectId }
  { name: 'Balda__AllowedPlayers__0__DisplayName', value: player1DisplayName }
  { name: 'Balda__AllowedPlayers__0__Slot', value: '1' }
  { name: 'Balda__AllowedPlayers__1__ObjectId', value: player2ObjectId }
  { name: 'Balda__AllowedPlayers__1__DisplayName', value: player2DisplayName }
  { name: 'Balda__AllowedPlayers__1__Slot', value: '2' }
  { name: 'AzureAd__Instance', value: 'https://login.microsoftonline.com/' }
  { name: 'AzureAd__TenantId', value: entraTenantId }
  { name: 'AzureAd__ClientId', value: entraClientId }
  { name: 'AzureAd__CallbackPath', value: '/signin-oidc' }
  { name: 'Storage__Provider', value: 'AzureBlob' }
  { name: 'Storage__BlobServiceUri', value: storage.properties.primaryEndpoints.blob }
  { name: 'Push__Vapid__Subject', value: vapidSubject }
  { name: 'Push__Vapid__PublicKey', value: vapidPublicKey }
  { name: 'Push__Vapid__PrivateKey', value: vapidPrivateKey }
]

var signalRSettings = empty(azureSignalRConnectionString) ? [] : [
  { name: 'Azure__SignalR__ConnectionString', value: azureSignalRConnectionString }
]

var insightsSettings = !enableAppInsights ? [] : [
  { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', value: appInsights.properties.ConnectionString }
]

resource webApp 'Microsoft.Web/sites@2023-12-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet Balda.Server.dll'
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      http20Enabled: true
      webSocketsEnabled: true
      appSettings: concat(baseAppSettings, signalRSettings, insightsSettings)
    }
  }
}

resource blobRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, webApp.id, storageBlobDataContributorRoleId)
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', storageBlobDataContributorRoleId)
    principalId: webApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

output webAppUrl string = 'https://${webApp.properties.defaultHostName}'
output webAppName string = webApp.name
output storageAccountName string = storage.name
output redirectUri string = 'https://${webApp.properties.defaultHostName}/signin-oidc'
