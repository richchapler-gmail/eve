// The device API's operation list_backup_files, private, run by Hearth's service alone.
param serviceName string
param namePrefix string

var deviceApiName = '${namePrefix}-device'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}/list_backup_files'
  properties: {
    displayName: 'list_backup_files'
    description: 'The night\'s signed list of backup files.'
    method: 'POST'
    urlTemplate: '/list_backup_files/invoke'
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output holds what the function returned.'
      }
    ]
  }
}
