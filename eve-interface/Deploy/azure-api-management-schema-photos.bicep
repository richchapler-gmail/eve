// A request schema on Eve Functions, photos, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var photosSchemaName = 'photosRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${photosSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          AddPhotoRequest: {
            type: 'object'
            required: [
              'fingerprint'
            ]
            properties: {
              content: {
                type: 'string'
                description: 'This piece of the JPEG in Base64, the whole picture when it is one piece; left out when keptAt is given.'
              }
              keptAt: {
                type: 'string'
                maxLength: 260
                description: 'For a picture that stays on Hearth, the home computer: its path within Hearth\'s Storage share, such as Photos/beach-day.jpg, with no content.'
              }
              fingerprint: {
                type: 'string'
                description: 'The SHA-256 of the whole picture, in hexadecimal; the picture is refused when the pieces do not make it.'
              }
              piece: {
                type: 'integer'
                minimum: 1
                description: 'Which piece this is, from 1; 1 when left out.'
              }
              pieces: {
                type: 'integer'
                minimum: 1
                description: 'How many pieces the picture is sent in, sent in order; 1 when left out.'
              }
              description: {
                type: 'string'
                description: 'What is going on in it, in the person\'s words; needed with the last piece, as the rest of the words are given.'
              }
              people: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The full name of each person in it.'
              }
              pets: {
                type: 'array'
                items: {
                  type: 'string'
                }
                description: 'The name of each pet in it.'
              }
              place: {
                type: 'string'
                description: 'Where it was taken.'
              }
              taken: {
                type: 'string'
                description: 'When it was taken, only as exact as is known, such as 2026, 2026-12, 2026-12-20 or 2026-12-20T14:30; the camera\'s own date when left out.'
              }
              takenSureness: {
                type: 'string'
                enum: [
                  'Exact'
                  'About'
                ]
                description: 'How sure that date is; About when left out with a date given.'
              }
              name: {
                type: 'string'
                description: 'The photo\'s name, who then where or what; made from the people, pets and place when left out.'
              }
            }
          }
          FindPhotosRequest: {
            type: 'object'
            properties: {
              search: {
                type: 'string'
                description: 'What to find, in plain words, such as who is in it and what they are doing; the newest photos when left out.'
              }
              count: {
                type: 'integer'
                minimum: 1
                maximum: 100
                description: 'How many; 20 when left out.'
              }
            }
          }
          GetPhotoRequest: {
            type: 'object'
            required: [
              'photoId'
            ]
            properties: {
              photoId: {
                type: 'string'
                description: 'The photo, by its photoId as find_photos gives it.'
              }
              piece: {
                type: 'integer'
                minimum: 1
                description: 'Which piece of the picture, from 1; 1 when left out.'
              }
            }
          }
          SetPortraitRequest: {
            type: 'object'
            required: [
              'node'
            ]
            properties: {
              node: {
                type: 'string'
                description: 'The node, by its word on the graph; user is the person themselves.'
              }
              content: {
                type: 'string'
                description: 'The picture, a square JPEG of at most 64 KB in Base64; left out, the node shows its icon again.'
              }
            }
          }
        }
      }
    }
  }
}
