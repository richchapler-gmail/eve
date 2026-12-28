// A request schema on Eve Functions, decisions, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var decisionsSchemaName = 'decisionsRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${decisionsSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetDecisionsRequest: {
            type: 'object'
            properties: {
              decisionId: {
                type: 'string'
                description: 'One decision\'s id, to read its whole history instead of the list.'
              }
              kind: {
                type: 'string'
                enum: [
                  'Decision'
                  'Platform'
                  'Incident'
                ]
                description: 'Only decisions of this kind: Decision, a choice made; Platform, how Azure behaves where it surprises; Incident, a mistake easily repeated.'
              }
              subject: {
                type: 'string'
                description: 'Only decisions on this subject, lowercase words joined by hyphens.'
              }
              status: {
                type: 'string'
                enum: [
                  'In Force'
                  'Replaced'
                ]
                description: 'Only decisions with this status; every status when left out.'
              }
              words: {
                type: 'string'
                description: 'Only decisions whose id, title, what was decided or why holds these words.'
              }
              count: {
                type: 'integer'
                minimum: 1
                description: 'How many, newest first; every one when left out. The total in the answer says how many match.'
              }
            }
          }
          SetDecisionRequest: {
            type: 'object'
            required: [
              'decisionId'
            ]
            properties: {
              decisionId: {
                type: 'string'
                description: 'The decision\'s name, lowercase words joined by hyphens, starting decision-, platform- or incident-, such as decision-the-queue-is-a-table-of-items-each-kept-whole; an id already saved is changed, a new one added.'
              }
              kind: {
                type: 'string'
                enum: [
                  'Decision'
                  'Platform'
                  'Incident'
                ]
                description: 'Read from the id\'s first word when left out.'
              }
              title: {
                type: 'string'
                description: 'The claim it makes, in a few words; needed for a new decision.'
              }
              decided: {
                type: 'string'
                description: 'What was decided, or how the platform behaves, or what went wrong; needed for a new decision.'
              }
              why: {
                type: 'string'
                description: 'Why, and what breaks if it is undone.'
              }
              reopensIf: {
                type: 'string'
                description: 'What would make it worth deciding again.'
              }
              status: {
                type: 'string'
                enum: [
                  'In Force'
                  'Replaced'
                ]
                description: 'In Force for a new decision when left out.'
              }
              replacedBy: {
                type: 'string'
                description: 'The decision that replaced it, needed when its status is Replaced.'
              }
              subject: {
                type: 'string'
                description: 'What it is about, lowercase words joined by hyphens, such as web-interface.'
              }
              itemId: {
                type: 'string'
                description: 'The queue item it settled, where there is one.'
              }
            }
          }
        }
      }
    }
  }
}
