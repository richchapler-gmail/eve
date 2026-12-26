// A custom role, named and listed by DeployCustomRole, since no built-in one stops where it must.
// decision-each-test-copy-signs-in-as-itself
metadata description = 'A custom role that may be given on this resource group alone.'

param roleId string
param roleName string
param roleDescription string
param actions array
param dataActions array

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
        dataActions: dataActions
        notDataActions: []
      }
    ]
    assignableScopes: [
      resourceGroup().id
    ]
  }
}
