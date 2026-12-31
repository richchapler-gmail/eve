#!/usr/bin/env python3
"""Counts what eve is made of from the committed files, the same way every time, for the rows of BACKLOG's substrate table.

  count-substrate.py            what this commit holds
  count-substrate.py <commit>   what an earlier one held, so two rows compare to the line

Data Explorer's tables and functions come from get_data_size and get_functions, and the cases a run held from Logs, type test.
"""
import io
import re
import subprocess
import sys
import tarfile

PROJECTS = ("eve-functions", "eve-interface", "eve-service", "eve-deploy", "tools")
CODE = (".cs", ".js", ".cjs", ".html", ".xaml", ".json", ".kql", ".bicep", ".ps1", ".py", ".sh")


def count(files):
    """What a set of files, each path with its text, holds."""
    def lines(project):
        return sum(text.count("\n") for path, text in files.items() if path.startswith(project + "/") and path.endswith(CODE))

    def found(pattern, project, ending):
        return sum(len(re.findall(pattern, text, re.MULTILINE)) for path, text in files.items()
                   if path.startswith(project + "/") and path.endswith(ending))

    backlog = files.get("eve-documentation/BACKLOG.md", "")
    code = {project: lines(project) for project in PROJECTS}
    return {
        "function app functions": found(r"\[Function\(", "eve-functions", ".cs"),
        "MCP tools": found(r"^resource \w+ 'Microsoft\.ApiManagement/service/apis/tools@", "eve-interface", ".bicep"),
        "Bicep files": sum(path.endswith(".bicep") for path in files),
        "code lines": f"{sum(code.values()):,}: " + ", ".join(f"{project} {number:,}" for project, number in code.items()),
        "test lines": f"{lines('eve-tests'):,} in {sum(path.startswith('eve-tests/') and path.endswith('.cs') for path in files)} C# files",
        "BACKLOG": f"{len(re.findall(r'^- ', backlog, re.MULTILINE)):,} items, {len(backlog.split()):,} words",
    }


if __name__ == "__main__":
    commit = sys.argv[1] if len(sys.argv) > 1 else "HEAD"
    archive = subprocess.run(["git", "archive", commit], check=True, stdout=subprocess.PIPE).stdout
    with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
        committed = {entry.name: tar.extractfile(entry).read().decode("utf-8", "replace") for entry in tar if entry.isfile()}
    for name, held in count(committed).items():
        print(f"{name}: {held}")
