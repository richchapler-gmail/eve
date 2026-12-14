// The resource group an instance lives in, made at the subscription, since a group cannot be made from inside itself.
metadata description = 'The resource group alone; only a person deploys it, since no identity here holds a role at the subscription.'

targetScope = 'subscription'

param resourceGroupName string
param location string

resource group 'Microsoft.Resources/resourceGroups@2021-04-01' = {
  name: resourceGroupName
  location: location
}
