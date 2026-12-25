#!/usr/bin/env python3
"""Lists every Data Explorer query eve has, each by the member that builds it, and says which the Query Optimizer has not passed as it now stands.

A query's fingerprint is taken from the member's own words, its comments and spacing left out, so a reworded comment never asks for a second reading.
tools/queries-passed.tsv holds what was passed: name, fingerprint, the day, and why. Only the Query Optimizer writes a day there; its rules are in
.claude/skills/query-optimizer/SKILL.md.

  check-queries.py            says what is new or changed since it was passed, and ends 0
  check-queries.py --strict   the same, and ends 1 when there is any
  check-queries.py --list     every query, with its fingerprint and where it stands
"""
import hashlib
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
PASSED = ROOT / "tools" / "queries-passed.tsv"
FOLDERS = ("eve-functions", "eve-interface", "eve-deploy", "eve-service")
NOT_READ = "not read"

OPERATORS = (r"where|summarize|project|project-away|project-rename|project-keep|project-reorder|extend|join|lookup|take|limit|top|distinct|union|count"
             r"|mv-expand|mv-apply|order|sort|serialize|parse|evaluate|make-series|sample|as|render|invoke|partition")
# A pipe and an operator, or a call only Data Explorer's language has, so a helper that builds a piece of a query is read as one too.
QUERY = re.compile(r"(?:^|[\s\"])\|\s*(?:" + OPERATORS + r")\b"
                   r"|\b(?:iff|arg_max|arg_min|make_set|make_set_if|make_list|bag_pack|pack_array|toscalar|materialize|ingestion_time|isnotempty|isempty"
                   r"|series_cosine_similarity|replace_regex|set_difference|array_length|toint|row_number)\(", re.MULTILINE)
TYPE = re.compile(r"\b(?:class|struct|interface|enum|record)\b")
WORD = re.compile(r"@?[A-Za-z_]\w*")


def end_of_text(source, at):
    """Where the string or character that opens at `at` ends, its interpolated holes read as code; None when none opens there."""
    opening = re.compile(r"(?:\$*@\$*(?=\"))(\")|\$*(\"\"\"+|\")").match(source, at)
    if source[at] == "'":
        return re.compile(r"'(?:\\.[^']*|[^'\\])'").match(source, at).end()
    if not opening:
        return None
    quotes = opening.group(1) or opening.group(2)
    prefix = opening.group(0)[:-len(quotes)]
    dollars, raw, verbatim = prefix.count("$"), len(quotes) >= 3, "@" in prefix
    place = opening.end()
    if len(quotes) == 1 and source.startswith('""', place - 1) and not verbatim:
        return place + 1
    while True:
        character = source[place]
        if raw:
            run = re.compile(r'"+').match(source, place)
            if run and len(run.group()) >= len(quotes):
                return run.end()
        elif character == '"':
            if verbatim and source.startswith('""', place):
                place += 2
                continue
            return place + 1
        elif character == "\\" and not verbatim:
            place += 2
            continue
        if dollars and character == "{":
            braces = re.compile(r"\{+").match(source, place).end() - place
            needed = dollars if raw else 1
            if not raw and braces % 2 == 0 or braces < needed:
                place += braces
                continue
            place = end_of_hole(source, place + braces)
            continue
        place += 1


def end_of_hole(source, at):
    depth = 0
    while True:
        end = end_of_text(source, at) if source[at] in "\"'$@" else None
        if end:
            at = end
            continue
        if source[at] in "{([":
            depth += 1
        elif source[at] in "})]":
            if depth == 0:
                return re.compile(r"\}+").match(source, at).end()
            depth -= 1
        elif source[at] == ":" and depth == 0:
            # A format, such as {value:0.00}, holds no code.
            return re.compile(r"[^}]*\}+").match(source, at).end()
        at += 1


def tokens(source):
    at = 0
    while at < len(source):
        character = source[at]
        if character.isspace():
            at += 1
        elif source.startswith("//", at) or (character == "#" and source[:at].rpartition("\n")[2].strip() == ""):
            at = source.find("\n", at) if "\n" in source[at:] else len(source)
        elif source.startswith("/*", at):
            at = source.index("*/", at) + 2
        elif character in "\"'$@" and (end := end_of_text(source, at)):
            yield ("text", source[at:end])
            at = end
        elif word := WORD.match(source, at):
            yield ("word", word.group())
            at = word.end()
        elif source.startswith("=>", at):
            yield ("mark", "=>")
            at += 2
        else:
            yield ("mark", character)
            at += 1


def name_of(member):
    """The declared name: the last word before the first bracket, equals sign, arrow or brace that is not part of an attribute or a type's arguments."""
    depth, last = 0, ""
    for index, (kind, value) in enumerate(member):
        if value in ("[", "<"):
            depth += 1
        elif value in ("]", ">"):
            depth -= 1
        elif depth == 0 and value in ("=", "=>", "{", ";"):
            return last
        elif depth == 0 and value == "(":
            # A return type of several parts opens with a bracket of its own, straight after a modifier.
            if last in ("public", "private", "internal", "protected", "static", "readonly", "async", "override", "virtual", "const", "partial", ""):
                depth += 1
                closing = 1
                for later in member[index + 1:]:
                    closing += (later[1] == "(") - (later[1] == ")")
                    if closing == 0:
                        break
                return name_of([("word", "tuple")] + member[index + 1 + member[index + 1:].index(later) + 1:])
            return last
        elif depth == 0 and kind == "word":
            last = value
    return last


