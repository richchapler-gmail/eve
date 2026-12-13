// One schedule trigger on one pipeline; the row that deploys it stops it before the write and starts it after, since a started trigger refuses changes.
metadata description = 'One Data Factory schedule trigger.'

param factoryName string
param triggerName string
param pipelineName string
param triggerDescription string
param frequency string
param interval int
param timeZone string
param startTime string
param endTime string

resource factory 'Microsoft.DataFactory/factories@2018-06-01' existing = {
  name: factoryName
}

resource trigger 'Microsoft.DataFactory/factories/triggers@2018-06-01' = {
  parent: factory
  name: triggerName
  properties: {
    type: 'ScheduleTrigger'
    description: triggerDescription
    pipelines: [
      {
        pipelineReference: {
          referenceName: pipelineName
          type: 'PipelineReference'
        }
        parameters: {}
      }
    ]
    typeProperties: {
      recurrence: {
        frequency: frequency
        interval: interval
        startTime: startTime
        endTime: endTime
        timeZone: timeZone
      }
    }
  }
}
