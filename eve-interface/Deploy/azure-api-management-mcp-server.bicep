// Eve MCP in the gateway, composed of one file per API, policy, schema, tool and operation, each a module deployed once what it needs exists.
// decision-infrastructure-is-bicep-one-file-per-resource
metadata description = 'Eve\'s MCP server in API Management: the function app\'s functions as REST operations, called as the gateway\'s own identity with the channel and the signed-in person named, an MCP server that offers each operation as a tool of the same name and admits only a person signed in with Entra, and the protected resource metadata that tells Claude where to sign in. Writes under one API run one after another, because API Management refuses a write to an API another write has just changed (PreconditionFailed, Resource was modified since last retrieval).'

param serviceName string
param namePrefix string
param functionAppHost string

@description('true when the MCP server already exists, so its own resource is not written again and its tools stay standing while the rest is')
param mcpServerExists string = 'false'

@description('true for an instance sharing another\'s gateway: its REST API and its two well-known APIs take paths of their own, and their display names lead with its prefix, since two APIs cannot share either')
param sharesGateway string

var shared = sharesGateway == 'true'

@description('Leads each tool\'s name on a shared gateway, empty for an instance with a gateway of its own; platform-api-management-refuses-two-mcp-tools-of-one-name')
param toolNamePrefix string
param restApiPolicy string
param mcpServerPolicy string
param protectedResourcePolicy string
param oauthMetadataPolicy string
param oauthRegisterPolicy string
param oauthAuthorizePolicy string
param oauthCallbackPolicy string
param oauthTokenPolicy string
param devicePolicy string

module apiRest 'azure-api-management-api-rest.bicep' = {
  name: '${namePrefix}-mcp-api-rest'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} Eve Functions' : 'Eve Functions'
    functionAppHost: functionAppHost
    apiPath: shared ? '${namePrefix}-functions' : 'functions'
  }
}

module policyRest 'azure-api-management-policy-rest.bicep' = {
  name: '${namePrefix}-mcp-policy-rest'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    restApiPolicy: restApiPolicy
  }
  dependsOn: [
    apiRest
  ]
}

module apiMcpServer 'azure-api-management-api-mcp-server.bicep' = {
  name: '${namePrefix}-mcp-api-mcp-server'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} eve' : 'eve'
    exists: mcpServerExists == 'true'
  }
}

module schemaTranscribe 'azure-api-management-schema-transcribe.bicep' = {
  name: '${namePrefix}-mcp-schema-transcribe'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    apiRest
    policyRest
  ]
}

module toolSendEvent 'azure-api-management-tool-send-event.bicep' = {
  name: '${namePrefix}-mcp-tool-send-event'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaTranscribe
    apiMcpServer
  ]
}

module schemaEnrich 'azure-api-management-schema-enrich.bicep' = {
  name: '${namePrefix}-mcp-schema-enrich'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSendEvent
  ]
}

module toolEnrichPrompt 'azure-api-management-tool-enrich-prompt.bicep' = {
  name: '${namePrefix}-mcp-tool-enrich-prompt'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEnrich
    toolSendEvent
  ]
}

module schemaReadLogs 'azure-api-management-schema-read-logs.bicep' = {
  name: '${namePrefix}-mcp-schema-read-logs'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolEnrichPrompt
  ]
}

module toolReadLogs 'azure-api-management-tool-read-logs.bicep' = {
  name: '${namePrefix}-mcp-tool-read-logs'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaReadLogs
    toolEnrichPrompt
  ]
}

module toolSendLog 'azure-api-management-tool-send-log.bicep' = {
  name: '${namePrefix}-mcp-tool-send-log'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaReadLogs
    toolReadLogs
  ]
}

module schemaGetCitation 'azure-api-management-schema-get-citation.bicep' = {
  name: '${namePrefix}-mcp-schema-get-citation'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSendLog
  ]
}

module toolGetCitation 'azure-api-management-tool-get-citation.bicep' = {
  name: '${namePrefix}-mcp-tool-get-citation'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaGetCitation
    toolReadLogs
  ]
}

module schemaLexicon 'azure-api-management-schema-lexicon.bicep' = {
  name: '${namePrefix}-mcp-schema-lexicon'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolGetCitation
  ]
}

