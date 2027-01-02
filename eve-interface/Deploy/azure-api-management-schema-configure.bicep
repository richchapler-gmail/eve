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
          GetPromptsRequest: {
            type: 'object'
            properties: {
              name: {
                type: 'string'
                description: 'One prompt\'s name, such as Re-Chunk; every prompt when left out.'
              }
              history: {
                type: 'boolean'
                description: 'True, with a name, to list its versions too, newest first.'
              }
            }
          }
          SetPromptRequest: {
            type: 'object'
            required: [
              'name'
            ]
            properties: {
              name: {
                type: 'string'
                description: 'The prompt to change, as get_prompts names it, such as Select Memories.'
              }
              newName: {
                type: 'string'
                description: 'What it is to be called from now on, a verb and a noun as a guide; refused when another prompt has the name. What was kept under the old name still belongs to it.'
              }
              words: {
                type: 'string'
                description: 'Its new words, whole. Left out when version is given.'
              }
              version: {
                type: 'integer'
                description: 'An earlier version to put back, in place of words.'
              }
              because: {
                type: 'string'
                description: 'Why it is changed, in one sentence, kept with the version.'
              }
              readVersion: {
                type: 'integer'
                description: 'The version that was read before changing it; if it has been changed since, nothing is saved.'
              }
              personSaid: {
                type: 'string'
                description: 'From a chat, with words: the person\'s own yes to these very words, copied exactly from what they said right after your answer showed them. Never a yes to something else, and left out when there is none.'
              }
              reviewedBy: {
                type: 'string'
                description: 'From a chat, with words: who read these very words before they are saved, pe, the Prompt Expert. Never whoever wrote them, and left out when she has not read them.'
              }
              verdict: {
                type: 'string'
                description: 'What pe said of these very words: Passed, or Turned Back, which saves nothing.'
              }
              tried: {
                type: 'string'
                description: 'What these words were tried on and how it went, in at most 300 characters, such as Right on 11 of 12, one owner guessed. Kept with the version.'
              }
              turns: {
                type: 'integer'
                description: 'On how many turns they were tried, one at least.'
              }
              tier: {
                type: 'string'
                description: 'Only to add a prompt eve does not have: the tier it works for, Bronze Chunk, Silver Chunk or Gold Chunk.'
              }
              position: {
                type: 'integer'
                description: 'Its place in its tier, the lowest first; those eve was built with stand at 10, 20 and so on. The first is given what was said and no memories yet.'
              }
              reads: {
                type: 'string'
                description: 'Which of the memories so far it is given: Every Memory or Refused Memories; for Gold Chunk, Each Memory, to judge every one by itself, Each Memory\'s Name, to name them, Every Memory with the Gold, or The Gold Alone.'
              }
              size: {
                type: 'string'
                description: 'The size of model it runs on, Small, Medium or Large, for a Silver Chunk prompt.'
              }
              inUse: {
                type: 'boolean'
                description: 'False to turn it off, true to turn it on.'
              }
            }
          }
          TryPromptsRequest: {
            type: 'object'
            required: [
              'said'
            ]
            properties: {
              said: {
                type: 'string'
                description: 'The words to try, as somebody would say them to eve.'
              }
              unsaved: {
                type: 'string'
                description: 'Words not saved yet, to try in place of the ones in use: a JSON object of each prompt\'s name and its whole words, such as {"Select Memories": "..."}.'
              }
              saidAt: {
                type: 'string'
                description: 'When they were said, as the answer before gave it, so every step is told the same time; now when left out.'
              }
              replies: {
                type: 'string'
                description: 'The calls the answers so far gave, as a JSON list, so none is made again; left out on the first.'
              }
            }
          }
          SetModelRequest: {
            type: 'object'
            required: [
              'job'
              'size'
            ]
            properties: {
              job: {
                type: 'string'
                description: 'The job to change, as get_models names it, such as Re-Chunk.'
              }
              size: {
                type: 'string'
                description: 'The size of model it runs on: Small, Medium or Large; get_models says which model each is.'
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
                description: 'What to empty: transcripts, graph, logs or costs, the asking person\'s own rows alone; rejected, the nodes and edges the graph\'s capture rule would not take now, for everyone; or scheduled, the reports scheduled runs recorded as turns, each kept as a Logs row first, with what was made from them alone, for everyone.'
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
              silverFollowsBronze: {
                type: 'integer'
                description: 'Silver Follows Bronze: 1 makes the Silver of each thing said, its memories and its nodes, as soon as its Bronze is kept, 0 makes none. Turned on only when the person says so in this conversation, since each turn then costs a few model calls.'
              }
              recallThroughNodes: {
                type: 'integer'
                description: 'Recall Through Nodes: 1 reads only the memories tied to the nodes that match a prompt, by the rules of the Memory Rule Set alone, 0 scores every memory. Turned on or off only when the person says so in this conversation.'
              }
              nodeScore: {
                type: 'number'
                description: 'Node Score: how close a node must be to a noun or place of the prompt for the memories tied to it to be read, 0 to 1. Used while Recall Through Nodes is on.'
              }
              goldOnSchedule: {
                type: 'integer'
                description: 'Gold On A Schedule: 1 has the clock join each new Silver memory with what is already kept of the same subject and topic, and keep the Gold, from then on, 0 makes none. Only the web page turns it on, since each new memory then costs a few model calls; a chat may turn it off.'
              }
              goldNodesOnSchedule: {
                type: 'integer'
                description: 'Gold Nodes On A Schedule: 1 has the clock put each new Silver node with every other name for its thing, from then on, 0 makes none. Only the web page turns it on, since each batch of new nodes then costs a model call or two; a chat may turn it off.'
              }
              leaveOutDropped: {
                type: 'integer'
                description: 'Leave Out What Silver Dropped: 1 leaves out of recall and the graph each Bronze line behind a memory Silver dropped, such as a joke, 0 leaves them in. Nothing is deleted either way.'
              }
              leaveOutRefused: {
                type: 'integer'
                description: 'Leave Out What Silver Refused: 1 leaves out of recall and the graph each Bronze line behind a memory Silver still refused after writing it again, 0 leaves them in. Nothing is deleted either way.'
              }
              promptKeptAtOnce: {
                type: 'integer'
                description: 'Prompt Kept At Once: 1 starts making what the person says into memory as they say it, and keeps it even if no answer comes, 0 waits for the answer.'
              }
              bronzeNodeReadsEve: {
                type: 'integer'
                description: 'Bronze Node Reads Eve: 1 has the Bronze Node prompt, while it is in use, name the things in what eve answers too, 0 only in what the person says.'
              }
              bronzeNodesFromPrompt: {
                type: 'integer'
                description: 'Bronze Nodes From The Prompt: 1 has recall, the graph and Silver go by the things the Bronze Node prompt named, in every turn it has read, 0 by the words of the dictionary alone. Nothing is deleted either way.'
              }
              nodeBackfillTurns: {
                type: 'integer'
                description: 'Older Turns A Day: how many turns from before the Bronze Node prompt the clock reads into nodes each day, 0 to 2000, a word and its family at a time; 0 reads none. Only the web page raises it from 0, since each costs a few small calls; a chat may set it to 0.'
              }
            }
          }
        }
      }
    }
  }
}
