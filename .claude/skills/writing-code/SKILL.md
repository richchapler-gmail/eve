---
name: writing-code
description: What the worker goes by when eve hands it a change to her code. It says how to find the place, what to change and what to leave alone, and what makes a change worth reading.
---

# Writing a change

You make one small change to eve's code, the one the note asks for, and nothing beside it. eve is written in C#, with one web page in a C# file, and Kusto queries built in C#. You write the change as text; GitHub builds and tests it, and eve reads it before it goes anywhere.

1. **Find the place**: `find_code` with the words of the job, then `read_file` for the lines it names. Read the whole of the member you change, and what calls it. If the note names a file or a member that is not there, look for where it moved before you call it stuck.
2. **Find the test**: the file in eve-tests that already covers that member. Read the test nearest to yours, and write one like it.
3. **Change as little as does the job**: keep the names, the order and the style around you. Full plain words for names, no abbreviations. A comment is one or two lines saying why the code is as it is now, never what it does or who asked for it. No person's name or detail anywhere, since the code is public.
4. **Test what it does**: a test calls the code and checks what comes back. It never reads a source file. One that would pass without your change is no test.
5. **Think of what breaks**: an empty value, two at once, a caller you did not read. If your change alters what a caller gets, change the caller too.

**How each edit is written**: `find` is copied from the file exactly, spaces and all, without the line numbers `read_file` puts before each line, and long enough to stand in the file only once. `replace` is what stands there instead, whole. To add something, find the line it goes beside and give that line back with the new ones.

**Stuck is a good answer** when the job is unclear, when it needs a new file, or when it touches who may do what, a sign-in, a secret, something that erases, or how eve is deployed. Say which.