def members(source):
    """Each member of each type, as its type's name, its own and its tokens."""
    stack, member, depth = [], [], 0
    read = list(tokens(source))
    for index, (kind, value) in enumerate(read):
        if stack and stack[-1][0] == "code":
            member.append((kind, value))
            if value == "{":
                stack.append(("code", ""))
            elif value == "}":
                stack.pop()
                following = read[index + 1][1] if index + 1 < len(read) else ""
                if (not stack or stack[-1][0] != "code") and depth == 0 and following not in ("=", ";", ","):
                    yield stack[-1][1] if stack else "", name_of(member), member
                    member = []
            continue
        if value == "{" and depth == 0:
            words = [word for _, word in member]
            # A type is named straight after its keyword and before any bracket; a method's `where T : class` is neither.
            opens = [index for index, word in enumerate(words[:-1]) if TYPE.fullmatch(word) and member[index + 1][0] == "word"
                     and not {"(", "=", "=>"} & {word for place, word in enumerate(words[:index]) if "]" not in words[place:index]}]
            if "namespace" in words:
                stack.append(("space", ""))
                member = []
            elif opens:
                named = next(word for word in words[opens[0] + 1:] if not TYPE.fullmatch(word))
                stack.append(("type", named))
                member = []
            else:
                member.append((kind, value))
                stack.append(("code", ""))
            continue
        if value == "{":
            member.append((kind, value))
            stack.append(("code", ""))
            continue
        if value == "}" and depth == 0:
            if stack:
                stack.pop()
            member = []
            continue
        member.append((kind, value))
        depth += (value in ("(", "[")) - (value in (")", "]"))
        if value == ";" and depth == 0:
            yield stack[-1][1] if stack else "", name_of(member), member
            member = []


def fingerprint(words):
    return hashlib.sha256(" ".join(words).encode()).hexdigest()[:12]


def queries_in(name, source):
    found = {}
    if name.endswith(".kql"):
        for command in re.split(r"(?m)^(?=\.)", source):
            if command.startswith(".") and QUERY.search(command):
                first = command.split("\n", 1)[0]
                called = re.search(r"\)\s*(\w+)\s*\(", first) or re.match(r"\.[\w-]+\s+(?:async\s+)?(?:[\w-]+\s+)?(\w+)", first)
                words = [line.strip() for line in command.splitlines() if line.strip() and not line.strip().startswith("//")]
                found.setdefault(called.group(1), []).extend(words)
    else:
        for owner, called, member in members(source):
            if any(kind == "text" and QUERY.search(value.replace("\\n", "\n")) for kind, value in member):
                # Overloads share a name, so they are read, and passed, as one.
                found.setdefault(f"{owner}.{called}", []).extend(value for _, value in member)
    return found


def queries():
    found = {}
    for folder in FOLDERS:
        for path in sorted((ROOT / folder).rglob("*")):
            if path.suffix not in (".cs", ".kql") or {"bin", "obj"} & set(path.parts):
                continue
            for called, words in queries_in(path.name, path.read_text(encoding="utf-8-sig").replace("\r\n", "\n")).items():
                # A type in two files is one type, so a member found in both is read as one.
                found.setdefault(called if path.suffix == ".cs" else f"{path.stem}.{called}", []).extend(words)
    return {called: fingerprint(words) for called, words in found.items()}


def passed():
    rows = {}
    for line in PASSED.read_text(encoding="utf-8").splitlines() if PASSED.exists() else []:
        if line and not line.startswith("#"):
            name, mark, day, why = (line.split("\t") + ["", "", ""])[:4]
            rows.setdefault(name, {})[mark] = (day, why)
    return rows


def main(arguments):
    now, held = queries(), passed()
    waiting = [name for name in sorted(now) if now[name] not in held.get(name, {})]
    if "--list" in arguments:
        for name in sorted(now):
            day, why = held.get(name, {}).get(now[name], ("changed" if name in held else "new", ""))
            print("\t".join((name, now[name], day, why)))
        return 0
    unread = sum(1 for name in now if held.get(name, {}).get(now[name], ("", ""))[0] == NOT_READ)
    print(f"queries: {len(now)} of eve's, {len(waiting)} new or changed since read, {unread} live before the check and still to be read")
    for name in waiting:
        print(f"  {'changed' if name in held else 'new'}: {name} {now[name]}")
    if waiting:
        print("Read .claude/skills/query-optimizer/SKILL.md beside each; the Query Optimizer passes them, never whoever wrote them.")
    return 1 if waiting and "--strict" in arguments else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
