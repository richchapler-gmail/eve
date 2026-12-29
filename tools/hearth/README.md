# tools/hearth

Deploy Hearth: what makes an empty Windows 11 Pro box into Hearth, eve's home machine, so a rebuild after theft or failure repeats nothing done by hand. Nothing personal is kept here: no password, recovery key, account or address.

- **autounattend.xml**: the answers for the USB stick; it erases the first disk without asking, installs Windows 11 Pro, names the machine Hearth and sets Central time
- **deploy-hearth.ps1**: the rows, each checking, changing only what differs and saying what it did, safe to run again; `-Check` says what would change and changes nothing, `-Only Look,Lean` runs those rows alone, and `-DeployExecutable` sends the run's outcome to eve's Logs as an INFO row of Type service
  - **Machine**: the name, Central time and clock sync, never sleep, Wi-Fi at full power and never turned off to save it, updates restart it only between midnight and 6 AM, privacy choices off
  - **Look**: dark, amber accent, taskbar to the left, search box and task view off
  - **Lean**: the 32 apps taken off on December 23, widgets and the weather among them, for every account, new ones included
  - **Locks**: Remote Desktop on with sign-in first and the home network only, every firewall on, Windows asking before administrator commands; disk encryption and Secure Boot are read and said, never changed here
  - **Account**: eve's own local account, an administrator, its password random, never shown, and kept on Hearth sealed to the machine where only SYSTEM and administrators can read it
  - **Reach**: Claude, Git and the .NET 8 SDK from winget
  - **Service**: eve's way in. It builds eve-service from main's newest commit that passed its checks and went live, into `C:\ProgramData\eve\Service`, and starts it with Windows, before anyone signs in, again within five minutes if it ever stops. It then prints the one line that tells eve this machine is Hearth. The service runs as `eve-service`, an account of its own that is not an administrator, since it is the part that talks to the internet: it may change its own folder, so it can update itself, and nothing else of the machine's. Its password is made by the row, given to Task Scheduler alone and kept nowhere. Its settings hold where the code and eve's door are, and no Azure sign-in. It needs `-Repository owner/name`, which is this repository's address on GitHub after `github.com/`
  - **Storage**: `C:\Hearth`, everything Hearth keeps, opened in File Explorer from the owner's own computer at `\\` then Hearth's reserved address then `\Storage`: encrypted on the way, from the home network only, and to whoever ran the row alone, who may change it, through the group Hearth Administrators. eve-service still refuses the folder if any other account is let in
  - **Picture**: `kitchen-table.jpg` on the desktop and the lock screen. The picture comes with each build of eve-service, so a new one put on main reaches the screen by itself: the lock screen takes it the next time it shows, and the task `eve picture`, run as the owner with no more than his ordinary rights, puts it on the desktop within the hour. A picture he sets himself stays until eve draws another
- **kitchen-table.jpg**: the kitchen eve drew, 3840 by 2160, with her own picture and Vigil's on the wall; **pictures** holds the two of those as they were made, and Vigil's first try
- **make-backup-key.ps1**, **restore-backup.ps1**, **RestoreBackup.cs**: the owner's two backup scripts and the code they share, for his own computer, not Hearth; see **The home backup** below

Nothing reads the locks daily on Hearth yet; `deploy-hearth.ps1 -Check -Only Locks`, run there, says how they stand.

`.github/workflows/try-hearth-rebuild.yml` runs these rows on a new Windows 11 machine of GitHub's whenever this folder changes: it says what differs, changes it, then fails unless a second look finds nothing left to change. It does not try `autounattend.xml`, Reach's installs, disk encryption or Secure Boot.

## A new Hearth, from an empty box

1. On any Windows computer, make a Windows 11 USB stick with Microsoft's Media Creation Tool, then copy to the stick's top folder both `autounattend.xml` and this whole folder, `hearth`, from the clone or from the repository's Code, Download ZIP on GitHub.
2. In the new box's startup menu, turn on Secure Boot and coming back on after a power cut, then start it from the stick. Setup erases its first disk and installs Windows without a question. Secure Boot comes first because, once the disk is encrypted, changing it makes Hearth stop at start and ask for the recovery key.
3. At Windows' first screens, join the Wi-Fi and sign in with the owner's Microsoft account. Then keep Hearth's address from changing, as **Hearth's address** below says.
4. Open Windows PowerShell as administrator, and run `Set-ExecutionPolicy -Scope Process Bypass; & D:\hearth\deploy-hearth.ps1 -Repository owner/name`, with the stick's own letter in place of D and this repository's address after `github.com/` in place of owner/name. Nothing has to be cloned. If a program of Reach's could not be installed, run the line again.
5. Turn on BitLocker from Settings, saving the recovery key to the Microsoft account; sign in to Claude.
6. Copy the one long line the row Service printed, put it between the quotes after `trustedDeviceCertificate` in `appsettings.local.json` in eve's folder on the laptop. Nothing else is needed: eve-service there puts it on eve's door as the row Hearth Key, on main's next commit or the next night. Run step 4's line again to see it once more. It is the public half of a key that cannot leave Hearth's security chip, so it is safe to copy; until it is there, eve answers nothing that calls itself Hearth.
7. Restart once, then run step 4's line again with `-Check` at its end. Every row says unchanged; what may still follow one is `Disk not encrypted` until encryption finishes. Any other line is something to fix.

