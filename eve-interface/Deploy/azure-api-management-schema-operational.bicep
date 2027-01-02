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
                description: 'Only transcripts holding every one of these words, in any order; words in quotation marks are found as they stand, a day such as December 22 finds that day, and a transcript\'s id finds it alone with all that was pasted.'
              }
              page: {
                type: 'integer'
                minimum: 0
                description: 'Which page of 50, from 0.'
              }
              timeZone: {
                type: 'string'
                description: 'The person\'s IANA time zone, such as America/Chicago, so a day is theirs; America/Chicago when left out.'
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
              sourceSilverIds: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'A Gold row\'s SourceSilverIds, to read the Silver it was made from instead of a page.'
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
              made: {
                type: 'boolean'
                description: 'True to also give what the turn became: the Silver and Gold memories and nodes made from it, each with what it came from, and what each prompt did on the way.'
              }
            }
          }
          GetTurnAveragesRequest: {
            type: 'object'
            properties: {
              timeZone: {
                type: 'string'
                description: 'The person\'s IANA time zone, such as America/Chicago, so a day ends at their midnight; America/Chicago when left out.'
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
              unsaved: {
                type: 'string'
                description: 'Words not saved yet, to try in place of the ones in use: a JSON object of the Bronze Chunk prompt\'s name and its whole words.'
              }
              ownWordsBefore: {
                type: 'integer'
                description: 'How many characters of eve\'s own last answer her side is shown before the new one, 0 for none; as a live turn is shown it when left out.'
              }
              models: {
                type: 'string'
                enum: [
                  'Live'
                  'All'
                ]
                description: 'Live for the model a live turn runs on alone, about a tenth of the cost, or All for the three worth comparing; when left out, Live with unsaved or ownWordsBefore, otherwise All.'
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
                description: 'The chunks, each as get_transcript_turn gives it, the turn\'s id, a bar and the chunk\'s key, such as id|UserSummary|1, from up to 40 turns; send all of one turn\'s together.'
              }
              kind: {
                type: 'string'
                enum: [
                  'figurative'
                  'joke'
                  'statement'
                  'opinion'
                  'preference'
                  'plan'
                  'question'
                ]
                description: 'figurative when left out, which a joke is too; another kind takes back a chunk that was meant after all.'
              }
            }
          }
          MakeSilverChunksRequest: {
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
                description: 'The turns to make Silver of, by transcript id, at most ten; each is made by itself.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep what is made; left out, it is only returned.'
              }
              unsaved: {
                type: 'string'
                description: 'Words not saved yet, to try in place of the ones in use: a JSON object of each Silver Chunk prompt\'s name and its whole words. Never with write.'
              }
            }
          }
          MakeGoldChunksRequest: {
            type: 'object'
            properties: {
              silver: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The Silver memories to look back from, by silver id, at most five; the newest five when left out.'
              }
              size: {
                type: 'string'
                description: 'Small when left out, or Medium, to compare the two on the same memories.'
              }
              keep: {
                type: 'boolean'
                description: 'True to keep the Gold that is made; false when left out, which only shows it.'
              }
              unsaved: {
                type: 'string'
                description: 'Words not saved yet, to try in place of the ones in use, and prompts that are off, to try as if they were on: a JSON object of each Gold Chunk prompt\'s name and its whole words, or empty words to run it as eve is built with it now. Never with keep.'
              }
            }
          }
          TryRecallRequest: {
            type: 'object'
            required: [
              'prompt'
            ]
            properties: {
              prompt: {
                type: 'string'
                description: 'The words to recall for, as somebody would say them to eve.'
              }
              nodeScore: {
                type: 'number'
                description: 'How close a node must be to one of the words, 0 to 1, for its memories to be read; the lowest score a memory may have when left out.'
              }
              turn: {
                type: 'boolean'
                description: 'True for the words packed exactly as enrich_prompt packs them, given back as get_transcript_turn gives a turn, in place of the two ways side by side; nodeScore is not read.'
              }
              timed: {
                type: 'boolean'
                description: 'True to time the search through nodes part by part as well, each up to and including that part and then whole; it takes up to a minute. Not read with turn.'
              }
              things: {
                type: 'boolean'
                description: 'True to name the things in the words six ways side by side, in place of what comes back: by the dictionaries, by the Tin Node prompt alone, and by it with their words, the person\'s own nodes or both to go by; each with the nodes its names match, its cost and its wait. nodeScore is how close a match must be, and timed is not read. With turn, the turn is packed by what the Tin Node prompt names, though it is off.'
              }
              unsaved: {
                type: 'string'
                description: 'With things, with turn or without, words not saved yet to try in place of Tin Node\'s own: a JSON object such as {"Tin Node": "..."}.'
              }
              timeZone: {
                type: 'string'
                description: 'The person\'s time zone, such as America/Chicago, for the times in what is packed; read with turn alone.'
              }
            }
          }
          MakeSilverNodesRequest: {
            type: 'object'
            properties: {
              turns: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The turns to read, by transcript id, at most ten.'
              }
              nodes: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'In place of turns, kept Silver nodes to take apart by word, by id, at most ten; or kept Gold nodes, each left with its own word alone, and every other name leaves it, a right one too, so read what it returns before write.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep what is made; left out, it is only returned.'
              }
            }
          }
          BackfillNodesRequest: {
            type: 'object'
            properties: {
              word: {
                type: 'string'
                description: 'The word whose turns are read, its plural and its family with it, such as review.'
              }
              most: {
                type: 'integer'
                description: 'The most turns read, from 1 to 10; 10 when left out.'
              }
              turns: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'In place of word, turns by transcript id, at most ten, to try the same ones again.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep the Bronze and Silver made; left out, it is only returned. Gold is then made by the clock.'
              }
              unsaved: {
                type: 'string'
                description: 'Words not saved yet, to try in place of the ones in use: a JSON object of each Bronze Node, Silver Node or Gold Node prompt\'s name and its whole words. Never with write.'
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
              split: {
                type: 'boolean'
                description: 'In place of nodes and turns, true to look over the Gold nodes that go by the same word, at most 150 of them, and put those that are one thing together; with write it is kept, and every version before stays.'
              }
              write: {
                type: 'boolean'
                description: 'True to keep what is made; left out, it is only returned.'
              }
              unsaved: {
                type: 'string'
                description: 'Words not saved yet, to try in place of the ones in use: a JSON object of each Gold Node prompt\'s name, Join Names or Improve Names, and its whole words, or empty words to run it as eve is built with it now. Never with write.'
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
          ListMemoryThumbsRequest: {
            type: 'object'
            properties: {}
          }
          SetMemoryThumbRequest: {
            type: 'object'
            properties: {
              memory: {
                type: 'string'
                description: 'The memory\'s words exactly as they were shown, without its number, kind or stamp; one shown cut short ends in …'
              }
              thumb: {
                type: 'string'
                enum: [
                  'down'
                  'none'
                ]
                description: 'down to turn it down, none to take the thumb back.'
              }
              tier: {
                type: 'string'
                enum: [
                  'Bronze'
                  'Silver'
                  'Gold'
                ]
                description: 'The tier it was shown in; any when left out.'
              }
              why: {
                type: 'string'
                description: 'What the person said is wrong with it, in their words; left out when they gave no reason.'
              }
            }
            required: [
              'memory'
              'thumb'
            ]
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
