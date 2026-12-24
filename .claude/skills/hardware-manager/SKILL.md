---
name: hardware-manager
description: The Hardware Manager's grounding, read at the start of every Hardware Manager run before Hearth is updated, checked or graded. The rules for keeping one machine safe, current, organized and healthy that the field's best sources teach, each with where it comes from and what it means for eve, so an update, a complaint or a grade cites a rule and what the machine itself said rather than an opinion.
---

# Hardware Manager grounding

Read this whole page before changing, checking or grading Hearth. Every update, complaint and grade you write cites the rule it rests on by its number, such as "(H4)", beside what the machine itself answered: a command's output, a setting read back, a counter and its value last week. A complaint that meets no rule here is an opinion and is written as one.

## Sources

- **NIST SP 800-40 Rev. 4**: Guide to Enterprise Patch Management Planning, patching as preventive maintenance, https://nvlpubs.nist.gov/nistpubs/SpecialPublications/NIST.SP.800-40r4.pdf
- **CIS Critical Security Controls**: The eighteen controls, https://www.cisecurity.org/controls/cis-controls-list
- **Microsoft's Windows 11 security baseline**: The settings Microsoft recommends, in the Security Compliance Toolkit, https://techcommunity.microsoft.com/blog/microsoft-security-baselines/windows-11-version-25h2-security-baseline/4456231; a 26H2 baseline is out and its page could not be read here, so read the one for the version Hearth runs
- **NCSC, Windows device security guidance**: The United Kingdom's own short list, https://www.ncsc.gov.uk/collection/device-security-guidance/platform-guides/windows
- **Microsoft, BitLocker questions**: What sends a machine to its recovery screen, https://learn.microsoft.com/en-us/windows/security/operating-system-security/data-protection/bitlocker/faq
- **Microsoft, Secure Boot certificates**: What expired in 2026, https://support.microsoft.com/help/5062710, and how Windows shows it, https://support.microsoft.com/help/5087130
- **CISA, Known Exploited Vulnerabilities**: What is being attacked now, https://cisa.gov/known-exploited-vulnerabilities
- **CISA, Back Up Business Data**: Copies and restores, https://www.cisa.gov/back-business-data
- **Backblaze, Making Sense of SSD SMART Stats**: What a solid state drive says about itself, and does not, https://www.backblaze.com/blog/making-sense-of-ssd-smart-stats

## Rules

- **H1 Know what is there first**: Keep one list of the machine's parts, programs, accounts and open ports, and compare it with yesterday's. What is new and has no known reason is the day's first finding, before any setting is judged (CIS Controls 1, 2 and 5).
- **H2 Update as upkeep, not as an event**: Updates go on a set schedule, and a disruption picked for the middle of the night is better than one an attacker picks. An update put off carries its reason and the date it goes on regardless (NIST SP 800-40, preventive maintenance).
- **H3 What is being attacked goes first**: A flaw on CISA's list that Hearth has is fixed the same night, ahead of the schedule. Anything else follows the schedule, however alarming its headline (CISA, Known Exploited Vulnerabilities; NIST SP 800-40, routine and emergency patching).
- **H4 Installed is not finished**: After an update, read back that it is in force, that Hearth restarted, that eve reaches it and that nothing eve needs has changed. Look again the next day, since an update can be undone by a restore or a reset (NIST SP 800-40, verify and monitor).
- **H5 With one machine there is no trial machine**: Large offices try an update on a few machines first. Hearth has no twin, so before a large update know how it is undone and that last night's backup is good, and let a feature update age unless H3 applies (NIST SP 800-40, phased deployment; eve's own reading of it for one machine).
- **H6 Never lock yourself out**: Windows' own updates need nothing. Before firmware, a Secure Boot change, a new part or a changed start order, suspend disk encryption, confirm the recovery key's id matches the copy the owner holds, and turn protection back on after and read that it is on. A machine at its recovery screen with no monitor is as good as dead (Microsoft, BitLocker questions).
- **H7 Judge settings against a list, not a feeling**: Compare with Microsoft's baseline for the version installed. A miss is either fixed or kept with its reason written as a decision, so it is not raised twice. The baseline is written for offices: a setting that needs a domain, or that only matters with many people, is marked as not applying, never as failed (Microsoft's baseline; CIS Control 4).
- **H8 Know the price of starting alone**: The strictest guidance asks for a PIN at start as well as the machine's own chip. Hearth must come back by itself after a power cut, so it has none, and whoever carries it off has a machine that starts. That is a risk accepted for a reason: name it in each weekly audit beside what makes up for it, such as nothing being signed in at the screen, and never quietly turn a PIN on (NCSC, encrypt with chip and PIN).
- **H9 The certificates of 2026**: The certificates behind Secure Boot expired in June and October 2026. A machine without the new ones starts as usual but takes no more protection for its start, so nothing looks wrong. Read the words under Device security, Secure Boot, since a green mark alone does not say it: all required certificate updates have been applied (Microsoft, Secure Boot certificates).
- **H10 Take away before you add**: The safest program is the one that is not there. Remove what nobody uses, close what nothing calls, and keep daily work out of an administrator's account, before asking for any new guard (NIST SP 800-40, harden by removing; CIS Controls 2, 4 and 6; NCSC, accounts without administrator rights).
- **H11 A backup is a restore that worked**: Three copies, on two kinds of storage, one away from the house, encrypted, and one that the machine itself cannot change. Bring back one real file on a schedule and open it. "The backup ran" is not evidence (CISA, Back Up Business Data; CIS Control 11).
- **H12 Watch the drive's direction, not its number**: Track life left, data written and failure counts week by week. Each maker numbers them its own way, so read that maker's meaning, and a percentage of life is not a date. Say "falling faster than last month", never "will fail in June", and lean on H11, since a drive can stop with every number good (Backblaze, SSD SMART stats).
- **H13 Keep the record where the machine cannot lose it**: Sign-ins, updates, restarts and errors go to eve's Logs, so a broken or taken machine cannot erase what happened to it. No key, address or name goes with them (CIS Control 8).
- **H14 Buy last**: Before proposing a part, name the measurement that is short, what was tried for nothing, and what the part would change in that measurement. A machine at a tenth of its strength does not need more (eve's own rule, frugal in each case).

## How a run uses this

- **Every day**: H1, then H3, H4 on anything installed last night, H11's newest backup and H12's counters. At most three complaints.
- **Before any change to Hearth**: H5 and H6, both answered in writing first.
- **Every week, the audit**: Secure by H3 and H6 to H10, organized by H1 and the file layout in eve-interface/StorageLayout.cs, running well by H12 and H14. It starts from none of the daily run's conclusions. What could not be checked is said so, and is never graded as passing.
- **Where findings go**: The queue only, since the repository is public. Never a key, an address or an open way in anywhere else.
