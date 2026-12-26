// The key that signs each night's backup list: it never leaves the vault, and only signs and verifies. A key already there is left as it is.
metadata description = 'One RSA signing key, not exportable, in a Key Vault that already stands.'

param vaultName string
param keyName string

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: vaultName
}

resource key 'Microsoft.KeyVault/vaults/keys@2023-07-01' = {
  parent: vault
  name: keyName
  properties: {
    kty: 'RSA'
    keySize: 3072
    keyOps: [
      'sign'
      'verify'
    ]
    attributes: {
      enabled: true
      exportable: false
    }
  }
}
