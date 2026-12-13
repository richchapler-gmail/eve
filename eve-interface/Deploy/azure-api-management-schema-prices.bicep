// A request schema on Eve Functions, prices, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var pricesSchemaName = 'pricesRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${pricesSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          PricesRequest: {
            type: 'object'
            properties: {}
          }
          SetPricesRequest: {
            type: 'object'
            required: [
              'model'
            ]
            properties: {
              model: {
                type: 'string'
                description: 'The model to price, as get_prices names it.'
              }
              inputPerMillion: {
                type: 'number'
                minimum: 0
                description: 'Dollars per million uncached input tokens; the price in force when left out.'
              }
              cacheWritePerMillion: {
                type: 'number'
                minimum: 0
                description: 'Dollars per million cache-write tokens; the price in force when left out.'
              }
              cacheReadPerMillion: {
                type: 'number'
                minimum: 0
                description: 'Dollars per million cache-read tokens; the price in force when left out.'
              }
              outputPerMillion: {
                type: 'number'
                minimum: 0
                description: 'Dollars per million output tokens; the price in force when left out.'
              }
            }
          }
        }
      }
    }
  }
}
