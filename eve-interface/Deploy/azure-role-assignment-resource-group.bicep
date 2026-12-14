// One role on the resource group the deployment runs in, under the name the deploy composes, so a run that finds the role held never writes a second assignment.
metadata description = 'A role assignment scoped to its resource group; the Role Assignment rows deploy it only for a role the principal does not hold.'

param assignmentName string
param roleDefinitionId string
param principalId string
param principalType string

resource assignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: assignmentName
  properties: {
    roleDefinitionId: roleDefinitionId
    principalId: principalId
    principalType: principalType
  }
}
