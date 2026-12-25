// What emails the owner each job's report: the mail service, its sender domain and the endpoint eve calls, in one file since the endpoint
// must name a domain that stands. Reached by identity only, and nobody's opens or clicks are followed.
metadata description = 'Azure Communication Services Email with a sender domain Microsoft provides; who may send through it is granted by the Role Assignment Call Handler Email row.'

param communicationServiceName string
param emailServiceName string
param dataLocation string

resource emailService 'Microsoft.Communication/emailServices@2025-05-01' = {
  name: emailServiceName
  location: 'global'
  properties: {
    dataLocation: dataLocation
  }
}

resource senderDomain 'Microsoft.Communication/emailServices/domains@2025-05-01' = {
  parent: emailService
  name: 'AzureManagedDomain'
  location: 'global'
  properties: {
    domainManagement: 'AzureManaged'
    userEngagementTracking: 'Disabled'
  }
}

resource communicationService 'Microsoft.Communication/communicationServices@2025-05-01' = {
  name: communicationServiceName
  location: 'global'
  properties: {
    dataLocation: dataLocation
    disableLocalAuth: true
    linkedDomains: [
      senderDomain.id
    ]
  }
}