module toolDownloadLexicon 'azure-api-management-tool-download-lexicon.bicep' = {
  name: '${namePrefix}-mcp-tool-download-lexicon'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaLexicon
    toolGetCitation
  ]
}

module toolStageLexicon 'azure-api-management-tool-stage-lexicon.bicep' = {
  name: '${namePrefix}-mcp-tool-stage-lexicon'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaLexicon
    toolDownloadLexicon
  ]
}

module toolImportLexicon 'azure-api-management-tool-import-lexicon.bicep' = {
  name: '${namePrefix}-mcp-tool-import-lexicon'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaLexicon
    toolStageLexicon
  ]
}

module schemaEvaluation 'azure-api-management-schema-evaluation.bicep' = {
  name: '${namePrefix}-mcp-schema-evaluation'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolImportLexicon
  ]
}

module toolListEvaluations 'azure-api-management-tool-list-evaluations.bicep' = {
  name: '${namePrefix}-mcp-tool-list-evaluations'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolImportLexicon
  ]
}

module toolCreateEvaluation 'azure-api-management-tool-create-evaluation.bicep' = {
  name: '${namePrefix}-mcp-tool-create-evaluation'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolListEvaluations
  ]
}

module toolRunEvaluation 'azure-api-management-tool-run-evaluation.bicep' = {
  name: '${namePrefix}-mcp-tool-run-evaluation'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolCreateEvaluation
  ]
}

module toolReadRun 'azure-api-management-tool-read-run.bicep' = {
  name: '${namePrefix}-mcp-tool-read-run'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolRunEvaluation
  ]
}

module toolGetRunDetail 'azure-api-management-tool-get-run-detail.bicep' = {
  name: '${namePrefix}-mcp-tool-get-run-detail'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolReadRun
  ]
}

module toolSetThumb 'azure-api-management-tool-set-thumb.bicep' = {
  name: '${namePrefix}-mcp-tool-set-thumb'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolGetRunDetail
  ]
}

module toolListThumbs 'azure-api-management-tool-list-thumbs.bicep' = {
  name: '${namePrefix}-mcp-tool-list-thumbs'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaEvaluation
    toolSetThumb
  ]
}

module schemaBenchmark 'azure-api-management-schema-benchmark.bicep' = {
  name: '${namePrefix}-mcp-schema-benchmark'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolListThumbs
  ]
}

module toolDownloadBenchmark 'azure-api-management-tool-download-benchmark.bicep' = {
  name: '${namePrefix}-mcp-tool-download-benchmark'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaBenchmark
    toolReadRun
  ]
}

module toolImportBenchmark 'azure-api-management-tool-import-benchmark.bicep' = {
  name: '${namePrefix}-mcp-tool-import-benchmark'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaBenchmark
    toolDownloadBenchmark
  ]
}

module toolStageBenchmark 'azure-api-management-tool-stage-benchmark.bicep' = {
  name: '${namePrefix}-mcp-tool-stage-benchmark'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaBenchmark
    toolImportBenchmark
  ]
}

module schemaCost 'azure-api-management-schema-cost.bicep' = {
  name: '${namePrefix}-mcp-schema-cost'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolStageBenchmark
  ]
}

module toolGetCost 'azure-api-management-tool-get-cost.bicep' = {
  name: '${namePrefix}-mcp-tool-get-cost'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaCost
    toolStageBenchmark
  ]
}

module schemaPrices 'azure-api-management-schema-prices.bicep' = {
  name: '${namePrefix}-mcp-schema-prices'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolGetCost
  ]
}

module toolGetPrices 'azure-api-management-tool-get-prices.bicep' = {
  name: '${namePrefix}-mcp-tool-get-prices'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaPrices
    toolGetCost
  ]
}

module toolSetPrices 'azure-api-management-tool-set-prices.bicep' = {
  name: '${namePrefix}-mcp-tool-set-prices'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaPrices
    toolGetPrices
  ]
}

module schemaQueue 'azure-api-management-schema-queue.bicep' = {
  name: '${namePrefix}-mcp-schema-queue'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSetPrices
  ]
}

module toolGetQueueItems 'azure-api-management-tool-get-queue-items.bicep' = {
  name: '${namePrefix}-mcp-tool-get-queue-items'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaQueue
    toolSetPrices
  ]
}

