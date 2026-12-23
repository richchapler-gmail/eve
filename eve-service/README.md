# eve-service

eve's service on a device, the desktop app's successor: it runs the jobs that need that device, keeps itself current from main and the desktop current while it is closed, and shows itself as the eve icon in the notification area. Hovered, the icon says the build and what main offers; pressed with either button, it opens a panel laid out as OneDrive's: eve and her build, whether she is current with Check for Updates beside it, a tab for What's New, main's builds, and one for Errors when a job failed, with Copy Error and Sign In when it is needed, and Open, Settings and Quit along the bottom. One copy runs per sign-in, and the first ends any older one. It runs as the owner's own Windows account, started at his sign-in by the scheduled task eve, since its deploy job signs in as him: through the tray's Sign In, a browser sign-in kept in Windows' token cache, or failing that his Azure CLI.

- **Program.cs**: hosts the jobs and runs the tray on a thread of its own
- **RunJobs.cs**: the loop, a pass over every job every five minutes or at once when Check for Updates is pressed
- **ServiceJob.cs**: a job, and RunPass, one pass over them all
- **ServiceState.cs**: what the tray's hover shows, written by the jobs
- **Tray.cs**: the notification-area icon: hovered, the build; pressed, the panel, and the actions the panel runs
- **TrayPanel.cs**: the panel the icon opens, laid out as OneDrive's
- **PanelButton.cs**: the panel's one button, readable under the pointer
- **PanelStyle.cs**: the panel's colours and type
- **PanelContent.cs**: what the panel shows, its status, Errors and What's New, apart from the window so it is tested
- **GitHubMain.cs**: main's newest commit, read with `git ls-remote`, and the build its manifest names
- **DeployPersonRows.cs**: runs `eve-deploy person`, Deploy All's rows only a person can run, when GitHub's deploy does: on a new commit to main and nightly
- **UpdateDesktop.cs**: while the desktop is closed, runs `eve-deploy update-desktop`, which pulls the clone beside `eve-installed` to the newest push, a branch under test included, packages it and installs it, as the desktop does for itself when open; a build it installs is written to Logs as an INFO row of Type service, "Desktop updated: build X, was Y"
- **SignIn.cs**: the tray's Sign In, which runs `eve-deploy sign-in`, and whether a failure asks for it
- **RunDeploy.cs**: eve-deploy run with the device's tenant and subscription and no window, for the person rows, Logs and Sign In
- **SendStartToLogs.cs**: the service's start, its build, the build a self-update replaced (`updated-from.txt`, removed once written) and the jobs this device registered, sent once to eve's Logs as an INFO row of Type service by `eve-deploy service-info`, so a device whose jobs never fail is still seen
- **ReadDeviceLocks.cs**: the device's locks read without changing anything, disk encryption, Secure Boot, firewall, Remote Desktop's reach, the administrator prompt, Windows Security and how many administrators, sent to eve's Logs as an INFO row of Type service, "Device locks: ...", when they change and once a day, so eve reads a machine's security through read_logs with no one at its screen
- **DeviceKey.cs**: the device's own key, made in its TPM and never exportable, its public certificate, and the five-minute token it signs, by which eve's gateway will know the device
- **MakeDeviceKey.cs**: makes that key once, keeps its public certificate as `device-certificate.cer` beside the install so the thumbprint holds, and sends "Device key: thumbprint ..., held by the TPM, certificate ..." to eve's Logs as an INFO row of Type service at start and once a day, so the gateway can be told which device to trust with no one at its screen
- **SendFailureToLogs.cs**: a failed job's whole reason, sent to eve's Logs as an ERROR row of Type service by `eve-deploy service-failure`, once each time the reason is new
- **UpdateSelf.cs**: when main moves past the commit the service was built from, builds main in a clone of its own (`source` beside the install), and hands the swap to `update-eve-service.cmd`, which waits for the service to end, puts the new folders in, records `installed-commit.txt` and `installed-build.txt`, and the build it replaced in `updated-from.txt`, only when every folder moved, and starts the new copy itself; a move that failed leaves its reason in `update-failed.txt`, which the next pass reports as Update failed and then builds again

The jobs read `Eve:DeployExecutable`, `Eve:TenantId`, `Eve:SubscriptionId`, `Eve:Repository` and `Eve:WebInterface` from appsettings.json beside the service, which is never tracked. The desktop installs it the first time: it publishes eve-service and eve-deploy into `eve-installed` beside the clone, writes those settings and the installed commit and build, and registers the task. From then on the service updates itself. See `platform-a-packaged-app-cannot-install-into-appdata-or-register-an-any-user-logon-task`.
