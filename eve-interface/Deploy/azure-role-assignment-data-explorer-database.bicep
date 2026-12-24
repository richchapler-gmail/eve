// One role on one Data Explorer database, under the name the deploy composes, for a test copy that shares the cluster and may write only its own database.
// decision-each-test-copy-signs-in-as-itself
metadata description = 'A role assignment scoped to one database on a Data Explorer cluster; the Role Assignment rows deploy it only for a role the principal does not hold.'

param targetName string
param childName string
param assignmentName string
param roleDefinitionId string
param principalId string
param principalType string

resource cluster 'Microsoft.Kusto/clusters@2023-08-15' existing = {
  name: targetName
}

resource target 'Microsoft.Kusto/clusters/databases@2023-08-15' existing = {
  parent: cluster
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
