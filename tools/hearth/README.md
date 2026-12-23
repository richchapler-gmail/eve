# tools/hearth

Deploy Hearth: what makes an empty Windows 11 Pro box into Hearth, eve's home machine, so a rebuild after theft or failure repeats nothing done by hand. Nothing personal is kept here: no password, recovery key, account or address.

- **autounattend.xml**: the answers for the USB stick; it erases the first disk without asking, installs Windows 11 Pro, names the machine Hearth and sets Central time
- **deploy-hearth.ps1**: the rows, each checking, changing only what differs and saying what it did, safe to run again; `-Check` says what would change and changes nothing, `-Only Look,Lean` runs those rows alone, and `-DeployExecutable` sends the run's outcome to eve's Logs as an INFO row of Type service
  - **Machine**: the name, Central time and clock sync, never sleep, updates restart it only between midnight and 6 AM, privacy choices off
  - **Look**: eve's lamp on the desktop and the lock screen, dark, amber accent, taskbar to the left, search box, task view and widgets off
  - **Lean**: the 32 apps taken off on December 23, for every account, new ones included
  - **Locks**: Remote Desktop on with sign-in first and the home network only, every firewall on, Windows asking before administrator commands; disk encryption and Secure Boot are read and said, never changed here
  - **Account**: eve's own local account, an administrator, its password random, never shown, and kept on Hearth sealed to the machine where only SYSTEM and administrators can read it
  - **Reach**: Claude, Git and the .NET 8 SDK from winget, and whether eve-service is installed
- **draw-lamp.ps1**: eve's wallpaper, drawn rather than downloaded

The locks are read every day after this by eve-service's Read Device Locks, which writes them to Logs.

## A new Hearth, from an empty box

1. On any Windows computer, make a Windows 11 USB stick with Microsoft's Media Creation Tool, then copy `autounattend.xml` to the stick's top folder.
2. Start the new box from the stick. Setup erases its disk and installs Windows without a question.
3. At Windows' first screens, join the Wi-Fi and sign in with the owner's Microsoft account.
4. Open Windows PowerShell as administrator, and run `Set-ExecutionPolicy -Scope Process Bypass; & <folder>\tools\hearth\deploy-hearth.ps1`, with the repository copied from the stick or cloned.
5. Turn on BitLocker from Settings, saving the recovery key to the Microsoft account; sign in to Claude.
6. Restart once so the name takes, then run `deploy-hearth.ps1 -Check`: every row says unchanged.

Not yet here: Eve Remote's service, and signing Hearth in as eve rather than the owner, which come with Eve Remote, and bringing back eve's memory and the owner's files, which come with the backup.