module toolSetQueueItem 'azure-api-management-tool-set-queue-item.bicep' = {
  name: '${namePrefix}-mcp-tool-set-queue-item'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaQueue
    toolGetQueueItems
  ]
}

module toolEnterQueueAsks 'azure-api-management-tool-enter-queue-asks.bicep' = {
  name: '${namePrefix}-mcp-tool-enter-queue-asks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaQueue
    toolSetQueueItem
  ]
}

module toolTriageErrors 'azure-api-management-tool-triage-errors.bicep' = {
  name: '${namePrefix}-mcp-tool-triage-errors'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaQueue
    toolEnterQueueAsks
  ]
}

module schemaUsers 'azure-api-management-schema-users.bicep' = {
  name: '${namePrefix}-mcp-schema-users'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolTriageErrors
  ]
}

module toolAddUser 'azure-api-management-tool-add-user.bicep' = {
  name: '${namePrefix}-mcp-tool-add-user'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaUsers
  ]
}

module toolListUsers 'azure-api-management-tool-list-users.bicep' = {
  name: '${namePrefix}-mcp-tool-list-users'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolAddUser
  ]
}

module schemaJournal 'azure-api-management-schema-journal.bicep' = {
  name: '${namePrefix}-mcp-schema-journal'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolListUsers
  ]
}

module toolReadJournal 'azure-api-management-tool-read-journal.bicep' = {
  name: '${namePrefix}-mcp-tool-read-journal'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaJournal
    toolEnterQueueAsks
  ]
}

module toolWriteJournalEntry 'azure-api-management-tool-write-journal-entry.bicep' = {
  name: '${namePrefix}-mcp-tool-write-journal-entry'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaJournal
    toolReadJournal
  ]
}

module schemaMetadata 'azure-api-management-schema-metadata.bicep' = {
  name: '${namePrefix}-mcp-schema-metadata'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolWriteJournalEntry
  ]
}

module toolGetExcludedWords 'azure-api-management-tool-get-excluded-words.bicep' = {
  name: '${namePrefix}-mcp-tool-get-excluded-words'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolWriteJournalEntry
  ]
}

module toolSetExcludedWords 'azure-api-management-tool-set-excluded-words.bicep' = {
  name: '${namePrefix}-mcp-tool-set-excluded-words'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolGetExcludedWords
  ]
}

module toolGetWords 'azure-api-management-tool-get-words.bicep' = {
  name: '${namePrefix}-mcp-tool-get-words'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolSetExcludedWords
  ]
}

module toolListLocations 'azure-api-management-tool-list-locations.bicep' = {
  name: '${namePrefix}-mcp-tool-list-locations'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolGetWords
  ]
}

module toolListNames 'azure-api-management-tool-list-names.bicep' = {
  name: '${namePrefix}-mcp-tool-list-names'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolListLocations
  ]
}

module toolGetDictionaryWords 'azure-api-management-tool-get-dictionary-words.bicep' = {
  name: '${namePrefix}-mcp-tool-get-dictionary-words'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolListNames
  ]
}

module toolSetDictionaryWords 'azure-api-management-tool-set-dictionary-words.bicep' = {
  name: '${namePrefix}-mcp-tool-set-dictionary-words'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaMetadata
    toolGetDictionaryWords
  ]
}

module schemaConfigure 'azure-api-management-schema-configure.bicep' = {
  name: '${namePrefix}-mcp-schema-configure'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSetDictionaryWords
  ]
}

module toolGetInstructions 'azure-api-management-tool-get-instructions.bicep' = {
  name: '${namePrefix}-mcp-tool-get-instructions'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolListLocations
  ]
}

module toolSetInstruction 'azure-api-management-tool-set-instruction.bicep' = {
  name: '${namePrefix}-mcp-tool-set-instruction'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolGetInstructions
  ]
}

module toolGetEnrichSettings 'azure-api-management-tool-get-enrich-settings.bicep' = {
  name: '${namePrefix}-mcp-tool-get-enrich-settings'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolSetInstruction
  ]
}

module toolSetEnrichSettings 'azure-api-management-tool-set-enrich-settings.bicep' = {
  name: '${namePrefix}-mcp-tool-set-enrich-settings'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolGetEnrichSettings
  ]
}

