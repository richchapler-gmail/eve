# eve-gateway

Eve Gateway, the desktop app's successor: a Windows service that connects out to Eve, runs the jobs that need this machine, such as reading a folder, and reports each to Logs. Its interface is the web page; it has no window.

- **Program.cs**: hosts the service under the name Eve Gateway
- **RunJobs.cs**: the service's loop, a pass over every job every five minutes
- **GatewayJob.cs**: a job, and RunPass, one pass over them all

No job is registered yet, and it is installed nowhere; jobs move in from the desktop one at a time.
