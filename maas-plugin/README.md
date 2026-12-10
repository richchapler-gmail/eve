# maas-plugin

The MaaS plugin for clients that run hooks, Claude Code and Cowork: the MaaS MCP server, and a UserPromptSubmit hook that calls its
enrich_prompt tool before the model reads each prompt, so the Packed Prompt is added to every turn without the model choosing to ask.
Chat clients ignore hooks; there the tool description's instruction to call enrich_prompt first is what packs the turn.

- `.claude-plugin/plugin.json`: the plugin's name, `maas`
- `.mcp.json`: the MaaS MCP server, its address read from `MAAS_MCP_URL`, so no address is tracked
- `hooks/hooks.json`: the hook, a direct MCP tool call over the server's own connection and sign-in, given 60 seconds for a cold start

send_event is still called by the model, since the hook that runs after an answer is not given the prompt it answered.
See `eve-documentation/DECISIONS.md#decision-the-packed-prompt-is-guaranteed-by-a-hook-over-mcp`.
