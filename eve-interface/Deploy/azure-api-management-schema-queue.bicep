// A request schema on Eve Functions, queue, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var queueSchemaName = 'queueRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${queueSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          QueueRequest: {
            type: 'object'
            properties: {
              itemId: {
                type: 'string'
                description: 'One item\'s id, to read its whole history instead of the list.'
              }
              owner: {
                type: 'string'
                description: 'Whose queue: Eve, which holds her developers\', testers\' and managers\' too; one of those by name, such as Developer 1 or Cost Manager; or Owner for the person asking. Everyone\'s when left out.'
              }
              subject: {
                type: 'string'
                description: 'What it is about, lowercase words joined by hyphens, such as web-interface; every subject when left out.'
              }
              status: {
                type: 'string'
                description: 'Open, Waiting, Blocked, Done or Dropped; every status when left out.'
              }
              next: {
                type: 'integer'
                description: 'How many of What\'s Next to give instead of the list: the open items eve takes up next, with nothing beneath them or waited on still undone and not already in flight: what stops eve, then what is due by now, recurring items among it, then the person\'s priorities in their order, then the rest, each saying which in because; one name\'s own when owner names a person, a developer, a tester or a manager, a person\'s without what is dated later, so read the list for what is coming up.'
              }
              inFlight: {
                type: 'boolean'
                description: 'True to give In Flight instead of the list: every open item a run is at work on now, with since, when that work began, and usualMinutes, how long such work has taken before.'
              }
              burndown: {
                type: 'integer'
                description: 'How many days of Burndown to give instead of the list, at most 90: for each day and owner, the items opened, the items completed, the items closed, which is completed or dropped, and the items open at the day\'s end.'
              }
              timeZone: {
                type: 'string'
                description: 'The person\'s IANA time zone, such as America/Chicago, so a Burndown day ends at their midnight; UTC when left out.'
              }
              asOf: {
                type: 'string'
                description: 'A moment written as ISO 8601, such as 2026-12-21T15:00:00Z, to give the list as it stood then: each item\'s latest row saved by that moment; now when left out.'
              }
            }
          }
          SetQueueItemRequest: {
            type: 'object'
            properties: {
              itemId: {
                type: 'string'
                description: 'The item to change; left out, a new item is added and its id returned.'
              }
              title: {
                type: 'string'
                description: 'A category, a colon and at most four words in Proper Case, such as Security: Your Press Only; what it does for the person is the description\'s first line. The categories: Error, Cost, Security, DevOps, Documentation, Interface, Server, Testing, Hardware, Governance, Developer, Veracity, Memory, Deploy, Queue, Personal, Money, Health, GitHub. Needed for a new item; the owner\'s own list is worded as he likes.'
              }
              description: {
                type: 'string'
                description: 'Its first line says in one plain sentence what the person gains, and is shown beneath the title; then what it means, in the owner\'s words where they were given. A question of subject approvals whose shown words say "pull request N goes live" goes live with no press when, under "For the workers:", a line quotes what the owner said that asked for it: Asked for: "his exact words", copied from a turn of theirs, or it waits for a press.'
              }
              comment: {
                type: 'string'
                description: 'Something said with this change, kept on its row in the item\'s history: why it is approved, or the whole comment written again. It replaces the comment there; to add a note, use addComment. An approval opens "Approved by the owner:" with their words in quotation marks and the date, then Question: with what they were asked in quotation marks, or none when they asked for it, then Turn: with the id or the time of the turn that holds both; one that lacks a piece still counts, and the answer says which.'
              }
              addComment: {
                type: 'string'
                description: 'A note added beneath the item\'s comment as it stands at the moment of saving, so nothing another run wrote is lost and nothing already there need be sent; never an approval, which is sent as comment, though a piece it lacks is added so, as Question:, Turn: or His words:.'
              }
              readAt: {
                type: 'string'
                description: 'The savedAt of the item as it was read, sent with comment: if the item was saved again since, nothing is saved and the answer gives the item as it now stands. Sent too with a new progress or owner for an item somebody else is at work on, which is saved only when readAt is that work\'s own savedAt.'
              }
              owner: {
                type: 'string'
                description: 'Whose move it is: Eve, one of her developers, testers or managers by name, such as Developer 1 or Cost Manager, or the person asking, named as Owner or by their sign-in id; Eve for a new item when left out. Change it to pass an item into another\'s queue. A developer or tester need not send it: a note opening with its name, saved with a progress that says it is at work, takes the item, and a progress that says it is not gives it back to Eve.'
              }
              subject: {
                type: 'string'
                description: 'What it is about, lowercase words joined by hyphens, such as web-interface, two words as a guide; needed for a new item.'
              }
              priority: {
                type: 'number'
                description: 'Its position, lowest first; a new item goes last when left out.'
              }
              due: {
                type: 'string'
                description: 'The day it is due, written yyyy-MM-dd, such as 2026-12-18; empty to clear it. A recurring item is taken up once this day comes, and one with no day is a job something else runs.'
              }
              position: {
                type: 'number'
                description: 'Where the owner has placed it on the Queue page by dragging, lowest first; never changes priority, the order eve builds in.'
              }
              status: {
                type: 'string'
                enum: [
                  'Open'
                  'Waiting'
                  'Blocked'
                  'Done'
                  'Dropped'
                ]
                description: 'Open for a new item when left out. Waiting when the work is done and only proof or someone\'s look is left, so it no longer counts as next, with waitingOn saying for what; Open again when there is work to do. Done on a recurring item with a day due finishes that round alone: it stays Open and its due moves on by itself; Dropped ends it.'
              }
              progress: {
                type: 'string'
                description: 'Where the item stands now, in a few words with its pull request where there is one, such as Building #420 or Waiting on your test #414; empty to clear it.'
              }
              waitingOn: {
                type: 'string'
                description: 'Why it waits and on whom, or what would prove finished work, when its status is Waiting; when Blocked, the one thing only the owner can do.'
              }
              recurrence: {
                type: 'string'
                description: 'When it comes back, such as nightly after 2 AM Central, weekly on Sunday or monthly, for a recurring item; an hour it names is the earliest it is taken up on the day it is due.'
              }
              parentId: {
                type: 'string'
                description: 'The item this one sits inside, for items nested to any depth.'
              }
              waitsOn: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The ids of the items this one cannot start before, across any branch; replaces the list it had.'
              }
              // Text and not a list of objects, which a chat leaves out of what it offers the model.
              items: {
                type: 'string'
                description: 'Many at once, up to 500, as a JSON list of objects with the fields above: all changes, each naming its itemId once, or all new, none with an itemId; an item may give itself a key and name another\'s key as parentKey, so a nested list keeps its shape. Nothing is saved unless all can be.'
              }
            }
          }
          EnterQueueAsksRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'Words the turn to read holds, to pick the newest such turn; the newest turn when left out.'
              }
            }
          }
          TriageErrorsRequest: {
            type: 'object'
            properties: {}
          }
        }
      }
    }
  }
}
