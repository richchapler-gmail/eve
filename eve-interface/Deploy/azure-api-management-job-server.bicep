// Eve Jobs, the gateway's MCP server for the tools Data Factory calls, and the REST API behind it: in one file with both policies, since either API standing
// without its policy would be a door with nobody at it. A chat's server is another, and offers none of these.
param serviceName string
param namePrefix string
param functionAppHost string
param jobServerPolicy string
param jobApiPolicy string

@description('true when the MCP server already exists: it is then left alone, since a write to it takes every tool away until each is written again')
param jobServerExists string = 'false'

var jobServerName = '${namePrefix}-jobs-mcp'
var jobApiName = '${namePrefix}-jobs'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${jobApiName}'
  properties: {
    displayName: '${namePrefix} Jobs Functions'
    description: 'The function app\'s job functions, each routed <name>/invoke, reached only through Eve Jobs.'
    path: jobApiName
    protocols: [
      'https'
    ]
    serviceUrl: 'https://${functionAppHost}/api/functions'
    subscriptionRequired: false
  }
}

resource apiPolicy 'Microsoft.ApiManagement/service/apis/policies@2024-05-01' = {
  name: '${serviceName}/${jobApiName}/policy'
  properties: {
    format: 'rawxml'
    value: jobApiPolicy
  }
  dependsOn: [
    api
  ]
}

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${jobApiName}/jobRequest'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          JobRequest: {
            type: 'object'
            properties: {
              pipelineRunId: {
                type: 'string'
                description: 'The Data Factory run that asks, so the job can look whether an earlier one is still at work.'
              }
            }
          }
        }
      }
    }
  }
  dependsOn: [
    apiPolicy
  ]
}

resource server 'Microsoft.ApiManagement/service/apis@2025-09-01-preview' = if (jobServerExists != 'true') {
  name: '${serviceName}/${jobServerName}'
  properties: {
    type: 'mcp'
    displayName: '${namePrefix} Jobs'
    description: 'Eve\'s scheduled jobs as MCP tools, for her Data Factory alone.'
    path: jobServerName
    protocols: [
      'https'
    ]
    subscriptionRequired: false
  }
}

resource serverPolicy 'Microsoft.ApiManagement/service/apis/policies@2025-09-01-preview' = {
  name: '${serviceName}/${jobServerName}/policy'
  properties: {
    format: 'rawxml'
    value: jobServerPolicy
  }
  dependsOn: [
    server
  ]
}

module toolRefineChunks 'azure-api-management-job-tool-refine-chunks.bicep' = {
  name: '${namePrefix}-jobs-tool-refine-chunks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    schema
    serverPolicy
  ]
}
