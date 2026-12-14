# eve-service

Eve's service on a device, the desktop app's successor, registered on the device as Eve: it connects out to Eve, runs the jobs that need that device, such as reading a folder, and reports each to Logs. Its interface is the web page, which asks for a job through Eve; it has no window. It runs as a Windows service today and the same code can run as a Linux one, on the owner's laptop now and on Hearth later.

- **Program.cs**: hosts the service under the name Eve
- **RunJobs.cs**: the service's loop, a pass over every job every five minutes
- **ServiceJob.cs**: a job, and RunPass, one pass over them all

No job is registered yet, and it is installed nowhere; jobs move in from the desktop one at a time.
