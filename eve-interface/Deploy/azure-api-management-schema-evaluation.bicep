// A request schema on Eve Functions, evaluation, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var evaluationSchemaName = 'evaluationRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${evaluationSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          ListEvaluationsRequest: {
            type: 'object'
            properties: {
              id: {
                type: 'string'
                description: 'One evaluation\'s id, to have it written out as create_evaluation takes it; leave it out to list every evaluation a line each.'
              }
            }
          }
          CreateEvaluationRequest: {
            type: 'object'
            required: [
              'evaluation'
            ]
            properties: {
              evaluation: {
                type: 'string'
                description: 'The evaluation\'s JSON, as list_evaluations writes one out; keep its id to save a new version of it, or leave the id out to save a new evaluation.'
              }
            }
          }
          RunEvaluationRequest: {
            type: 'object'
            required: [
              'evaluationId'
            ]
            properties: {
              evaluationId: {
                type: 'string'
                description: 'The evaluation to run, by id, as list_evaluations gives it.'
              }
              runOrder: {
                type: 'string'
                enum: [
                  'parallel'
                  'serial'
                ]
                description: 'parallel plays its trials side by side, serial one at a time; parallel when left out.'
              }
              timeZone: {
                type: 'string'
                description: 'The person\'s IANA time zone, such as America/Chicago, for the trials\' times.'
              }
            }
          }
          ReadRunRequest: {
            type: 'object'
            properties: {
              runId: {
                type: 'string'
                description: 'The run to read, as run_evaluation gave it; leave it out for the newest runs.'
              }
            }
          }
          SetThumbRequest: {
            type: 'object'
            properties: {
              trialId: {
                type: 'string'
                description: 'The trial that gave the answer, as get_run_detail gives it on each answer.'
              }
              questionId: {
                type: 'string'
                description: 'The question it answered, as get_run_detail gives it.'
              }
              thumb: {
                type: 'string'
                enum: [
                  'up'
                  'down'
                  'none'
                ]
                description: 'up for a good answer, down for a bad one, none to clear the thumb.'
              }
            }
            required: [
              'trialId'
              'questionId'
              'thumb'
            ]
          }
          ListThumbsRequest: {
            type: 'object'
            properties: {
              thumb: {
                type: 'string'
                enum: [
                  'down'
                  'up'
                ]
                description: 'down for the answers judged bad, up for the good; down when left out.'
              }
            }
          }
          GetRunDetailRequest: {
            type: 'object'
            properties: {
              runId: {
                type: 'string'
                description: 'The run to read, as read_run or run_evaluation gave it.'
              }
            }
            required: [
              'runId'
            ]
          }
        }
      }
    }
  }
}
