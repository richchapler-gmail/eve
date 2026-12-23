// The device API's operation complete_hearth_work, private, run by Hearth's service alone.
param serviceName string
param namePrefix string

var deviceApiName = '${namePrefix}-device'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}/complete_hearth_work'
  properties: {
    displayName: 'complete_hearth_work'
    description: 'Hearth\'s answer to one request, kept for the asker.'
    method: 'POST'
    urlTemplate: '/complete_hearth_work/invoke'
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output holds what the function returned.'
      }
    ]
  }
}
