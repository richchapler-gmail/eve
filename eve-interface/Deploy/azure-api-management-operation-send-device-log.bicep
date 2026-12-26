// The device API's operation send_device_log, private, run by Hearth's service alone.
param serviceName string
param namePrefix string

var deviceApiName = '${namePrefix}-device'

resource operation 'Microsoft.ApiManagement/service/apis/operations@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}/send_device_log'
  properties: {
    displayName: 'send_device_log'
    description: 'The lines Hearth has to say, for Logs.'
    method: 'POST'
    urlTemplate: '/send_device_log/invoke'
    responses: [
      {
        statusCode: 200
        description: 'The invoke envelope; output holds what the function returned.'
      }
    ]
  }
}
