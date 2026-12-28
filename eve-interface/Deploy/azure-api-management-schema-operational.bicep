// A request schema on Eve Functions, operational, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var operationalSchemaName = 'operationalRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${operationalSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetTranscriptsRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Only rows holding this.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
            }
          }
          GetChunksRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Only rows holding this.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
              tier: {
                type: 'string'
                enum: [
                  'All'
                  'Bronze'
                  'Silver'
                  'Gold'
                ]
                description: 'Only chunks of this tier; All when left out.'
              }
              sort: {
                type: 'string'
                enum: [
                  'Newest'
                  'Most Said'
                  'Most Silver'
                  'Most Bronze'
                ]
                description: 'Newest first, or what the most turns, Bronze chunks or, for Gold, Silver facts stand behind first; Newest when left out.'
              }
              sourceKeys: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'A row\'s SourceKeys, to read the Bronze chunks behind it instead of a page.'
              }
              sourceTurnIds: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'A row\'s SourceTurnIds, to read the person asking\'s turns behind it instead of a page.'
              }
            }
          }
          GetCacheRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Only rows holding this.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
              check: {
                type: 'string'
                description: 'A text to look for in the cache, as check_cache reads it; answers whether it is cached instead of a page.'
              }
            }
          }
          GetGraphRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Only rows holding this.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
              node: {
                type: 'string'
                description: 'A node whose links to read beside the page.'
              }
            }
          }
          GetTranscriptTurnRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Only turns holding this.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which turn, from 0, the newest.'
              }
            }
          }
          GetGraphDrawingRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'A word to find; the nodes it names and those within hops of them are drawn.'
              }
              hops: {
                type: 'integer'
                minimum: 1
                description: 'How far from a found node to draw; 1 when left out.'
              }
            }
          }
          GetGraphSelectionRequest: {
            type: 'object'
            properties: {
              node: {
                type: 'string'
                description: 'The node pressed.'
              }
              edge: {
                type: 'string'
                description: 'The edge pressed, by its id.'
              }
            }
          }
          GetNightlyRequest: {
            type: 'object'
            properties: {}
          }
          RechunkChunksRequest: {
            type: 'object'
            properties: {
              subject: {
                type: 'string'
                description: 'One subject, such as a dog\'s name, whose chunks in its newest six turns are rechunked now, out of order; left out, the next turns after the last Re-Chunk.'
              }
              refused: {
                type: 'boolean'
                description: 'True to judge again, by today\'s gates and with no model call, the facts earlier Re-Chunks kept in the quarantine, and put back in Silver those that now pass; no Bronze is read then.'
              }
            }
          }
          CompareChunkingModelsRequest: {
            type: 'object'
            properties: {
              turns: {
                type: 'integer'
                description: 'How many of the person\'s newest turns to chunk again, five when left out, ten at most.'
              }
              transcriptIds: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The turns to chunk again, as an earlier comparison named them, so a comparison can be run again on the same turns; up to ten.'
              }
            }
          }
          DistillChunksRequest: {
            type: 'object'
            properties: {
              subject: {
                type: 'string'
                description: 'The subject whose chunks are read, such as a dog\'s name; left out, the person\'s most named subject with no Gold yet.'
              }
            }
          }
          JudgeNodesRequest: {
            type: 'object'
            properties: {
              countOnly: {
                type: 'boolean'
                description: 'True to count what waits and what was judged, with no model and nothing written.'
              }
              word: {
                type: 'string'
                description: 'One word to judge wherever it was said, such as fall; left out, the newest words not yet judged.'
              }
              most: {
                type: 'integer'
                description: 'The most words to judge; 100 when left out, which is the most there is.'
              }
            }
          }
          SuspectJokesRequest: {
            type: 'object'
            properties: {
              before: {
                type: 'string'
                description: 'Read the turns said before this moment, as the answer before gave it in next; now when left out.'
              }
              turns: {
                type: 'integer'
                description: 'The most turns to read; 100 when left out, which is the most there is.'
              }
            }
          }
          MarkJokesRequest: {
            type: 'object'
            required: [
              'keys'
            ]
            properties: {
              keys: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The chunks, each by the key suspect_jokes gave it, from up to 40 turns; send all of one turn\'s together.'
              }
              kind: {
                type: 'string'
                enum: [
                  'joke'
                  'fact'
                  'opinion'
                  'preference'
                  'plan'
                  'question'
                ]
                description: 'joke when left out; another kind takes back a chunk that was meant after all.'
              }
            }
          }
          MakeSilverNodesRequest: {
            type: 'object'
            required: [
              'turns'
            ]
            properties: {
              turns: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The turns to read, by transcript id, at most ten.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep what is made; left out, it is only returned.'
              }
            }
          }
          MakeGoldNodesRequest: {
            type: 'object'
            properties: {
              nodes: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The Silver nodes to join, by id, at most 150.'
              }
              turns: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'In place of nodes, turns by transcript id, at most ten, to try Gold from Silver that is only tried; never with write.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep what is made; left out, it is only returned.'
              }
            }
          }
          MakeSilverChunksRequest: {
            type: 'object'
            properties: {
              turns: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The turns to read, by transcript id, at most 100; leave out when conversation is given.'
              }
              conversation: {
                type: 'string'
                description: 'In place of turns, a whole conversation, by the transcript id of any turn in it. It is every turn of one channel on one UTC day.'
              }
              piece: {
                type: 'integer'
                description: 'Which piece of a conversation of more than 100 turns, from 1, the first when left out; it is cut at its longest pauses and the answer says how many pieces there are.'
              }
              size: {
                type: 'string'
                description: 'The size of model every call goes to: Small, Medium or Large; Small when left out.'
              }
              once: {
                type: 'boolean'
                description: 'True to ask one model once with every rule in place of the many small calls, for comparison; never with write.'
              }
              timeZone: {
                type: 'string'
                description: 'The person\'s IANA time zone, such as America/Chicago, so each day is the day it was for them.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep what this call makes; left out, it is only returned. A second call makes its own memories anew, never the first call\'s.'
              }
            }
          }
          GetNodeLineageRequest: {
            type: 'object'
            properties: {
              word: {
                type: 'string'
                description: 'A word on the graph, such as rex.'
              }
              id: {
                type: 'string'
                description: 'In place of word, one Silver or Gold node by its id.'
              }
            }
          }
          GetLogsRequest: {
            type: 'object'
            properties: {
              range: {
                type: 'string'
                enum: [
                  'Last Hour'
                  'Today'
                  'Everything'
                ]
                description: 'How far back to read; Last Hour when left out.'
              }
              types: {
                type: 'string'
                description: 'The Types to keep, joined by commas; every Type when left out.'
              }
              levels: {
                type: 'string'
                description: 'The Levels to keep, joined by commas; every Level when left out.'
              }
              search: {
                type: 'string'
                description: 'Only rows whose message or detail holds this.'
              }
              before: {
                type: 'string'
                description: 'Read rows older than this instant, the oldest a page read, to page on.'
              }
              offsetMinutes: {
                type: 'integer'
                description: 'The reader\'s offset from UTC in minutes, so Today starts at their midnight.'
              }
            }
          }
          SetContestRequest: {
            type: 'object'
            properties: {
              questionId: {
                type: 'string'
                description: 'The question, by its id.'
              }
              contested: {
                type: 'boolean'
                description: 'True to contest it, setting it aside from every draw; false to withdraw the contest. True when left out.'
              }
              because: {
                type: 'string'
                description: 'Why the expected answer is wrong, or why the contest is withdrawn, in plain words; needed.'
              }
            }
          }
          AddQuestionSetVersionRequest: {
            type: 'object'
            properties: {}
          }
        }
      }
    }
  }
}