module toolGetAssistantName 'azure-api-management-tool-get-assistant-name.bicep' = {
  name: '${namePrefix}-mcp-tool-get-assistant-name'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolSetEnrichSettings
  ]
}

module toolSetAssistantName 'azure-api-management-tool-set-assistant-name.bicep' = {
  name: '${namePrefix}-mcp-tool-set-assistant-name'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolGetAssistantName
  ]
}

module toolPurgeData 'azure-api-management-tool-purge-data.bicep' = {
  name: '${namePrefix}-mcp-tool-purge-data'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolSetAssistantName
  ]
}

module schemaHearth 'azure-api-management-schema-hearth.bicep' = {
  name: '${namePrefix}-mcp-schema-hearth'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolPurgeData
  ]
}

module toolGetHearthStatus 'azure-api-management-tool-get-hearth-status.bicep' = {
  name: '${namePrefix}-mcp-tool-get-hearth-status'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaHearth
  ]
}

module schemaBenchmarks 'azure-api-management-schema-benchmarks.bicep' = {
  name: '${namePrefix}-mcp-schema-benchmarks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSetEnrichSettings
  ]
}

module toolListBenchmarks 'azure-api-management-tool-list-benchmarks.bicep' = {
  name: '${namePrefix}-mcp-tool-list-benchmarks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaBenchmarks
    toolSetEnrichSettings
  ]
}

module toolGetQuestions 'azure-api-management-tool-get-questions.bicep' = {
  name: '${namePrefix}-mcp-tool-get-questions'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaBenchmarks
    toolListBenchmarks
  ]
}

module toolGetQuestionSets 'azure-api-management-tool-get-question-sets.bicep' = {
  name: '${namePrefix}-mcp-tool-get-question-sets'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaBenchmarks
    toolGetQuestions
  ]
}

module schemaOperational 'azure-api-management-schema-operational.bicep' = {
  name: '${namePrefix}-mcp-schema-operational'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolGetQuestionSets
  ]
}

module toolGetTranscripts 'azure-api-management-tool-get-transcripts.bicep' = {
  name: '${namePrefix}-mcp-tool-get-transcripts'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetQuestionSets
  ]
}

module toolGetChunks 'azure-api-management-tool-get-chunks.bicep' = {
  name: '${namePrefix}-mcp-tool-get-chunks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetTranscripts
  ]
}

module toolGetCache 'azure-api-management-tool-get-cache.bicep' = {
  name: '${namePrefix}-mcp-tool-get-cache'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetChunks
  ]
}

module toolGetGraph 'azure-api-management-tool-get-graph.bicep' = {
  name: '${namePrefix}-mcp-tool-get-graph'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetCache
  ]
}

module toolGetTranscriptTurn 'azure-api-management-tool-get-transcript-turn.bicep' = {
  name: '${namePrefix}-mcp-tool-get-transcript-turn'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetGraph
  ]
}

module toolGetTurnAverages 'azure-api-management-tool-get-turn-averages.bicep' = {
  name: '${namePrefix}-mcp-tool-get-turn-averages'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetTranscriptTurn
  ]
}

module toolGetGraphDrawing 'azure-api-management-tool-get-graph-drawing.bicep' = {
  name: '${namePrefix}-mcp-tool-get-graph-drawing'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetTurnAverages
  ]
}

module toolGetGraphSelection 'azure-api-management-tool-get-graph-selection.bicep' = {
  name: '${namePrefix}-mcp-tool-get-graph-selection'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetGraphDrawing
  ]
}

module toolGetLogs 'azure-api-management-tool-get-logs.bicep' = {
  name: '${namePrefix}-mcp-tool-get-logs'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetGraphSelection
  ]
}

module toolGetNightly 'azure-api-management-tool-get-nightly.bicep' = {
  name: '${namePrefix}-mcp-tool-get-nightly'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetLogs
  ]
}

module toolDistillChunks 'azure-api-management-tool-distill-chunks.bicep' = {
  name: '${namePrefix}-mcp-tool-distill-chunks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetNightly
  ]
}

module toolRechunkChunks 'azure-api-management-tool-rechunk-chunks.bicep' = {
  name: '${namePrefix}-mcp-tool-rechunk-chunks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolDistillChunks
  ]
}

