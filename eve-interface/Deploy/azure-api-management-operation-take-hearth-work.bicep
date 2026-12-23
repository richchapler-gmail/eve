// The device API's operation take_hearth_work, private, run by Hearth's service alone.
param serviceName string
param namePrefix string

var deviceApiName = '${namePrefix}-device'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}/take_hearth_work'
  properties: {
    displayName: 'take_hearth_work'
    description: 'The oldest request eve has for Hearth, or none.'
    method: 'POST'
    urlTemplate: '/take_hearth_work/invoke'
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output holds what the function returned.'
      }
    ]
  }
}
