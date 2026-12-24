# tools/hearth

Deploy Hearth: what makes an empty Windows 11 Pro box into Hearth, eve's home machine, so a rebuild after theft or failure repeats nothing done by hand. Nothing personal is kept here: no password, recovery key, account or address.

- **autounattend.xml**: the answers for the USB stick; it erases the first disk without asking, installs Windows 11 Pro, names the machine Hearth and sets Central time
- **deploy-hearth.ps1**: the rows, each checking, changing only what differs and saying what it did, safe to run again; `-Check` says what would change and changes nothing, `-Only Look,Lean` runs those rows alone, and `-DeployExecutable` sends the run's outcome to eve's Logs as an INFO row of Type service
  - **Machine**: the name, Central time and clock sync, never sleep, updates restart it only between midnight and 6 AM, privacy choices off
  - **Look**: eve's lamp on the desktop and the lock screen, dark, amber accent, taskbar to the left, search box and task view off
  - **Lean**: the 32 apps taken off on December 23, widgets and the weather among them, for every account, new ones included
  - **Locks**: Remote Desktop on with sign-in first and the home network only, every firewall on, Windows asking before administrator commands; disk encryption and Secure Boot are read and said, never changed here
  - **Account**: eve's own local account, an administrator, its password random, never shown, and kept on Hearth sealed to the machine where only SYSTEM and administrators can read it
  - **Reach**: Claude, Git and the .NET 8 SDK from winget, and whether eve-service is installed
- **draw-lamp.ps1**: eve's wallpaper, drawn rather than downloaded

Nothing reads the locks daily on Hearth yet; `deploy-hearth.ps1 -Check -Only Locks`, run there, says how they stand.

`.github/workflows/try-hearth-rebuild.yml` runs these rows on a new Windows 11 machine of GitHub's whenever this folder changes: it says what differs, changes it, then fails unless a second look finds nothing left to change. It does not try `autounattend.xml`, Reach's installs, disk encryption or Secure Boot.

## A new Hearth, from an empty box

1. On any Windows computer, make a Windows 11 USB stick with Microsoft's Media Creation Tool, then copy to the stick's top folder both `autounattend.xml` and this whole folder, `hearth`, from the clone or from the repository's Code, Download ZIP on GitHub.
2. In the new box's startup menu, turn on Secure Boot and coming back on after a power cut, then start it from the stick. Setup erases its first disk and installs Windows without a question. Secure Boot comes first because, once the disk is encrypted, changing it makes Hearth stop at start and ask for the recovery key.
3. At Windows' first screens, join the Wi-Fi and sign in with the owner's Microsoft account.
4. Open Windows PowerShell as administrator, and run `Set-ExecutionPolicy -Scope Process Bypass; & D:\hearth\deploy-hearth.ps1`, with the stick's own letter in place of D. Nothing has to be cloned.
5. Turn on BitLocker from Settings, saving the recovery key to the Microsoft account; sign in to Claude.
6. Restart once so the name takes, then run step 4's line again with `-Check` at its end. Every row says unchanged; what may still follow one is `Disk not encrypted` until encryption finishes, and `eve-service not installed` until Eve Remote is here. Any other line is something to fix.

Not yet here: Eve Remote's service, and signing Hearth in as eve rather than the owner, which come with Eve Remote, and bringing back eve's memory and the owner's files, which come with the backup.
