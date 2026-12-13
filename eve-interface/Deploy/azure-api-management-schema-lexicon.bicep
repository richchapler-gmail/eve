// A request schema on Eve Functions, lexicon, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var lexiconSchemaName = 'lexiconRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${lexiconSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          LexiconRequest: {
            type: 'object'
            required: [
              'lexicon'
            ]
            properties: {
              lexicon: {
                type: 'string'
                enum: [
                  'Treebank'
                  'WordNet'
                  'Wiktionary'
                  'Brown'
                ]
                description: 'The lexicon, by name: Treebank, WordNet, Wiktionary or Brown.'
              }
            }
          }
        }
      }
    }
  }
}