module toolCompareChunkingModels 'azure-api-management-tool-compare-chunking-models.bicep' = {
  name: '${namePrefix}-mcp-tool-compare-chunking-models'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolRechunkChunks
  ]
}

module toolJudgeNodes 'azure-api-management-tool-judge-nodes.bicep' = {
  name: '${namePrefix}-mcp-tool-judge-nodes'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolCompareChunkingModels
  ]
}

module toolMarkJokes 'azure-api-management-tool-mark-jokes.bicep' = {
  name: '${namePrefix}-mcp-tool-mark-jokes'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolJudgeNodes
  ]
}

module toolMakeSilverChunks 'azure-api-management-tool-make-silver-chunks.bicep' = {
  name: '${namePrefix}-mcp-tool-make-silver-chunks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolMarkJokes
  ]
}

module toolMakeGoldChunks 'azure-api-management-tool-make-gold-chunks.bicep' = {
  name: '${namePrefix}-mcp-tool-make-gold-chunks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolMakeSilverChunks
  ]
}

module toolTryRecall 'azure-api-management-tool-try-recall.bicep' = {
  name: '${namePrefix}-mcp-tool-try-recall'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolMakeGoldChunks
  ]
}

module toolMakeSilverNodes 'azure-api-management-tool-make-silver-nodes.bicep' = {
  name: '${namePrefix}-mcp-tool-make-silver-nodes'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolTryRecall
  ]
}

module toolBackfillNodes 'azure-api-management-tool-backfill-nodes.bicep' = {
  name: '${namePrefix}-mcp-tool-backfill-nodes'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolMakeSilverNodes
  ]
}

module toolMakeGoldNodes 'azure-api-management-tool-make-gold-nodes.bicep' = {
  name: '${namePrefix}-mcp-tool-make-gold-nodes'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolBackfillNodes
  ]
}

module toolGetNodeLineage 'azure-api-management-tool-get-node-lineage.bicep' = {
  name: '${namePrefix}-mcp-tool-get-node-lineage'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolMakeGoldNodes
  ]
}

module toolSetMemoryThumb 'azure-api-management-tool-set-memory-thumb.bicep' = {
  name: '${namePrefix}-mcp-tool-set-memory-thumb'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolGetNodeLineage
  ]
}

module toolListMemoryThumbs 'azure-api-management-tool-list-memory-thumbs.bicep' = {
  name: '${namePrefix}-mcp-tool-list-memory-thumbs'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolSetMemoryThumb
  ]
}

module toolSetContest 'azure-api-management-tool-set-contest.bicep' = {
  name: '${namePrefix}-mcp-tool-set-contest'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolCompareChunkingModels
  ]
}

module toolAddQuestionSetVersion 'azure-api-management-tool-add-question-set-version.bicep' = {
  name: '${namePrefix}-mcp-tool-add-question-set-version'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOperational
    toolSetContest
  ]
}

module schemaDecisions 'azure-api-management-schema-decisions.bicep' = {
  name: '${namePrefix}-mcp-schema-decisions'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolAddQuestionSetVersion
  ]
}

module toolGetDecisions 'azure-api-management-tool-get-decisions.bicep' = {
  name: '${namePrefix}-mcp-tool-get-decisions'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaDecisions
  ]
}

module toolSetDecision 'azure-api-management-tool-set-decision.bicep' = {
  name: '${namePrefix}-mcp-tool-set-decision'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaDecisions
    toolGetDecisions
  ]
}

module schemaPhotos 'azure-api-management-schema-photos.bicep' = {
  name: '${namePrefix}-mcp-schema-photos'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSetDecision
  ]
}

module toolAddPhoto 'azure-api-management-tool-add-photo.bicep' = {
  name: '${namePrefix}-mcp-tool-add-photo'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaPhotos
  ]
}

module toolFindPhotos 'azure-api-management-tool-find-photos.bicep' = {
  name: '${namePrefix}-mcp-tool-find-photos'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolAddPhoto
  ]
}

module toolGetPhoto 'azure-api-management-tool-get-photo.bicep' = {
  name: '${namePrefix}-mcp-tool-get-photo'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolFindPhotos
  ]
}

module toolSetPortrait 'azure-api-management-tool-set-portrait.bicep' = {
  name: '${namePrefix}-mcp-tool-set-portrait'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolGetPhoto
  ]
}

