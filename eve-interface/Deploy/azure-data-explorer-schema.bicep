// A database script the cluster runs in order; ARM runs it again only when forceUpdateTag, the script's hash, changes.
metadata description = 'Eve\'s database schema as one script; every command in it is create-merge, create-or-alter or a guarded seed, so running it twice changes nothing.'

param clusterName string
param databaseName string
param scriptName string
// Secure, as the property expects, which also keeps the whole schema out of the deployment's history.
@secure()
param scriptContent string
param forceUpdateTag string

resource script 'Microsoft.Kusto/clusters/databases/scripts@2023-08-15' = {
  name: '${clusterName}/${databaseName}/${scriptName}'
  properties: {
    scriptContent: scriptContent
    forceUpdateTag: forceUpdateTag
    continueOnErrors: false
  }
}
