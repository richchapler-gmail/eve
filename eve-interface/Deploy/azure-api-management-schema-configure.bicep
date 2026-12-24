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
            properties: {
              for: {
                type: 'string'
                description: 'Only the instructions of one of eve\'s own, by name, such as Developer 1, which gives the developers\' shared ones too, or Cost Manager; or of a person, by user id. Every instruction when left out.'
              }
            }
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
              for: {
                type: 'string'
                description: 'Whom it is for: all, everyone; me, only the person signed in; Developers, eve\'s developers together; Testers, her testers together; one of eve\'s own by name, such as Developer 1 or Cost Manager; or a person, by user id. Left out, what it was for before, else everyone.'
              }
            }
          }
          GetModelsRequest: {
            type: 'object'
            properties: {}
          }
          SetModelRequest: {
            type: 'object'
            required: [
              'job'
              'family'
            ]
            properties: {
              job: {
                type: 'string'
                description: 'The job to change, as get_models names it, such as Re-Chunk.'
              }
              family: {
                type: 'string'
                description: 'The kind of model it runs on, whose newest is used: Haiku, Sonnet or Opus.'
              }
            }
          }
          PurgeDataRequest: {
            type: 'object'
            required: [
              'kind'
            ]
            properties: {
              kind: {
                type: 'string'
                description: 'What to empty: transcripts, graph, logs or costs; rejected, the nodes and edges the graph\'s capture rule would not take now, for everyone; or scheduled, the reports scheduled runs recorded as turns, each kept as a Logs row first, with what was made from them alone, for everyone.'
              }
              userId: {
                type: 'string'
                description: 'Empty only this person\'s rows; left out with nothing else named, the asking person\'s own.'
              }
              exceptUserId: {
                type: 'string'
                description: 'Empty everyone\'s rows but this person\'s.'
              }
              userIdStartsWith: {
                type: 'string'
                description: 'Empty the rows of every person whose id begins with this, such as tr- for every trial user.'
              }
              everyone: {
                type: 'boolean'
                description: 'True to empty everyone\'s rows.'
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
              bronzePadding: {
                type: 'integer'
                description: 'Bronze Padding: how many transcripts before a new one the live chunker reads beside it, never chunked, 0 to 3.'
              }
              silverPaddingBefore: {
                type: 'integer'
                description: 'Silver Padding Before: how many transcripts before each one Re-Chunk reads, 0 to 5.'
              }
              silverPaddingAfter: {
                type: 'integer'
                description: 'Silver Padding After: how many transcripts after each one Re-Chunk reads, 0 to 5.'
              }
            }
          }
        }
      }
    }
  }
}
