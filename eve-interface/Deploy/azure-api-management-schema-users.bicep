// A request schema on Eve Functions, users, which the operations that name it read their body by.
param serviceName string
param namePrefix string

var usersSchemaName = 'usersRequest'
var restApiName = '${namePrefix}-functions'

resource schema 'Microsoft.ApiManagement/service/apis/schemas@2024-05-01' = {
  name: '${serviceName}/${restApiName}/${usersSchemaName}'
  properties: {
    contentType: 'application/vnd.oai.openapi.components+json'
    document: {
      components: {
        schemas: {
          ListUsersRequest: {
            type: 'object'
            properties: {}
          }
          AddUserRequest: {
            type: 'object'
            required: [
              'name'
            ]
            properties: {
              name: {
                type: 'string'
                description: 'The account\'s name before the @, such as alex-phone: lowercase letters, digits, dots, hyphens or underscores.'
              }
              displayName: {
                type: 'string'
                description: 'The name shown for the person; the account\'s name when left out.'
              }
            }
          }
        }
      }
    }
  }
}
