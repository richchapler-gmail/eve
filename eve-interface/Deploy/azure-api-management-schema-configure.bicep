// A request schema on Eve Functions, configure, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var configureSchemaName = 'configureRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${configureSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetInstructionsRequest: {
            type: 'object'
            properties: {}
          }
          SetInstructionRequest: {
            type: 'object'
            properties: {
              id: {
                type: 'string'
                description: 'The instruction to change or delete; left out, a new one is added.'
              }
              text: {
                type: 'string'
                description: 'The instruction, said as you would say it to her.'
              }
              retired: {
                type: 'boolean'
                description: 'True to delete the instruction.'
              }
            }
          }
          GetAssistantNameRequest: {
            type: 'object'
            properties: {}
          }
          SetAssistantNameRequest: {
            type: 'object'
            properties: {
              name: {
                type: 'string'
                description: 'The name the assistant answers to, at most 24 characters; blank makes it eve again.'
              }
            }
          }
          GetEnrichSettingsRequest: {
            type: 'object'
            properties: {}
          }
          SetEnrichSettingsRequest: {
            type: 'object'
            properties: {
              similarityThreshold: {
                type: 'number'
                description: 'How close a past turn must be to be packed, 0 to 1.'
              }
              mostPacked: {
                type: 'number'
                description: 'How many transcripts and chunks are packed at most.'
              }
              turnsBefore: {
                type: 'number'
                description: 'How many turns before each packed one are packed with it.'
              }
              assistantWeight: {
                type: 'number'
                description: 'How much the assistant\'s words weigh against the person\'s, 0 to 1.'
              }
              rarityBar: {
                type: 'number'
                description: 'How close a word must be to count as found when its rarity is weighed, 0 to 1.'
              }
              packDeviations: {
                type: 'number'
                description: 'How many standard deviations over the mean a Word Sum must stand to be packed, 0 to 3.'
              }
            }
          }
        }
      }
    }
  }
}
