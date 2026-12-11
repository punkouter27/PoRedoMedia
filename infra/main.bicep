// PoRedoMedia's Azure resources, as they run today (read from the live resource group PoRedoMedia, 2026-11-20).
// Scope: resource group. Preview with `az deployment group what-if`; CI never deploys this file.
// Not here on purpose: Key Vault kv-poshared2 and its access policy for the app's identity live in the shared
// resource group PoShared (scripts/ensure-azure-access.ps1 grants them), and the app's secrets are in that vault.

@description('Region of every resource in this group.')
param location string = resourceGroup().location

@description('App Service plan (Linux).')
param planName string

@description('App Service plan SKU. F1 (Free) has no Always On and 1 GB of disk.')
param planSku string = 'F1'

@description('App Service that hosts the API and the Blazor client.')
param appName string

@description('Storage account: Library blobs, runs, settings and tokens (Tables).')
param storageName string

@description('Key Vault the app reads its PoRedoMedia--* secrets from at startup.')
param keyVaultUri string

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: planName
  location: location
  kind: 'linux'
  sku: {
    name: planSku
  }
  properties: {
    reserved: true // Linux
  }
}

resource app 'Microsoft.Web/sites@2024-04-01' = {
  name: appName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned' // reads kv-poshared2
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    clientAffinityEnabled: false
    publicNetworkAccess: 'Enabled'
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet PoRedoMedia.Api.dll'
      alwaysOn: false // not available on F1
      webSocketsEnabled: true // SignalR run progress (/hubs/run)
      http20Enabled: true
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      use32BitWorkerProcess: false
      appSettings: [
        {
          name: 'KeyVault__Uri'
          value: keyVaultUri
        }
        {
          // Owner decision 2026-12-11: any Microsoft account may sign in (no allow-list). Without this or
          // Auth__AllowedEmails the API refuses to start in Production.
          name: 'Auth__AllowAnyMicrosoftAccount'
          value: 'true'
        }
      ]
    }
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageName
  location: location
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    accessTier: 'Hot'
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
  }
}

// Browsers upload straight to blob storage with a SAS link (PUT) and read results back (GET), so blobs allow CORS.
resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    deleteRetentionPolicy: {
      enabled: false
      allowPermanentDelete: false
    }
    cors: {
      corsRules: [
        {
          // The local dev loop (http://localhost:4100) uses this account too: real data in development, no Azurite.
          allowedOrigins: ['https://${appName}.azurewebsites.net', 'http://localhost:4100']
          allowedMethods: ['PUT', 'GET', 'HEAD', 'OPTIONS']
          allowedHeaders: ['x-ms-*', 'content-type', 'content-length']
          exposedHeaders: ['ETag']
          maxAgeInSeconds: 3600
        }
      ]
    }
  }
}

// Test data only: the Integration tier, scripts/run-e2e.ps1 and scripts/screenshots.ps1 (never Azurite, never the live account).
resource testStorage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: '${storageName}test'
  location: location
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    accessTier: 'Hot'
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
  }
}

output appUrl string = 'https://${app.properties.defaultHostName}'
output appPrincipalId string = app.identity.principalId
