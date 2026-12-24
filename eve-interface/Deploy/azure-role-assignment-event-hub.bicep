// One role on one Event Hub, under the name the deploy composes, for an instance that shares another's namespace and may reach only its own hubs in it.
// decision-the-test-copys-app-reaches-only-its-own-part-of-what-it-shares
metadata description = 'A role assignment scoped to one hub in an Event Hubs namespace; the Role Assignment rows deploy it only for a role the principal does not hold.'

param targetName string
param childName string
param assignmentName string
param roleDefinitionId string
param principalId string
param principalType string

resource namespace 'Microsoft.EventHub/namespaces@2024-01-01' existing = {
  name: targetName
}

resource target 'Microsoft.EventHub/namespaces/eventhubs@2024-01-01' existing = {
  parent: namespace
  name: childName
}

resource assignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: target
  name: assignmentName
  properties: {
    roleDefinitionId: roleDefinitionId
    principalId: principalId
    principalType: principalType
  }
}
