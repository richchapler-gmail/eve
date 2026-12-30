// The device API's operation read_backup_file, private, run by Hearth's service alone.
param serviceName string
param namePrefix string

var deviceApiName = '${namePrefix}-device'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}/read_backup_file'
  properties: {
    displayName: 'read_backup_file'
    description: 'One locked piece of one file on the signed list.'
    method: 'POST'
    urlTemplate: '/read_backup_file/invoke'
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output holds what the function returned.'
      }
    ]
  }
}