module schemaDataSize 'azure-api-management-schema-data-size.bicep' = {
  name: '${namePrefix}-mcp-schema-data-size'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSetPortrait
  ]
}

module toolGetDataSize 'azure-api-management-tool-get-data-size.bicep' = {
  name: '${namePrefix}-mcp-tool-get-data-size'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaDataSize
  ]
}

module schemaFunctions 'azure-api-management-schema-functions.bicep' = {
  name: '${namePrefix}-mcp-schema-functions'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolGetDataSize
  ]
}

module toolGetFunctions 'azure-api-management-tool-get-functions.bicep' = {
  name: '${namePrefix}-mcp-tool-get-functions'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaFunctions
  ]
}

module toolFindCode 'azure-api-management-tool-find-code.bicep' = {
  name: '${namePrefix}-mcp-tool-find-code'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolGetFunctions
  ]
}

module schemaValidateQuery 'azure-api-management-schema-validate-query.bicep' = {
  name: '${namePrefix}-mcp-schema-validate-query'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolFindCode
  ]
}

module toolValidateQuery 'azure-api-management-tool-validate-query.bicep' = {
  name: '${namePrefix}-mcp-tool-validate-query'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaValidateQuery
  ]
}

module toolStopHearth 'azure-api-management-tool-stop-hearth.bicep' = {
  name: '${namePrefix}-mcp-tool-stop-hearth'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolGetHearthStatus
    toolValidateQuery
  ]
}

module toolStartHearth 'azure-api-management-tool-start-hearth.bicep' = {
  name: '${namePrefix}-mcp-tool-start-hearth'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolStopHearth
  ]
}

module toolListMemoryFiles 'azure-api-management-tool-list-memory-files.bicep' = {
  name: '${namePrefix}-mcp-tool-list-memory-files'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolStartHearth
  ]
}

module toolReadMemoryFile 'azure-api-management-tool-read-memory-file.bicep' = {
  name: '${namePrefix}-mcp-tool-read-memory-file'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolListMemoryFiles
  ]
}

module toolWriteMemoryFile 'azure-api-management-tool-write-memory-file.bicep' = {
  name: '${namePrefix}-mcp-tool-write-memory-file'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolReadMemoryFile
  ]
}

module toolRunHearthJob 'azure-api-management-tool-run-hearth-job.bicep' = {
  name: '${namePrefix}-mcp-tool-run-hearth-job'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolWriteMemoryFile
  ]
}

module toolListHearthPhotos 'azure-api-management-tool-list-hearth-photos.bicep' = {
  name: '${namePrefix}-mcp-tool-list-hearth-photos'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolRunHearthJob
  ]
}

module toolGetHearthPhoto 'azure-api-management-tool-get-hearth-photo.bicep' = {
  name: '${namePrefix}-mcp-tool-get-hearth-photo'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolListHearthPhotos
  ]
}

module schemaOwnerPress 'azure-api-management-schema-owner-press.bicep' = {
  name: '${namePrefix}-mcp-schema-owner-press'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolGetHearthPhoto
  ]
}

module toolGetWaitingAsks 'azure-api-management-tool-get-waiting-asks.bicep' = {
  name: '${namePrefix}-mcp-tool-get-waiting-asks'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaOwnerPress
  ]
}

module toolAnswerWaitingAsk 'azure-api-management-tool-answer-waiting-ask.bicep' = {
  name: '${namePrefix}-mcp-tool-answer-waiting-ask'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    toolGetWaitingAsks
  ]
}

module toolGetModels 'azure-api-management-tool-get-models.bicep' = {
  name: '${namePrefix}-mcp-tool-get-models'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolAnswerWaitingAsk
  ]
}

module toolSetModel 'azure-api-management-tool-set-model.bicep' = {
  name: '${namePrefix}-mcp-tool-set-model'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolGetModels
  ]
}

module toolGetPrompts 'azure-api-management-tool-get-prompts.bicep' = {
  name: '${namePrefix}-mcp-tool-get-prompts'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolSetModel
  ]
}

module toolSetPrompt 'azure-api-management-tool-set-prompt.bicep' = {
  name: '${namePrefix}-mcp-tool-set-prompt'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolGetPrompts
  ]
}

