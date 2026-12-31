// A request schema on Eve Functions, hearth, which Eve Remote's operations read their body by.
param serviceName string
param namePrefix string

var hearthSchemaName = 'hearthRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${hearthSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          GetHearthStatusRequest: {
            type: 'object'
            properties: {}
          }
          StopHearthRequest: {
            type: 'object'
            properties: {}
          }
          StartHearthRequest: {
            type: 'object'
            properties: {}
          }
          ListMemoryFilesRequest: {
            type: 'object'
            properties: {}
          }
          ReadMemoryFileRequest: {
            type: 'object'
            required: ['name']
            properties: {
              name: {
                type: 'string'
                description: 'The memory file, such as pets.md.'
              }
              part: {
                type: 'integer'
                description: 'Which part, from 1; the first when left out. The answer says how many there are.'
              }
              version: {
                type: 'string'
                description: 'An earlier version, by the name list_memory_files gives it; the file as it stands when left out.'
              }
            }
          }
          RunHearthJobRequest: {
            type: 'object'
            required: ['job']
            properties: {
              job: {
                type: 'string'
                enum: ['list_folder', 'read_disk_room', 'read_sync_apps', 'read_event_errors']
                description: 'The job, by name.'
              }
              folder: {
                type: 'string'
                description: 'For list_folder: a folder under Backup, Code or Eve, such as Eve/Memory; the names in the top folder when left out.'
              }
              log: {
                type: 'string'
                enum: ['System', 'Application']
                description: 'For read_event_errors: which Windows log; System when left out.'
              }
              count: {
                type: 'integer'
                description: 'For read_event_errors: how many, newest first, from 1 to 50; 10 when left out.'
              }
            }
          }
          ListHearthPhotosRequest: {
            type: 'object'
            properties: {
              page: {
                type: 'integer'
                description: 'Which page of eight, from 1; the first when left out.'
              }
            }
          }
          GetHearthPhotoRequest: {
            type: 'object'
            required: ['name']
            properties: {
              name: {
                type: 'string'
                description: 'The picture, by the name list_hearth_photos gives it.'
              }
            }
          }
          WriteMemoryFileRequest: {
            type: 'object'
            required: ['name', 'text', 'sha256']
            properties: {
              name: {
                type: 'string'
                description: 'The memory file, such as pets.md: lowercase letters and hyphens, then .md.'
              }
              text: {
                type: 'string'
                description: 'This part of the file, at most 60,000 characters, exactly as it is to be kept.'
              }
              part: {
                type: 'integer'
                description: 'Which part this is, from 1; 1 when left out.'
              }
              parts: {
                type: 'integer'
                description: 'How many parts the file is sent in; 1 when left out.'
              }
              sha256: {
                type: 'string'
                description: 'The whole file\'s SHA-256 over its UTF-8 bytes, 64 lowercase hexadecimal digits, the same on every part. Nothing is saved unless the parts together are it.'
              }
              replaces: {
                type: 'string'
                description: 'The sha256 of the file you read and changed, as read_memory_file gave it; left out only for a file Hearth does not hold yet. Another\'s change since is refused, never lost.'
              }
            }
          }
        }
      }
    }
  }
}