## eve's way in alone, on a Hearth that already runs

In Windows PowerShell opened as administrator, with this repository's address in place of owner/name:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force; $r = 'owner/name'; Invoke-WebRequest "https://raw.githubusercontent.com/$r/main/tools/hearth/deploy-hearth.ps1" -OutFile "$env:TEMP\deploy-hearth.ps1" -UseBasicParsing; & "$env:TEMP\deploy-hearth.ps1" -Only Reach,Service -Repository $r
```

Then step 6. To take it off again, delete the task `eve`, the account `eve-service` and the folder `C:\ProgramData\eve\Service`.

Not yet here: signing Hearth in as eve rather than the owner, which comes with Eve Remote, and bringing back eve's memory and the owner's files from the home backup.

## Eve's picture alone, on a Hearth that already runs

The line above with `-Only Picture` in place of `-Only Reach,Service -Repository $r`, signed in as the owner. To take it off again, delete the task `eve picture` and the folder `C:\ProgramData\eve\Picture`, and choose another picture in Settings; the lock screen's is the registry key `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP`.

## Hearth's address

The router lends each machine its address for a while and may give another next time, and the name `Hearth.local` does not always answer. So the address is reserved once, for a new Hearth and after a new router, by the owner, since only his phone can:

1. In the eero app, open **Settings**, then **Network settings**, then **Reservations & port forwarding**; the names may differ a little from one version to the next.
2. Add a reservation, pick **hearth** from the list, keep the address it shows, and save.

Remote Desktop and File Explorer are then given that address: Remote Desktop Connection's **Computer** box, and `\\` the address `\Storage` in File Explorer. Both sign in with the Microsoft account Hearth was set up with, never a work account. The address is not written here, since nothing of the owner's is.

## The storage alone, on a Hearth that already runs

The line above with `-Only Storage` in place of `-Only Reach,Service -Repository $r`, signed in as the owner. To take it off again, delete the share `Storage`, the firewall rule `eve-storage` and the group `Hearth Administrators`.

## The home backup

Every night Hearth takes a locked copy of eve's memory into `C:\Hearth\Backup`, and checks a thirtieth of what it holds there. Only the owner's private key opens it, and Hearth never has that key. Both scripts need only Windows PowerShell or PowerShell and this folder, `hearth`, with nothing of eve's.

### Once: the two keys

1. On your own computer, in Settings, then System, then Clipboard, turn off **Clipboard history**.
2. Open Windows PowerShell in this folder and run `Set-ExecutionPolicy -Scope Process Bypass; .\make-backup-key.ps1`. It shows the private key once: save it as a note in your password manager, and paste it back when asked. A second copy somewhere outside the password manager is wise. No key file is written. The public certificate goes into `appsettings.local.json` in eve's folder.
3. Run Deploy All once, so eve has the certificate.
4. In the Azure portal open **Key vaults**, then eve's vault, then **Keys**, then the key whose name ends `-backup-signing-key`, then its current version, then **Download public key**. Keep that file with your private key, not with the backup. A restore trusts this file and no other.

### A restore

1. Copy Hearth's whole `Backup` folder to your computer.
2. Run `.\restore-backup.ps1 -BackupFolder D:\Backup -SigningKeyFile D:\signing-public.pem -OutputFolder D:\restored`, with your own paths, and paste the private key when asked. It checks every file of the newest night against the signed list, stops at the first that does not match, and deletes what it unlocked. That alone is the practice restore.
3. To keep the files, add `-KeepOutput`; delete the folder when done. `-Night 2026-12-23` takes an earlier night, any of the last 30 kept.

The output is one folder a table of Parquet files, and `erased.txt`, the id and time of every erased row.

### Loading the copy back, to check it

This loads the files into temporary tables in eve's Data Explorer, beside the live ones, counts the rows and drops the tables. No live table is written. It needs your computer's copy of eve, current, the .NET SDK it is built with, and Data Explorer running.

1. Do step 2 of **A restore** with `-KeepOutput` added.
2. Click eve's icon by the clock, and press **Sign In** if it shows that button.
3. In the File Explorer window of eve's folder, right-click an empty space, choose **Open in Terminal**, and run `dotnet run --project eve-deploy -- load-backup-copy D:\restored`, with your own folder.
4. Read the last lines. Each table says how many rows the files hold, how many were erased and left out, how many loaded, and `match` or `does NOT match`. It ends with `The copy matches` or `The copy does NOT match`.
5. Delete the restored folder, since its files are unlocked.

The tables are named `RestoreCheck_` and then the table's name, and are dropped at the end, also when it stops. Add `--keep` to look at them; they go by themselves after a day. If a window was closed midway, run `dotnet run --project eve-deploy -- drop-backup-copy`. The files pass through the cluster's own temporary storage, which it empties itself.

Not yet here: putting a loaded copy in place of the live tables.
