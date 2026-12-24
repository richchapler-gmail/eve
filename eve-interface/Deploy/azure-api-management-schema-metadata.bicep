// A request schema on Eve Functions, metadata, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var metadataSchemaName = 'metadataRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${metadataSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetExcludedWordsRequest: {
            type: 'object'
            properties: {}
          }
          SetExcludedWordsRequest: {
            type: 'object'
            required: [
              'words'
            ]
            properties: {
              words: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The words to exclude, or to bring back when excluded is false.'
              }
              excluded: {
                type: 'boolean'
                description: 'True to keep the words out of the graph, false to bring them back; true when left out.'
              }
              because: {
                type: 'string'
                description: 'Why; a proposed word\'s own reason when left out.'
              }
            }
          }
          GetDictionaryWordsRequest: {
            type: 'object'
            properties: {}
          }
          SetDictionaryWordsRequest: {
            type: 'object'
            required: [
              'words'
            ]
            properties: {
              words: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The words to add, or to take out when kept is false, each one word.'
              }
              kept: {
                type: 'boolean'
                description: 'True to add the words, false to take them out; true when left out.'
              }
            }
          }
          GetWordsRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Only words containing this.'
              }
              sort: {
                type: 'string'
                enum: [
                  'Word'
                  'Tag'
                  'Lexicons'
                ]
                description: 'The column sorted by; Word when left out.'
              }
              descending: {
                type: 'boolean'
                description: 'Sorted high to low.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
              parts: {
                type: 'array'
                items: {
                  type: 'string'
                  enum: [
                    'NOUN'
                    'PROPN'
                    'VERB'
                    'AUX'
                    'ADJ'
                    'ADV'
                    'PRON'
                    'DET'
                    'ADP'
                    'CCONJ,SCONJ'
                    'PART'
                    'NUM'
                    'INTJ'
                    'X,SYM'
                  ]
                }
                description: 'Only words some lexicon gives one of these parts.'
              }
              lexicons: {
                type: 'array'
                items: {
                  type: 'string'
                  enum: [
                    'Treebank'
                    'WordNet'
                    'Wiktionary'
                    'Brown'
                  ]
                }
                description: 'Only words these lexicons hold.'
              }
              sources: {
                type: 'boolean'
                description: 'Also each lexicon\'s rows by part, for a chart of the sources.'
              }
            }
          }
          ListLocationsRequest: {
            type: 'object'
            properties: {}
          }
          ListNamesRequest: {
            type: 'object'
            properties: {}
          }
        }
      }
    }
  }
}