module toolTryPrompts 'azure-api-management-tool-try-prompts.bicep' = {
  name: '${namePrefix}-mcp-tool-try-prompts'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaConfigure
    toolSetPrompt
  ]
}

module schemaFindAnswer 'azure-api-management-schema-find-answer.bicep' = {
  name: '${namePrefix}-mcp-schema-find-answer'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolTryPrompts
  ]
}

module toolFindAnswer 'azure-api-management-tool-find-answer.bicep' = {
  name: '${namePrefix}-mcp-tool-find-answer'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaFindAnswer
  ]
}

module schemaGetQuestionsAsked 'azure-api-management-schema-get-questions-asked.bicep' = {
  name: '${namePrefix}-mcp-schema-get-questions-asked'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    toolSetModel
  ]
}

module toolGetQuestionsAsked 'azure-api-management-tool-get-questions-asked.bicep' = {
  name: '${namePrefix}-mcp-tool-get-questions-asked'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    toolNamePrefix: toolNamePrefix
  }
  dependsOn: [
    schemaGetQuestionsAsked
  ]
}

module policyMcpServer 'azure-api-management-policy-mcp-server.bicep' = {
  name: '${namePrefix}-mcp-policy-mcp-server'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    mcpServerPolicy: mcpServerPolicy
  }
  dependsOn: [
    toolEnrichPrompt
    toolReadLogs
    toolSendLog
    toolGetCitation
    toolFindAnswer
    toolGetQuestionsAsked
    toolDownloadLexicon
    toolStageLexicon
    toolImportLexicon
    toolReadRun
    toolGetRunDetail
    toolSetThumb
    toolListThumbs
    toolDownloadBenchmark
    toolImportBenchmark
    toolStageBenchmark
    toolGetCost
    toolGetPrices
    toolSetPrices
    toolGetQueueItems
    toolSetQueueItem
    toolEnterQueueAsks
    toolReadJournal
    toolWriteJournalEntry
    toolGetExcludedWords
    toolSetExcludedWords
    toolGetWords
    toolListLocations
    toolListNames
    toolGetDictionaryWords
    toolSetDictionaryWords
    toolGetInstructions
    toolSetInstruction
    toolGetEnrichSettings
    toolSetEnrichSettings
    toolListBenchmarks
    toolGetQuestions
    toolGetQuestionSets
    toolGetTranscripts
    toolGetChunks
    toolGetCache
    toolGetGraph
    toolGetTranscriptTurn
    toolGetTurnAverages
    toolGetGraphDrawing
    toolGetGraphSelection
    toolGetLogs
    toolGetNightly
    toolDistillChunks
    toolRechunkChunks
    toolCompareChunkingModels
    toolJudgeNodes
    toolMarkJokes
    toolMakeSilverChunks
    toolMakeGoldChunks
    toolTryRecall
    toolMakeSilverNodes
    toolBackfillNodes
    toolMakeGoldNodes
    toolGetNodeLineage
    toolSetMemoryThumb
    toolListMemoryThumbs
    toolSetContest
    toolAddQuestionSetVersion
    toolGetDecisions
    toolSetDecision
    toolAddPhoto
    toolFindPhotos
    toolGetPhoto
    toolSetPortrait
    toolGetDataSize
    toolGetFunctions
    toolFindCode
    toolValidateQuery
    toolStopHearth
    toolStartHearth
    toolGetWaitingAsks
    toolAnswerWaitingAsk
    toolGetModels
    toolSetModel
  ]
}

module apiProtectedResource 'azure-api-management-api-protected-resource.bicep' = {
  name: '${namePrefix}-mcp-api-protected-resource'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} Eve MCP Protected Resource Metadata' : 'Eve MCP Protected Resource Metadata'
    apiPath: shared ? '.well-known/oauth-protected-resource/${namePrefix}-mcp' : '.well-known/oauth-protected-resource'
  }
}

module operationProtectedResource 'azure-api-management-operation-protected-resource.bicep' = {
  name: '${namePrefix}-mcp-operation-protected-resource'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    protectedResourcePolicy: protectedResourcePolicy
    urlTemplate: shared ? '/mcp' : '/${namePrefix}-mcp/mcp'
  }
  dependsOn: [
    apiProtectedResource
  ]
}

