#!/usr/bin/env python3
"""Joins two changelogs by whole entries, since git's union settles line by line and leaves one entry's heading over another's words.

Usage: join-changelog.py <onto> <change>      writes the changelog of <onto> with the entries <change> adds, at the top, to the working tree
       join-changelog.py --check [<main>]     names each entry of main's this branch would lose or alter; origin/main when left out
decision-changelog-entries-are-joined-whole
"""
import re
import subprocess
import sys

CHANGELOG = "eve-documentation/CHANGELOG.md"
# Said on a line of its own in a commit that means to alter an entry already on main, such as one put back whole; without it main's words stand.
MENDS = "Changelog: mends an entry"


def git(*arguments):
    return subprocess.run(["git", *arguments], check=True, capture_output=True, encoding="utf-8").stdout


def changelog_at(commit):
    return git("show", f"{commit}:{CHANGELOG}")


def split(text):
    """What stands above the first entry, and each entry as it is written, its heading and its words."""
    above, *entries = re.split(r"(?m)^(?=### )", text)
    return above, entries


def read(entry):
    heading, _, words = entry.partition("\n")
    return heading.strip(), words.strip()


def spaced(entry):
    """One blank line after an entry, which a hand or an older join may have left out."""
    return entry.rstrip("\n") + "\n\n"


def mends(base, change):
    return MENDS in git("log", "--format=%B", f"{base}..{change}").splitlines()


def join(onto, change, base, may_mend):
    above, kept = split(onto)
    changed = split(change)[1]
    before = {read(entry) for entry in split(base)[1]}
    known = {heading for heading, _ in before} | {read(entry)[0] for entry in kept}
    added = [spaced(entry) for entry in changed if read(entry)[0] not in known]
    if may_mend:
        # Only an entry nobody else altered meanwhile, so a mend never undoes a later one.
        altered = {read(entry)[0]: spaced(entry) for entry in changed if read(entry) not in before}
        kept = [altered.get(read(entry)[0], entry) if read(entry) in before else entry for entry in kept]
    return above + "".join(added) + "".join(kept)


def lost(main, branch):
    held = {read(entry) for entry in split(branch)[1]}
    return [read(entry)[0] for entry in split(main)[1] if read(entry) not in held]


def main(arguments):
    if arguments[:1] == ["--check"]:
        base = git("merge-base", arguments[1] if len(arguments) > 1 else "origin/main", "HEAD").strip()
        with open(CHANGELOG, encoding="utf-8", newline="") as file:
            missing = [] if mends(base, "HEAD") else lost(changelog_at(base), file.read().replace("\r\n", "\n"))
        if not missing:
            print("changelog: every entry of main's is whole")
            return 0
        print("This branch would lose or alter these entries of main's; run python3 tools/join-changelog.py origin/main HEAD:")
        print("\n".join(missing))
        return 1
    onto, change = arguments
    base = git("merge-base", onto, change).strip()
    joined = join(changelog_at(onto), changelog_at(change), changelog_at(base), mends(base, change))
    with open(CHANGELOG, "w", encoding="utf-8", newline="\n") as file:
        file.write(joined)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
