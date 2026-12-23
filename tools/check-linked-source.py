"""Fails when a file eve-deploy compiles uses a type declared only in a file eve-linked-source.props does not link.

Runs without .NET, so a cloud worker that cannot install the SDK catches the missed link before it pushes, and test.ps1
reports it in seconds rather than after a build. eve-documentation/DECISIONS.md#decision-a-missed-link-is-caught-without-dotnet
"""

import os
import re
import sys

LINKED_FOLDERS = ('eve-interface', 'eve-functions')
SKIPPED_FOLDERS = {'bin', 'obj', '.git'}

COMPILE_INCLUDE = re.compile(r'<Compile\s+Include="\$\(MSBuildThisFileDirectory\)([^"]+)"')
TYPE_DECLARATION = re.compile(r'\b(?:class|struct|interface|enum|record(?:\s+(?:class|struct))?)\s+([A-Za-z_][A-Za-z0-9_]*)')
IDENTIFIER = re.compile(r'[A-Za-z_][A-Za-z0-9_]*')


def remove_comments_and_plain_strings(source):
	"""Comments and non-interpolated string literals name nothing the compiler resolves; interpolated strings keep their text, since their holes are code."""
	out = []
	i = 0
	length = len(source)

	while i < length:
		two = source[i:i + 2]

		if two == '//':
			end = source.find('\n', i)
			i = length if end < 0 else end
		elif two == '/*':
			end = source.find('*/', i + 2)
			i = length if end < 0 else end + 2
		elif source.startswith('"""', i):
			end = source.find('"""', i + 3)
			i = length if end < 0 else end + 3
			out.append('""')
		elif two == '@"':
			i += 2
			while i < length:
				if source[i] == '"':
					if source[i + 1:i + 2] == '"':
						i += 2
						continue
					i += 1
					break
				i += 1
			out.append('""')
		elif source[i] == '"':
			i += 1
			while i < length and source[i] != '"' and source[i] != '\n':
				i += 2 if source[i] == '\\' else 1
			i += 1
			out.append('""')
		elif source[i] == "'":
			end = i + 1
			while end < length and source[end] != "'" and source[end] != '\n':
				end += 2 if source[end] == '\\' else 1
			i = end + 1
			out.append("' '")
		else:
			out.append(source[i])
			i += 1

	return ''.join(out)


NOT_A_TYPE = {'new', 'return', 'class', 'struct', 'interface', 'enum', 'record', 'namespace', 'using', 'is', 'as', 'case', 'throw',
	'await', 'else', 'in', 'out', 'ref', 'goto', 'yield', 'when', 'and', 'or', 'not', 'nameof'}
DECLARED_AFTER = re.compile(r'\s*(?:\(|=|;|\{|,|\)|=>)')
PRECEDING_TYPE = re.compile(r'([A-Za-z_][A-Za-z0-9_]*|[>\]?])\s+$')
TYPE_POSITION_AFTER = re.compile(r'\s+@?[A-Za-z_]|<|\[\]|\?\s')
TYPE_POSITION_BEFORE = re.compile(r'(?:\bnew|\btypeof\(|<|\bis|\bas|:)\s*$')


def uses_as_type(text, name):
	"""A name a linked file also declares as a member or constant, such as a property Prices or a table name QueueItems, is the type only where nothing else could be."""
	uses = []
	declares_member = False

	for match in re.finditer(r'(?<![A-Za-z0-9_])' + name + r'(?![A-Za-z0-9_])', text):
		before = text[max(0, match.start() - 80):match.start()]
		after = text[match.end():match.end() + 40]

		if before.rstrip().endswith('.'):
			continue

		preceding = PRECEDING_TYPE.search(before)
		if preceding and preceding.group(1) not in NOT_A_TYPE and DECLARED_AFTER.match(after):
			declares_member = True
			continue

		uses.append(bool(TYPE_POSITION_AFTER.match(after) or TYPE_POSITION_BEFORE.search(before)))

	return any(uses) if declares_member else bool(uses)


def read(path):
	with open(path, encoding='utf-8-sig', errors='replace') as handle:
		return handle.read()


def source_files(root, folder):
	for directory, folders, files in os.walk(os.path.join(root, folder)):
		folders[:] = [name for name in folders if name not in SKIPPED_FOLDERS]
		for name in files:
			if name.endswith('.cs'):
				yield os.path.relpath(os.path.join(directory, name), root).replace(os.sep, '/')


def find_missed_links(root):
	"""Returns (user, type name, file declaring it) for each use of a type eve-deploy cannot see."""
	props = read(os.path.join(root, 'eve-linked-source.props'))
	linked = {path.replace('\\', '/') for path in COMPILE_INCLUDE.findall(props)}
	compiled = sorted(linked | set(source_files(root, 'eve-deploy')))
	unlinked = [path for folder in LINKED_FOLDERS for path in source_files(root, folder) if path not in linked]

	code = {path: remove_comments_and_plain_strings(read(os.path.join(root, path))) for path in compiled if os.path.exists(os.path.join(root, path))}
	visible = {name for text in code.values() for name in TYPE_DECLARATION.findall(text)}

	declared_unlinked = {}
	for path in unlinked:
		for name in TYPE_DECLARATION.findall(remove_comments_and_plain_strings(read(os.path.join(root, path)))):
			if name not in visible:
				declared_unlinked.setdefault(name, path)

	missed = []
	for path, text in code.items():
		for name in sorted(set(IDENTIFIER.findall(text)) & declared_unlinked.keys()):
			if uses_as_type(text, name):
				missed.append((path, name, declared_unlinked[name]))

	missing_files = [path for path in linked if not os.path.exists(os.path.join(root, path))]
	return missed, missing_files


def main():
	root = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
	missed, missing_files = find_missed_links(root)

	for path in sorted(missing_files):
		print(f'eve-linked-source.props links {path}, which does not exist')

	for user, name, declarer in missed:
		print(f'{user} uses {name}, declared in {declarer}: add {declarer} to eve-linked-source.props')

	if missed or missing_files:
		return 1

	print('linked source: every type eve-deploy uses is linked')
	return 0


if __name__ == '__main__':
	sys.exit(main())
