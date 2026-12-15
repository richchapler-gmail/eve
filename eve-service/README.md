# eve-service

Eve's service on a device, the desktop app's successor, registered on the device as Eve: it connects out to Eve, runs the jobs that need that device, such as reading a folder, and reports each to Logs. Its interface is the web page, which asks for a job through Eve; it has no window. It runs as a Windows service today and the same code can run as a Linux one, on the owner's laptop now and on Hearth later.

- **Program.cs**: hosts the service under the name Eve
- **RunJobs.cs**: the service's loop, a pass over every job every five minutes
- **ServiceJob.cs**: a job, and RunPass, one pass over them all
- **DeployPersonRows.cs**: runs `eve-deploy person`, Deploy All's rows only a person can run, as the owner signed in to the Azure CLI, when GitHub's deploy does: on a new commit to main and nightly

The job is registered when the device's configuration names `Eve:DeployExecutable`, `Eve:TenantId`, `Eve:SubscriptionId` and `Eve:Repository`, the owner/name whose main it follows, in the untracked appsettings.local.json beside the service or as environment variables. The service runs as the owner's own Windows account, since it signs in through his Azure CLI. The desktop installs it: on the first start of each build it publishes eve-service and eve-deploy into the user's local app data under eve, writes those settings beside the service, and registers it as the scheduled task eve, started at the owner's sign-in, writing each install to Logs as an update.
