// The API Eve Device in the gateway: the door Hearth's service calls out through to take work and send answers; its policy and operations are files of their own.
param serviceName string
param namePrefix string
@description('the name shown for this API; an instance sharing another\'s gateway puts its prefix first, since API Management refuses two APIs of one display name')
param displayName string = 'Eve Device'
param functionAppHost string

var deviceApiName = '${namePrefix}-device'

resource api 'Microsoft.ApiManagement/service/apis@2024-05-01' = {
  name: '${serviceName}/${deviceApiName}'
  properties: {
    displayName: displayName
    description: 'Hearth\'s service taking eve\'s requests and sending its answers, admitted only with a token signed by the key in Hearth\'s TPM.'
    path: '${namePrefix}-device'
    protocols: [
      'https'
    ]
    serviceUrl: 'https://${functionAppHost}/api/functions'
    subscriptionRequired: false
  }
}
