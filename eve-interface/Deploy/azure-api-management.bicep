// The API Management gateway that puts an MCP face on Eve's functions; its system-assigned identity is how the gateway calls the function app.
metadata description = 'The API Management gateway; the API and MCP server are API Management MCP Server\'s.'

param serviceName string
param location string
param publisherEmail string
param publisherName string

resource gateway 'Microsoft.ApiManagement/service@2024-05-01' = {
  name: serviceName
  location: location
  sku: {
    name: 'Developer'
    capacity: 1
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    publisherEmail: publisherEmail
    publisherName: publisherName
  }
}
