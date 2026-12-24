// What a test copy's identity may do in the live eve's own group: keep the record of a deployment there, which writes nothing by itself, and start
// the shared cluster. Every resource such a deployment names is still checked against the identity's other roles.
// decision-each-test-copy-signs-in-as-itself
metadata description = 'A custom role that may be given on this resource group alone.'

param roleId string
param roleName string
param actions array

resource role 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: roleId
  properties: {
    roleName: roleName
    description: 'Lets a test copy of eve record its deployments under the parents it shares, and start their cluster.'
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
