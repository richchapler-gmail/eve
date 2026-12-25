// A custom role a test copy's identity holds, named and listed by DeployTestCopyRole, since no built-in one stops where it must.
// decision-each-test-copy-signs-in-as-itself
metadata description = 'A custom role that may be given on this resource group alone.'

param roleId string
param roleName string
param roleDescription string
param actions array

resource role 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: roleId
  properties: {
    roleName: roleName
    description: roleDescription
    type: 'CustomRole'
    permissions: [
      {
        actions: actions
        notActions: []
      }
    ]
    assignableScopes: [
      resourceGroup().id
    ]
  }
}