module apiOauth 'azure-api-management-api-oauth.bicep' = {
  name: '${namePrefix}-mcp-api-oauth'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} Eve Sign-In' : 'Eve Sign-In'
  }
}

module operationOauthRegister 'azure-api-management-operation-oauth-register.bicep' = {
  name: '${namePrefix}-mcp-operation-oauth-register'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    oauthRegisterPolicy: oauthRegisterPolicy
  }
  dependsOn: [
    apiOauth
  ]
}

module operationOauthAuthorize 'azure-api-management-operation-oauth-authorize.bicep' = {
  name: '${namePrefix}-mcp-operation-oauth-authorize'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    oauthAuthorizePolicy: oauthAuthorizePolicy
  }
  dependsOn: [
    operationOauthRegister
  ]
}

module operationOauthCallback 'azure-api-management-operation-oauth-callback.bicep' = {
  name: '${namePrefix}-mcp-operation-oauth-callback'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    oauthCallbackPolicy: oauthCallbackPolicy
  }
  dependsOn: [
    operationOauthAuthorize
  ]
}

module operationOauthToken 'azure-api-management-operation-oauth-token.bicep' = {
  name: '${namePrefix}-mcp-operation-oauth-token'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    oauthTokenPolicy: oauthTokenPolicy
  }
  dependsOn: [
    operationOauthCallback
  ]
}

module operationOauthLocalMetadata 'azure-api-management-operation-oauth-local-metadata.bicep' = {
  name: '${namePrefix}-mcp-operation-oauth-local-metadata'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    oauthMetadataPolicy: oauthMetadataPolicy
  }
  dependsOn: [
    operationOauthToken
  ]
}

module apiOauthMetadata 'azure-api-management-api-oauth-metadata.bicep' = {
  name: '${namePrefix}-mcp-api-oauth-metadata'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} Eve Sign-In Metadata' : 'Eve Sign-In Metadata'
    apiPath: shared ? '.well-known/oauth-authorization-server/${namePrefix}-oauth' : '.well-known/oauth-authorization-server'
  }
}

module operationOauthMetadata 'azure-api-management-operation-oauth-metadata.bicep' = {
  name: '${namePrefix}-mcp-operation-oauth-metadata'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    oauthMetadataPolicy: oauthMetadataPolicy
    urlTemplate: shared ? '/' : '/${namePrefix}-oauth'
  }
  dependsOn: [
    apiOauthMetadata
  ]
}

module apiWebInterface 'azure-api-management-api-web-interface.bicep' = {
  name: '${namePrefix}-mcp-api-web-interface'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} eve Web Interface' : 'eve Web Interface'
  }
}

module apiDevice 'azure-api-management-api-device.bicep' = {
  name: '${namePrefix}-mcp-api-device'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    displayName: shared ? '${namePrefix} Eve Device' : 'Eve Device'
    functionAppHost: functionAppHost
  }
}

module policyDevice 'azure-api-management-policy-device.bicep' = {
  name: '${namePrefix}-mcp-policy-device'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
    devicePolicy: devicePolicy
  }
  dependsOn: [
    apiDevice
  ]
}

module operationTakeHearthWork 'azure-api-management-operation-take-hearth-work.bicep' = {
  name: '${namePrefix}-mcp-operation-take-hearth-work'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    policyDevice
  ]
}

module operationCompleteHearthWork 'azure-api-management-operation-complete-hearth-work.bicep' = {
  name: '${namePrefix}-mcp-operation-complete-hearth-work'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    operationTakeHearthWork
  ]
}

module operationListBackupFiles 'azure-api-management-operation-list-backup-files.bicep' = {
  name: '${namePrefix}-mcp-operation-list-backup-files'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    operationCompleteHearthWork
  ]
}

module operationReadBackupFile 'azure-api-management-operation-read-backup-file.bicep' = {
  name: '${namePrefix}-mcp-operation-read-backup-file'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    operationListBackupFiles
  ]
}

module operationSendDeviceLog 'azure-api-management-operation-send-device-log.bicep' = {
  name: '${namePrefix}-mcp-operation-send-device-log'
  params: {
    serviceName: serviceName
    namePrefix: namePrefix
  }
  dependsOn: [
    operationReadBackupFile
  ]
}
