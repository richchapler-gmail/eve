# Decisions

Every durable record in one file, by subject: a choice we made and what breaks if it is undone, how Azure actually behaves where it surprises, and a mistake that would easily be repeated. The bar for an entry is that someone would do the wrong thing without it.

Each section is named for the file it used to be. A pointer in the code is written `eve-documentation/DECISIONS.md#<name>`, and names the section `<name>` below.

## decision-recall-is-moving-to-four-lanes-built-when-first-used

**Agreed 2026-12-05, in a talk with the owner; built the same day.** send_event only sends in 1.2026.1205.223 (#366); the four lanes, the summaries and building on first use in the change after it. Where recall stands, so no round builds against it by accident.
- **send_event only sends**: a turn goes onto the Event Hub and send_event is done; transcribe_turn goes, and the little it does besides embedding, the row's shape and the person the gateway signed in, moves into send_event. Deleting transcribe_turn is on the owner's word.
- **Embedding hangs off the hub**: a function app function reads the records hub on a consumer group of its own, as Data Explorer reads it on `dataexplorer`, and builds what a turn needs; Data Explorer's update policies still cannot call out (platform-an-update-policy-cannot-call-out)
- **Prompt and Response**: a turn's two sides are named Prompt and Response, what a turn is, not the user and Eve, since in a benchmark both are the benchmark's data, and not Speaker 1 and Speaker 2, which named them as a benchmark casts them (1.2026.1205.1038).
- **Four texts a turn**: the Prompt, the Response, the Prompt Summary and the Response Summary.
- **Each text scored two ways**: its nouns, names and places as word vectors, matched against the prompt's words for a Word Sum; and its whole-text vector against the whole prompt's vector for a sentence score. So the prompt's vector stays
- **One pile, in parallel**: the four lanes run at once, every score lands in one table, and turns are summed and sorted; a turn that scores in several lanes rises on its own. Raw text has more words than a summary; the owner expects the summaries to score well because they keep exactly the nouns and places, so the lanes are not normalised until a test set says they must be
- **Turns before score themselves**: a turn before is scored on its own vectors, and the turn that scored is the hit; how it was reached (as the turn before another) is not shown
- **Built just in time, then kept**: a live turn is built as it arrives; a benchmark history only for the questions an evaluation selects, never all in advance, and kept after, so a question run again costs nothing. Whole texts are unique, so they are not cached; single-word vectors repeat and stay in EntityVectors, embedded once
- **Seen, not trusted**: Run shows which lane hit and the words that matched, so the line from the prompt to a picked turn is read, a summary hit reading as a short fact rather than a wall of transcript
- **As built**: Transcripts gains PromptSummary, ResponseSummary and their vectors; TranscriptEntities finds nouns and places in each summary under the Authors UserSummary and EveSummary; query_transcript scores all four and names the Lane on each pile row, the best lane per word kept, so Run's pills read. a kept history's id carries what a turn is built with (KeptHistory.BuiltWith), so every history built before summaries is built again the first time an evaluation selects it, and only then; the lanes are not normalised
- **Left open**: when the Response is Eve's, her past answers can match and echo back; whether her lane is kept, weighed or dropped is decided when it is built. A model call per turn costs cents with Sonnet, and building only what an evaluation selects keeps it small

**What it replaced**: transcribe_turn and its embedding before the send, replaced in the first change, 2026-12-05 (decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub); the Eve weight (decision-recall-weighs-who-said-it); embedding a whole benchmark history on load (decision-a-benchmark-history-is-embedded-once-and-copied); and the earlier plan to stop embedding the answer,(2026-12-04), which this widens to both speakers.

---

## Decisions

- [decision-orchestration-lives-in-the-function-app](#decision-orchestration-lives-in-the-function-app)
- [decision-cheap-deterministic-work-before-a-model-call](#decision-cheap-deterministic-work-before-a-model-call)
- [decision-a-function-is-one-name-in-data-explorer-and-the-function-app](#decision-a-function-is-one-name-in-data-explorer-and-the-function-app)
- [decision-enrich-prompt-is-the-one-enrichment](#decision-enrich-prompt-is-the-one-enrichment)
- [decision-the-packed-prompt-is-guaranteed-by-a-hook-over-mcp](#decision-the-packed-prompt-is-guaranteed-by-a-hook-over-mcp)
- [decision-charts-are-drawn-in-the-app-not-in-grafana](#decision-charts-are-drawn-in-the-app-not-in-grafana)
- [decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes](#decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes)
- [decision-a-web-interface-reads-eve-through-mcp-alone](#decision-a-web-interface-reads-eve-through-mcp-alone)
- [decision-the-web-interface-has-one-look-every-page-takes](#decision-the-web-interface-has-one-look-every-page-takes)
- [decision-the-queue-is-a-table-of-items-each-kept-whole](#decision-the-queue-is-a-table-of-items-each-kept-whole)
- [decision-eve-is-kept-hybrid-never-in-one-place](#decision-eve-is-kept-hybrid-never-in-one-place)
- [decision-eve-keeps-a-journal-of-her-own](#decision-eve-keeps-a-journal-of-her-own)
- [decision-decisions-are-a-table-of-their-own](#decision-decisions-are-a-table-of-their-own)
- [decision-data-explorer-is-exported-to-private-storage-every-hour](#decision-data-explorer-is-exported-to-private-storage-every-hour)
- [decision-eve-runs-evaluations-over-mcp](#decision-eve-runs-evaluations-over-mcp)
- [decision-scheduled-work-is-staged-in-the-database-and-the-model-runs-once](#decision-scheduled-work-is-staged-in-the-database-and-the-model-runs-once)
- [decision-a-changed-capture-rule-is-applied-to-the-graph-it-already-holds](#decision-a-changed-capture-rule-is-applied-to-the-graph-it-already-holds)
- [decision-data-factory-keeps-data-explorer-awake](#decision-data-factory-keeps-data-explorer-awake)
- [decision-an-old-turn-is-redone-not-edited](#decision-an-old-turn-is-redone-not-edited)
- [decision-every-answer-carries-its-confidence](#decision-every-answer-carries-its-confidence)
- [decision-a-personal-evaluation-asks-your-own-memory](#decision-a-personal-evaluation-asks-your-own-memory)
- [decision-a-question-is-about-its-owner-not-what-it-asks-for](#decision-a-question-is-about-its-owner-not-what-it-asks-for)
- [decision-a-name-is-a-capitalized-word-no-lexicon-knows](#decision-a-name-is-a-capitalized-word-no-lexicon-knows)
- [decision-the-diagram-is-read-from-github-not-packaged](#decision-the-diagram-is-read-from-github-not-packaged)
- [decision-an-instruction-is-for-everyone-or-one-person](#decision-an-instruction-is-for-everyone-or-one-person)
- [decision-one-embedding-cache-for-every-text](#decision-one-embedding-cache-for-every-text)
- [decision-learn-is-buried-until-it-comes-back-with-a-purpose](#decision-learn-is-buried-until-it-comes-back-with-a-purpose)
- [decision-a-turns-entities-are-embedded-as-said](#decision-a-turns-entities-are-embedded-as-said)
- [decision-recall-scores-a-pile-of-pairs](#decision-recall-scores-a-pile-of-pairs)
- [decision-recall-is-a-scored-pile](#decision-recall-is-a-scored-pile)
- [decision-recall-ranks-a-turn-by-its-word-sum](#decision-recall-ranks-a-turn-by-its-word-sum)
- [decision-a-place-within-the-prompts-place-is-a-hit](#decision-a-place-within-the-prompts-place-is-a-hit)
- [decision-recall-weighs-who-said-it](#decision-recall-weighs-who-said-it)
- [decision-purge-is-a-shared-function-per-kind-of-record](#decision-purge-is-a-shared-function-per-kind-of-record)
- [decision-a-user-purge-deletes-by-the-turns-transcripts-says-are-theirs](#decision-a-user-purge-deletes-by-the-turns-transcripts-says-are-theirs)
- [decision-the-app-has-one-status-popup](#decision-the-app-has-one-status-popup)
- [decision-the-gateway-signs-claude-in-with-its-own-token](#decision-the-gateway-signs-claude-in-with-its-own-token)
- [decision-github-and-eve-service-deploy-and-the-desktop-does-not](#decision-github-and-eve-service-deploy-and-the-desktop-does-not)
- [decision-every-push-is-built-and-tested-on-github](#decision-every-push-is-built-and-tested-on-github)
- [decision-deploy-all-moves-to-github-one-step-at-a-time](#decision-deploy-all-moves-to-github-one-step-at-a-time)
- [decision-github-deploys-a-second-instance-beside-the-desktops](#decision-github-deploys-a-second-instance-beside-the-desktops)
- [decision-a-test-instance-not-made-yet-is-a-notice-not-a-failure](#decision-a-test-instance-not-made-yet-is-a-notice-not-a-failure)
- [decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces](#decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces)
- [decision-azure-resources-are-named-prefix-and-microsofts-abbreviation](#decision-azure-resources-are-named-prefix-and-microsofts-abbreviation)
- [decision-read-logs-reads-what-the-logs-page-reads](#decision-read-logs-reads-what-the-logs-page-reads)
- [decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub](#decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub)
- [decision-the-response-judge-grades-each-benchmark-answer-once](#decision-the-response-judge-grades-each-benchmark-answer-once)
- [decision-each-answer-gets-its-benchmarks-verdict-and-eves-strict-one](#decision-each-answer-gets-its-benchmarks-verdict-and-eves-strict-one)
- [decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer](#decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer)
- [decision-author-lists-evaluations-left-and-builds-the-selected-one-right](#decision-author-lists-evaluations-left-and-builds-the-selected-one-right)
- [decision-evaluations-are-data-made-in-the-app](#decision-evaluations-are-data-made-in-the-app)
- [decision-a-test-case-says-whether-its-turns-are-threaded](#decision-a-test-case-says-whether-its-turns-are-threaded)
- [decision-a-threaded-call-is-cached-and-an-unthreaded-one-is-not](#decision-a-threaded-call-is-cached-and-an-unthreaded-one-is-not)
- [decision-the-thread-is-chosen-in-the-header-and-defaults-to-unthreaded](#decision-the-thread-is-chosen-in-the-header-and-defaults-to-unthreaded)
- [decision-a-threads-turns-share-one-conversation-id](#decision-a-threads-turns-share-one-conversation-id)
- [decision-a-threaded-turn-resends-each-earlier-turn-as-it-was-sent](#decision-a-threaded-turn-resends-each-earlier-turn-as-it-was-sent)
- [decision-the-caller-holds-the-thread](#decision-the-caller-holds-the-thread)
- [decision-longmemeval-is-played-as-its-studies-play-it](#decision-longmemeval-is-played-as-its-studies-play-it)
- [decision-a-benchmark-question-pauses-before-it-is-asked](#decision-a-benchmark-question-pauses-before-it-is-asked)
- [decision-threaded-is-built-before-longmemeval-runs](#decision-threaded-is-built-before-longmemeval-runs)
- [decision-a-thread-ends-after-an-idle-gap-that-defaults-to-thirty-minutes](#decision-a-thread-ends-after-an-idle-gap-that-defaults-to-thirty-minutes)
- [decision-threaded-means-eve-sends-the-earlier-turns-on-every-vendor](#decision-threaded-means-eve-sends-the-earlier-turns-on-every-vendor)
- [decision-a-question-reaches-eve-through-a-matrix-of-four-dimensions](#decision-a-question-reaches-eve-through-a-matrix-of-four-dimensions)
- [decision-memory-is-recalled-by-user](#decision-memory-is-recalled-by-user)
- [decision-nothing-is-held-while-data-explorer-starts](#decision-nothing-is-held-while-data-explorer-starts)
- [decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions](#decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions)
- [decision-every-benchmark-shares-one-questions-table-and-one-conversations-table](#decision-every-benchmark-shares-one-questions-table-and-one-conversations-table)
- [decision-there-is-no-vendor-arm-until-vendor-memory-can-be-shown](#decision-there-is-no-vendor-arm-until-vendor-memory-can-be-shown)
- [decision-the-no-memory-trial-is-ephemeral-memory-architecture](#decision-the-no-memory-trial-is-ephemeral-memory-architecture)
- [decision-a-trial-purge-step-runs-the-shared-purge-in-process](#decision-a-trial-purge-step-runs-the-shared-purge-in-process)
- [decision-trials-play-side-by-side-up-to-a-limit](#decision-trials-play-side-by-side-up-to-a-limit)
- [decision-accuracy-is-reported-as-the-studies-report-it](#decision-accuracy-is-reported-as-the-studies-report-it)
- [decision-a-run-is-a-row-of-its-own-beside-its-evaluation](#decision-a-run-is-a-row-of-its-own-beside-its-evaluation)
- [decision-a-run-plays-its-trials-in-passes](#decision-a-run-plays-its-trials-in-passes)
- [decision-an-evaluation-records-its-trials](#decision-an-evaluation-records-its-trials)
- [decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables](#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables)
- [decision-a-cost-capture-rereads-a-trailing-window-and-readers-take-the-latest](#decision-a-cost-capture-rereads-a-trailing-window-and-readers-take-the-latest)
- [decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time](#decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time)
- [decision-a-failed-read-is-not-an-empty-result](#decision-a-failed-read-is-not-an-empty-result)
- [decision-a-failed-turn-fails-every-box-it-never-reached](#decision-a-failed-turn-fails-every-box-it-never-reached)
- [decision-a-guard-calls-the-code-and-pins-both-halves](#decision-a-guard-calls-the-code-and-pins-both-halves)
- [decision-a-heuristic-entrys-kind-is-stored-not-derived](#decision-a-heuristic-entrys-kind-is-stored-not-derived)
- [decision-a-probe-never-overwrites-what-a-step-reported](#decision-a-probe-never-overwrites-what-a-step-reported)
- [decision-a-probe-reports-what-it-saw-and-never-guesses](#decision-a-probe-reports-what-it-saw-and-never-guesses)
- [decision-a-row-waiting-on-configure-reads-configuration-pending](#decision-a-row-waiting-on-configure-reads-configuration-pending)
- [decision-a-stage-raises-rather-than-degrading](#decision-a-stage-raises-rather-than-degrading)
- [decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready](#decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready)
- [decision-an-analyze-row-is-a-search-or-a-line](#decision-an-analyze-row-is-a-search-or-a-line)
- [decision-authorship-is-projected-on-read](#decision-authorship-is-projected-on-read)
- [decision-callers-sign-in-as-themselves](#decision-callers-sign-in-as-themselves)
- [decision-costs-are-captured-by-the-factory-and-only-read-by-the-desktop](#decision-costs-are-captured-by-the-factory-and-only-read-by-the-desktop)
- [decision-costs-store-tokens-and-money-is-derived-on-read](#decision-costs-store-tokens-and-money-is-derived-on-read)
- [decision-every-run-audits-governance-beside-the-tests](#decision-every-run-audits-governance-beside-the-tests)
- [decision-declared-values-live-in-the-local-settings-file](#decision-declared-values-live-in-the-local-settings-file)
- [decision-dissection-is-pure-kql](#decision-dissection-is-pure-kql)
- [decision-enrich-runs-once-before-every-arm](#decision-enrich-runs-once-before-every-arm)
- [decision-eve-runs-without-fabric](#decision-eve-runs-without-fabric)
- [decision-data-explorer-names-and-escaping-are-declared-once](#decision-data-explorer-names-and-escaping-are-declared-once)
- [decision-data-explorer-names-follow-microsofts-capitalized-form](#decision-data-explorer-names-follow-microsofts-capitalized-form)
- [decision-every-dissect-row-is-its-own-query](#decision-every-dissect-row-is-its-own-query)
- [decision-every-grant-is-a-role-assignment-row](#decision-every-grant-is-a-role-assignment-row)
- [decision-every-embedding-is-made-in-the-function-app](#decision-every-embedding-is-made-in-the-function-app)
- [platform-an-api-management-mcp-tool-is-named-by-its-display-name](#platform-an-api-management-mcp-tool-is-named-by-its-display-name)
- [platform-an-update-policy-cannot-call-out](#platform-an-update-policy-cannot-call-out)
- [platform-a-jobs-hub-delivers-a-long-job-again-while-it-runs](#platform-a-jobs-hub-delivers-a-long-job-again-while-it-runs)
- [decision-logs-is-one-table-typed-by-a-row-value](#decision-logs-is-one-table-typed-by-a-row-value)
- [decision-memory-records-which-test-and-user-made-it](#decision-memory-records-which-test-and-user-made-it)
- [decision-names-belong-to-the-who-row-not-the-first-person-row](#decision-names-belong-to-the-who-row-not-the-first-person-row)
- [decision-narration-is-written-under-the-run-that-caused-it](#decision-narration-is-written-under-the-run-that-caused-it)
- [decision-one-key-one-home-in-the-deploy-state-file](#decision-one-key-one-home-in-the-deploy-state-file)
- [decision-one-source-fingerprint-decides-whether-a-step-rebuilds](#decision-one-source-fingerprint-decides-whether-a-step-rebuilds)
- [decision-permanent-resources-are-reported-never-replaced](#decision-permanent-resources-are-reported-never-replaced)
- [decision-prepare-is-one-function-with-blocking-and-warming-steps](#decision-prepare-is-one-function-with-blocking-and-warming-steps)
- [decision-fngenerate-is-the-one-model-door-and-never-retries](#decision-fngenerate-is-the-one-model-door-and-never-retries)
- [decision-retrieval-belongs-to-enrich-not-to-any-client](#decision-retrieval-belongs-to-enrich-not-to-any-client)
- [decision-run-turn-is-the-shared-turn](#decision-run-turn-is-the-shared-turn)
- [decision-schema-changes-may-only-append](#decision-schema-changes-may-only-append)
- [decision-secrets-are-referenced-never-copied](#decision-secrets-are-referenced-never-copied)
- [decision-stage-boxes-stay-collapsed](#decision-stage-boxes-stay-collapsed)
- [decision-test-cases-are-declared-in-the-repository-and-deployed](#decision-test-cases-are-declared-in-the-repository-and-deployed)
- [decision-test-cases-are-versioned-rows-in-data-explorer](#decision-test-cases-are-versioned-rows-in-data-explorer)
- [decision-test-telemetry-survives-the-purge](#decision-test-telemetry-survives-the-purge)
- [decision-logs-copy-reads-the-table](#decision-logs-copy-reads-the-table)
- [decision-a-purge-empties-only-the-ticked-groups](#decision-a-purge-empties-only-the-ticked-groups)
- [decision-the-admin-key-is-read-by-the-pipeline-at-run-time](#decision-the-admin-key-is-read-by-the-pipeline-at-run-time)
- [decision-the-manifest-declares-which-channel-a-resources-cost-belongs-to](#decision-the-manifest-declares-which-channel-a-resources-cost-belongs-to)
- [decision-a-turns-cost-is-its-model-cost](#decision-a-turns-cost-is-its-model-cost)
- [decision-enrich-calls-fnpack](#decision-enrich-calls-fnpack)
- [decision-recall-is-by-each-noun-vector](#decision-recall-is-by-each-noun-vector)
- [decision-chat-shows-what-enrich-ran](#decision-chat-shows-what-enrich-ran)
- [decision-the-footers-bar-is-the-one-place-for-progress](#decision-the-footers-bar-is-the-one-place-for-progress)
- [decision-buttons-left-filters-right](#decision-buttons-left-filters-right)
- [decision-fnparse-gives-every-part-the-lexicons-hold](#decision-fnparse-gives-every-part-the-lexicons-hold)
- [decision-the-function-app-requires-a-token](#decision-the-function-app-requires-a-token)
- [decision-the-caller-role-is-written-only-behind-easy-auth](#decision-the-caller-role-is-written-only-behind-easy-auth)
- [decision-the-comparison-arms-score-per-turn-and-share-scaffolding](#decision-the-comparison-arms-score-per-turn-and-share-scaffolding)
- [decision-the-data-explorer-row-confirms-every-point-it-sets](#decision-the-data-explorer-row-confirms-every-point-it-sets)
- [decision-the-data-factory-pipelines-come-after-the-code-and-the-roles-they-call-with](#decision-the-data-factory-pipelines-come-after-the-code-and-the-roles-they-call-with)
- [decision-the-foundry-account-holds-no-text-model](#decision-the-foundry-account-holds-no-text-model)
- [decision-the-graph-is-a-labeled-property-graph](#decision-the-graph-is-a-labeled-property-graph)
- [decision-the-graph-view-receives-data-never-markup](#decision-the-graph-view-receives-data-never-markup)
- [decision-the-model-catalog-declares-the-choices-and-their-prices](#decision-the-model-catalog-declares-the-choices-and-their-prices)
- [decision-the-storage-account-is-created-under-the-declared-name](#decision-the-storage-account-is-created-under-the-declared-name)
- [decision-the-raw-baseline-is-isolated-in-both-directions](#decision-the-raw-baseline-is-isolated-in-both-directions)
- [decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it](#decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it)
- [decision-the-deploy-manifest-declares-every-row](#decision-the-deploy-manifest-declares-every-row)
- [decision-the-deploy-tree-is-the-execution-plan](#decision-the-deploy-tree-is-the-execution-plan)
- [decision-the-transcript-row-is-sent-once-with-the-interpretation](#decision-the-transcript-row-is-sent-once-with-the-interpretation)
- [decision-the-persons-words-and-the-packed-prompt-stay-two-values](#decision-the-persons-words-and-the-packed-prompt-stay-two-values)
- [decision-token-counts-split-input-and-output-with-cache-inside-input](#decision-token-counts-split-input-and-output-with-cache-inside-input)
- [decision-transcribe-is-part-of-deliver](#decision-transcribe-is-part-of-deliver)
- [decision-transcripts-started-fresh-on-2026-10-15](#decision-transcripts-started-fresh-on-2026-10-15)
- [decision-tuning-numbers-stay-out-of-the-diagram](#decision-tuning-numbers-stay-out-of-the-diagram)
- [decision-what-a-log-row-must-and-must-not-say](#decision-what-a-log-row-must-and-must-not-say)
- [decision-what-every-channel-does-runs-once-in-the-function-app](#decision-what-every-channel-does-runs-once-in-the-function-app)
- [decision-every-record-names-its-source-as-it-identifies-itself](#decision-every-record-names-its-source-as-it-identifies-itself)
- [decision-each-project-builds-on-its-own-before-the-tests](#decision-each-project-builds-on-its-own-before-the-tests)
- [decision-a-branch-builds-only-what-changed-since-mains-last-green-build](#decision-a-branch-builds-only-what-changed-since-mains-last-green-build)
- [decision-a-failed-turn-is-not-recorded](#decision-a-failed-turn-is-not-recorded)
- [decision-the-cost-dashboard-shows-only-what-the-vendors-report](#decision-the-cost-dashboard-shows-only-what-the-vendors-report)
- [decision-the-anthropic-key-is-reread-on-a-timer-not-only-on-refusal](#decision-the-anthropic-key-is-reread-on-a-timer-not-only-on-refusal)
- [decision-spend-is-capped-upstream-not-by-process](#decision-spend-is-capped-upstream-not-by-process)
- [decision-the-log-filter-matches-deploy-on-its-current-spelling](#decision-the-log-filter-matches-deploy-on-its-current-spelling)
- [decision-the-substance-query-scores-phrases-first-through-leftouter-joins](#decision-the-substance-query-scores-phrases-first-through-leftouter-joins)
- [decision-analyze-filter-rows-are-merged-in-one-place](#decision-analyze-filter-rows-are-merged-in-one-place)
- [decision-retired-model-deployments-are-named-and-deleted](#decision-retired-model-deployments-are-named-and-deleted)
- [decision-the-cluster-runs-on-one-dev-node](#decision-the-cluster-runs-on-one-dev-node)
- [decision-every-turn-records-its-timings](#decision-every-turn-records-its-timings)
- [decision-every-kusto-call-goes-to-azure-data-explorer](#decision-every-kusto-call-goes-to-azure-data-explorer)
- [decision-a-deploy-row-shows-under-everything-it-needs](#decision-a-deploy-row-shows-under-everything-it-needs)
- [decision-every-table-in-data-explorer-is-its-own-deploy-row](#decision-every-table-in-data-explorer-is-its-own-deploy-row)
- [decision-the-database-schema-is-one-arm-script](#decision-the-database-schema-is-one-arm-script)
- [platform-an-arm-database-script-takes-only-create-and-alter](#platform-an-arm-database-script-takes-only-create-and-alter)
- [decision-records-reach-data-explorer-through-an-event-hub](#decision-records-reach-data-explorer-through-an-event-hub)
- [decision-transcripts-vectors-are-stored-as-vector16](#decision-transcripts-vectors-are-stored-as-vector16)
- [decision-vector-recall-is-scored-in-kql-against-a-heuristics-threshold](#decision-vector-recall-is-scored-in-kql-against-a-heuristics-threshold)
- [decision-instructions-are-packed-into-every-prompt](#decision-instructions-are-packed-into-every-prompt)
- [decision-backfill-is-summarize-for-many-turns](#decision-backfill-is-summarize-for-many-turns)
- [decision-the-question-comes-last](#decision-the-question-comes-last)
- [decision-each-prompt-chunk-is-recalled-for](#decision-each-prompt-chunk-is-recalled-for)
- [platform-a-query-that-runs-out-of-memory-answers-with-no-rows](#platform-a-query-that-runs-out-of-memory-answers-with-no-rows)
- [decision-a-noun-counts-as-much-as-the-lexicons-agree](#decision-a-noun-counts-as-much-as-the-lexicons-agree)
- [decision-every-turn-is-restated-as-one-summary](#decision-every-turn-is-restated-as-one-summary)
- [decision-a-turns-memory-is-its-atomic-chunks](#decision-a-turns-memory-is-its-atomic-chunks)
- [decision-every-summary-job-runs-on-haiku](#decision-every-summary-job-runs-on-haiku)
- [decision-the-packed-prompt-packs-memories-in-list-order](#decision-the-packed-prompt-packs-memories-in-list-order)
- [decision-the-packed-prompt-is-markdown-with-recalled-turns-in-a-table](#decision-the-packed-prompt-is-markdown-with-recalled-turns-in-a-table)
- [decision-packing-caps-recalled-turns-in-merge-order](#decision-packing-caps-recalled-turns-in-merge-order)
- [decision-deleting-a-test-run-is-for-clutter](#decision-deleting-a-test-run-is-for-clutter)
- [decision-cancel-ends-the-trials-not-started](#decision-cancel-ends-the-trials-not-started)
- [decision-packing-is-proved-by-the-marked-turn](#decision-packing-is-proved-by-the-marked-turn)
- [decision-eve-mcp-names-the-person-the-gateway-signed-in](#decision-eve-mcp-names-the-person-the-gateway-signed-in)
- [decision-one-nightly-trigger-runs-every-nightly-job](#decision-one-nightly-trigger-runs-every-nightly-job)
- [decision-a-data-factory-job-runs-while-its-queue-item-is-open](#decision-a-data-factory-job-runs-while-its-queue-item-is-open)
- [decision-the-redo-is-paused-while-summaries-are-retired](#decision-the-redo-is-paused-while-summaries-are-retired)
- [decision-every-scheduled-job-is-the-factorys-but-the-memory-graph](#decision-every-scheduled-job-is-the-factorys-but-the-memory-graph)
- [decision-a-turn-worth-nothing-is-skipped-without-a-model-call](#decision-a-turn-worth-nothing-is-skipped-without-a-model-call)
- [decision-an-answer-gets-a-thumb-and-nothing-more](#decision-an-answer-gets-a-thumb-and-nothing-more)
- [decision-a-test-instance-shares-prods-billed-parents](#decision-a-test-instance-shares-prods-billed-parents)
- [decision-several-pull-requests-at-once-meet-only-where-they-settle-themselves](#decision-several-pull-requests-at-once-meet-only-where-they-settle-themselves)
- [decision-github-merges-a-passing-pull-request-itself](#decision-github-merges-a-passing-pull-request-itself)
- [decision-github-levels-a-branch-whose-only-conflict-is-the-version](#decision-github-levels-a-branch-whose-only-conflict-is-the-version)
- [platform-pull-request-target-is-blocked-in-a-public-repository](#platform-pull-request-target-is-blocked-in-a-public-repository)

## decision-scheduled-work-is-staged-in-the-database-and-the-model-runs-once

Scheduled work runs from Data Factory, on a trigger Deploy All makes, never from a chat's scheduled task, so it outlives any one model or vendor. A job does in Data Explorer everything that needs no judgment: it counts, finds and narrows, writes what it found to one staging table through Event Hub, and settles every finding a rule can settle there. Only what is left, the findings that need judgment, goes to a model, all at once as one batch, each item carrying the text it is judged on, and each answer is written back to its row. A job that leaves nothing to judge calls no model and logs its counts. Every job writes its start, its report and any failure to Logs under its own Type.

Undone, a job becomes an agent session reading everything to find the few things worth thought: a model paid to count, a run that cannot be repeated or measured, and a schedule that belongs to whichever chat made it. One staging table and one batch runner are shared; a second pipeline that stages its own way is a defect.

## decision-cheap-deterministic-work-before-a-model-call

Work a rule can do for free is done before anything a model or a lexicon reads, so the expensive step gets cleaner input at no cost. The first is correct_prompt: enrich_prompt fixes a prompt's spelling with SymSpell, in process, before parse_nouns and parse_locations read it. It changes only a lower-case word standing alone that no lexicon knows, to the nearest word Brown or the treebank counts, one letter away for a word of five letters or fewer and two for a longer one; a capitalized word, a word beside a digit, an apostrophe or an address, and any word Wiktionary or WordNet holds, stay as typed. The Transcript keeps the prompt as typed, since raw is never changed; only the copy that is parsed is corrected, and the parse step's record shows what changed. A failure of the pass parses the prompt as typed and says why, since a turn never fails on spelling.

Undone, a typo reaches the parse as an unknown word: it is no noun, finds no memory, and a misspelt name of a thing the person has said before is missed. Correcting with a model would spend a call on what a dictionary does in a millisecond.

## decision-a-changed-capture-rule-is-applied-to-the-graph-it-already-holds

A change to the noun or verb rule changes only what new turns add; purge_data's kind rejected applies it to what the graph already holds. It runs the Nodes and Edges update policies' own functions over every turn, so what it keeps is exactly what the rule would capture now, and deletes every node they do not give, with each edge touching it, and every edge whose label they do not give, then the view's nouns no node still holds. It runs for everyone whoever asks, since the rule is everyone's and the gateway names the asking person on every call; purge_data is an admin's alone. A purge that tested words by a second copy of the rule would drift from the capture and delete what the graph would take back on the next turn.

## decision-data-factory-keeps-data-explorer-awake

A Dev cluster stops itself when idle, by a policy that cannot be turned off, and while it is stopped Azure withdraws its host name, so every tool fails with "Name or service not known". The desktop's Prepare used to start it when the app opened; with the desktop slimmed nothing did, and eve was without memory from 06:45 UTC on 2026-12-16 until the owner pressed Start. pipeline_wake calls prepare_conversation as the factory's identity every fifteen minutes, which starts a stopped cluster and does nothing to a running one. It lives in Data Factory because every scheduled job does: one place for orchestration, and no model, chat or desktop in the path. Undone, the cluster stays stopped until a person notices.

## decision-an-old-turn-is-redone-not-edited

When the summary rule improves, memories made under the old rule are neither purged nor edited: each old turn is summarized again from its whole transcript under the current rule and its new chunks sent, and recall reads them in place of the old because Chunks keeps only a turn's last summarizing (Chunks.LatestWrite). A turn's rule version is when its summary chunks landed against RedoTurns.RuleSince, so no column marks it; moving RuleSince forward when the rule changes redoes every turn once more. redo_outdated_turns takes the newest first, at most MostPerRun a call, and both sides or neither, since one side sent alone would hide the other side's old chunks. Data Factory runs it nightly from pipeline_nightly, as every nightly job runs. Undone, an improved rule reaches only new turns, and recall keeps answering from what the old rule wrote.

## decision-every-scheduled-job-is-the-factorys-but-the-memory-graph

Every job that runs on a schedule, a stall check, a fold, a summary or a theme search, is a Data Factory pipeline, model independent and run by the factory's identity, never a Claude scheduled task or a session poking itself. There are two exceptions, both Claude scheduled tasks: tending the memory graph's Markdown files in the owner's Claude project, which only Claude can read and write, and the Hourly Nudge, which takes eve's next queue item and builds it, work only a coding session can do. Each one's schedule, connectors and prompt are kept as an item in eve's queue, rewritten whenever the task changes, so it can be rebuilt; not in a tracked file, since both prompts quote the owner. Undone, a job depends on one vendor's session being alive and costs a model call each time it wakes.

## decision-one-nightly-trigger-runs-every-nightly-job

Every job that runs once a night runs from one schedule: trigger_nightly at 07:47 UTC starts pipeline_nightly, which runs each job's own pipeline by ExecutePipeline, the costs capture and the redo side by side, then Validate eve, the deploy pipeline, once both have completed, whatever they did. A job keeps its own pipeline, proved by its own deploy row, and has no trigger of its own; the deploy deletes the one it had, and the job's row reads DIFFERS while it is still there. A dependency is drawn only where one job reads what another writes or must not overlap it; everything else runs side by side. A schedule that is not nightly keeps its own trigger: the wake every fifteen minutes and the fold every hour. A new nightly job is a new activity in pipeline_nightly, never a new trigger. Undone, each job picks its own hour, a deploy can land mid-batch, and two triggers can run one job twice a night.

## decision-a-data-factory-job-runs-while-its-queue-item-is-open

The queue is the schedule: a Data Factory job has a recurring queue item under the subject scheduled-jobs, titled as its activity is named, and the pipeline that runs it first reads that item's latest row with a Lookup, runs the job only while the item is Open, then saves the item's latest row again, every column carried, with SavedBy Data Factory and Progress "Last run <time> UTC: <status>, run <run id>". The item is found by subject and title, not id, because one definition is deployed to every instance and each instance's queue holds its own ids; renaming the item unlinks it. No item, or a read that fails, runs the job as before, so a queue that cannot be read never stops the night. The write goes straight to QueueItems with .set-or-append, as set_queue_item writes, since the queue is read back at once. The costs capture was the first job so gated and, once a night proved it, the redo and Validate eve followed, each behind its own item (Summarize outdated turns, Validate eve), Validate eve waiting on the other gates rather than on the jobs inside them; the trigger still sets the hour, so moving a job's time by editing its item is the next step. Undone, a job can only be stopped by stopping its trigger in the factory, and its runs leave no history where the owner reads the queue.

## decision-the-redo-is-paused-while-summaries-are-retired

Summaries are being retired for cost, so redo_outdated_turns is paused rather than deleted: RedoTurns.Paused leaves its activity out of pipeline_nightly, Validate eve then waits on the costs capture alone, and Deploy All still writes pipeline_redo but makes no call to prove it, since a call is the model spend the pause stops. Old turns keep the chunks they have, which recall already reads. The function, its pipeline and its deploy step stay until the owner's word retires them with the summaries. Undone while summaries remain, each night pays a model to summarize up to 120 old turns again, the larger part of eve's model bill.

## decision-a-turn-worth-nothing-is-skipped-without-a-model-call

A person's side made only of an acknowledgement or a go-ahead, at most four words such as okay, thanks, got it or go (TurnSummary.HoldsNothing), is not summarized: no model is called and no chunk is made, so it never reaches recall. The answer's side is still summarized, since an answer to "okay" can hold what was agreed. Summarizing reads one side alone, so a bare "okay" could only ever come back as no fact or as a line that says nothing; one word more, "okay, the dog is Biscuit", is summarized as any other. Undone, every acknowledgement pays for a model call that finds nothing, or fills recall with lines like "the person said okay".

## decision-an-answer-gets-a-thumb-and-nothing-more

An evaluation answer, one trial's answer to one question, takes a thumb up or down and nothing more: no score, no reason, no scale, since a scale asks the person to calibrate and a reason asks them to write, and either is a reason not to press. set_thumb writes a row to Thumbs, straight to the cluster since the Run tab reads it back at once; the latest row on an answer is in force, and none clears it. The thumbs are read together for what the answers pressed down share, which is the judges' work done by the person or by eve reviewing a run, not a replacement for them. Undone, a bad answer is noticed in a chat and forgotten, and nothing collects the bad ones to show what they have in common.

## decision-a-test-instance-shares-prods-billed-parents

eve is prod and evetest is the test instance, in a resource group of its own in the same subscription, holding only what costs nothing idle. The three parents billed by the hour whether used or not, the gateway (API Management Developer), the Event Hub namespace (Standard) and the Data Explorer cluster, are prod's, shared: a context with SharedParentsPrefix names and finds them by that prefix and in SharedParentsResourceGroupName, through ParentPrefix and ParentResourceGroupName, while everything else, its database, its hubs, its APIs, its function app, vault, storage and factory, is named by its own prefix in its own group. The rows that make the parents leave a shared one as it is and write only the test instance's children under it; a test instance exports nothing. Prod shares nothing, so every name it composes is as before. Undone, a test instance either pays for a second gateway, namespace and cluster, or writes over prod's. On the shared gateway three paths are singletons, since two APIs cannot share one: the REST API's functions and the two well-known OAuth APIs. A sharing instance (sharesGateway) takes its own: {prefix}-functions, and the well-known paths with its own server or issuer inserted after them, as RFC 9728 and RFC 8414 allow, so its metadata answers at the same addresses its clients already ask, /.well-known/oauth-protected-resource/{prefix}-mcp/mcp and /.well-known/oauth-authorization-server/{prefix}-oauth; prod's paths are as before. On the shared namespace a sharing instance's hubs carry its prefix, {prefix}-records, {prefix}-lexicon-jobs and {prefix}-benchmark-jobs, and the function app's three triggers read each hub's name from its app setting as %setting%, so one build serves any instance; prod's hubs keep their names. What only a person may make for the test instance, its registration, Eve Users group, resource group, vault and keys, and the roles on them, are the desktop's Test Deploy rows, each running its GitHub Deploy twin's code (DeployStepCatalog.TwinOf) against appsettings.json's testDeploy through AsTestDeploy, so the two instances are made by one piece of code; the GitHub deploy identity trusts the repository's test environment beside main, so a dated branch deploys without trusting any branch by name. A push to a dated branch deploys evetest (the workflow's deploy-evetest job, EVE_DEPLOY_INSTANCE test, in a concurrency group per branch so it never cancels prod's pending run or another branch's, and waiting its turn on evetest behind every branch pushed before it (decision-branches-take-turns-on-the-test-instance)); a test instance starts no Data Factory trigger (RunsSchedules), so it runs no job; and until its group carries the directory ids its run passes without deploying (WaitsOnThePerson).

## decision-every-answer-carries-its-confidence

Every turn sent through send_event carries the chat's confidence in its answer, 0 to 100, required by the tool's schema and kept in the turn's Payload as Confidence. A 0 is "I don't know": the turn is written with Answered false, as decision-a-turn-eve-could-not-answer-is-not-recalled already does for the desktop's [no answer] tag, so the transcripts' recall leaves it out, and the chunk pile drops that answer's chunks. Any other answer's chunks are weighed by their confidence over 100; the person's own chunks are never weighed, since what they said is not less true for a doubtful answer. A turn from before the field is rated from its words at recall, with no data rewritten: 0 when its answer said it did not know (ChunkRecall.DidNotKnow), otherwise ChunkRecall.Unrated, 50, so older answers count less than rated ones. Undone, an answer of "I don't know" is saved as a fact and outranks the turn that held the answer, as "The names of the dogs were never given" did on 2026-12-16.

## decision-a-personal-evaluation-asks-your-own-memory

An evaluation may hold written questions, Personal, each with the answer it should get, in place of a benchmark's; it plays each as Question then Judge, with no history to load, because the memory asked is the real one of the person who started the run (the trial's StartedBy). The question is asked as that person through run_turn with Remember false, so it is answered from memory alone, with none of a chat's own files, and is not transcribed: remembered, every run would add a memory of being tested, and the next run would recall the question instead of the answer. One evaluation asks a benchmark's questions or personal ones, never both. Undone, the only test of eve's own memory on a real question is a chat that also carries project files, so a right answer cannot be credited to memory.

## decision-a-question-is-about-its-owner-not-what-it-asks-for

In a question, a noun led into by another noun, with a possessive mark or without ("my dogs' names", "my dogs names", "my daughter's birthday"), is what the answer is, not where it is found, so recall keeps AskedFor.AskedForShare, a tenth, of that noun's Noun Share and the owner's word leads. A statement asks for nothing and is weighed as it stands. Undone, "What are my dogs' names?" recalls every chunk about a name, a chart's names, GeoNames, a renamed server, and none about the dogs, as the first personal evaluation showed on 2026-12-17.

## decision-a-name-is-a-capitalized-word-no-lexicon-knows

A name is a kind of noun: a word written with a capital that no lexicon holds and the stop list does not, two letters or more (QuestionWords.IsNameKql), such as Blu or XOXO. fnParse keeps Capitalized, the one mark a name keeps once a word is lowered; parse_nouns returns names beside nouns, so Nodes, TranscriptEntities and recall count them as nouns, and the edge rule takes a name as a source or target, so "a husky named Blu" is husky, named, blu. parse_names is parse_nouns' rows narrowed to names, and list_names shows the asking person's for review on the Names tab, where Block puts a wrong one on the stop list and purges what it made. A lowercase name, or a capitalized typo, is caught wrongly or not at all; the review is the remedy. Undone, a pet's or a person's name, which no dictionary holds, is never a node and never joins an edge, so "Rich has a dog named XOXO" cannot be in the graph.

## decision-the-diagram-is-read-from-github-not-packaged

The web interface's Diagram page draws eve-documentation/eveDiagram.drawio as committed on main, fetched by the browser from GitHub's raw address and drawn by the diagrams.net viewer, every page of the file. The repository is the one GitHub's deploy names (GITHUB_REPOSITORY), written into the page at deploy. Nothing of eve-documentation is packaged or deployed, so the standard that it is never built, packaged or read at runtime by eve holds: the browser reads it, eve does not. Undone by packaging the file, eve-documentation becomes part of eve and a diagram edit waits on a deploy; deployed from anywhere but GitHub, the page has no repository and says so.

## decision-an-instruction-is-for-everyone-or-one-person

Every instruction carries For: "all", or the user id of the person signed in when it was saved as "me", the gateway's named user being the hook. enrich_prompt, run_turn's arms and every trial pack everyone's instructions and the asking person's own (InstructionTable.ForQuery), so one person's style, such as a roast, never reaches another person or a benchmark's trial user, whose answers a judge scores. A row saved before the column existed reads as everyone's, and a new version keeps what it was for unless set_instruction says otherwise. Undone, an instruction one person wrote for themselves shapes every answer to everyone, and costs a benchmark its concision points, as the roast did on 2026-12-17.

## How Azure actually behaves

- [platform-data-explorer-stops-itself-only-after-five-idle-days](#platform-data-explorer-stops-itself-only-after-five-idle-days)
- [platform-set-or-append-matches-columns-by-position](#platform-set-or-append-matches-columns-by-position)
- [platform-a-dev-cluster-takes-two-commands-at-once](#platform-a-dev-cluster-takes-two-commands-at-once)
- [platform-the-graph-page-loads-three-js-r159-before-the-graph-bundle](#platform-the-graph-page-loads-three-js-r159-before-the-graph-bundle)
- [platform-a-stopped-data-explorer-cluster-does-not-resolve](#platform-a-stopped-data-explorer-cluster-does-not-resolve)
- [platform-data-explorer-auto-stop-is-five-days-and-only-on-or-off](#platform-data-explorer-auto-stop-is-five-days-and-only-on-or-off)
- [platform-a-package-version-part-has-no-leading-zero](#platform-a-package-version-part-has-no-leading-zero)
- [platform-a-packaged-app-cannot-install-into-appdata-or-register-an-any-user-logon-task](#platform-a-packaged-app-cannot-install-into-appdata-or-register-an-any-user-logon-task)
- [platform-the-tenant-stops-the-cluster-every-morning](#platform-the-tenant-stops-the-cluster-every-morning)
- [platform-json-elements-do-not-outlive-their-document](#platform-json-elements-do-not-outlive-their-document)
- [platform-kql-string-ordering-uses-strcmp](#platform-kql-string-ordering-uses-strcmp)
- [platform-kusto-clients-clone-rows-and-retry-only-transient-statuses](#platform-kusto-clients-clone-rows-and-retry-only-transient-statuses)
- [platform-kusto-grants-use-add-never-set](#platform-kusto-grants-use-add-never-set)
- [platform-a-materialized-view-admin-reads-back-from-its-own-show](#platform-a-materialized-view-admin-reads-back-from-its-own-show)
- [platform-materialized-view-admin-cannot-clear-the-view](#platform-materialized-view-admin-cannot-clear-the-view)
- [platform-kusto-keywords-cannot-be-let-names](#platform-kusto-keywords-cannot-be-let-names)
- [platform-kusto-throttles-a-command-before-it-runs](#platform-kusto-throttles-a-command-before-it-runs)
- [platform-kusto-throttles-the-log-write](#platform-kusto-throttles-the-log-write)
- [platform-materialize-does-not-cache-a-print-rooted-expression](#platform-materialize-does-not-cache-a-print-rooted-expression)
- [platform-sas-uploads-must-not-carry-an-authorization-header](#platform-sas-uploads-must-not-carry-an-authorization-header)
- [platform-two-leftouter-joins-on-one-column-name-are-a-badrequest](#platform-two-leftouter-joins-on-one-column-name-are-a-badrequest)
- [platform-winui-surprises-that-cost-a-launch-or-a-keystroke](#platform-winui-surprises-that-cost-a-launch-or-a-keystroke)
- [platform-set-or-replace-needs-table-admin](#platform-set-or-replace-needs-table-admin)
- [platform-easy-auth-refuses-every-client-unless-the-policy-is-written](#platform-easy-auth-refuses-every-client-unless-the-policy-is-written)
- [platform-only-one-content-dialog-at-a-time](#platform-only-one-content-dialog-at-a-time)
- [platform-a-materialized-view-holds-its-source-until-it-catches-up](#platform-a-materialized-view-holds-its-source-until-it-catches-up)
- [platform-each-model-turns-thinking-off-its-own-way](#platform-each-model-turns-thinking-off-its-own-way)
- [platform-an-api-management-api-display-name-is-unique-in-its-service](#platform-an-api-management-api-display-name-is-unique-in-its-service)
- [platform-a-dispatched-check-does-not-satisfy-a-required-check](#platform-a-dispatched-check-does-not-satisfy-a-required-check)
- [platform-a-pull-request-in-conflict-starts-no-pull-request-workflow](#platform-a-pull-request-in-conflict-starts-no-pull-request-workflow)

## Incidents

- [incident-durable-functions-took-the-function-app-down](#incident-durable-functions-took-the-function-app-down)
- [incident-a-future-dated-seed-suppressed-a-real-save](#incident-a-future-dated-seed-suppressed-a-real-save)
- [incident-a-kql-literal-must-escape-control-characters](#incident-a-kql-literal-must-escape-control-characters)
- [incident-a-doubled-quote-drops-the-apostrophe](#incident-a-doubled-quote-drops-the-apostrophe)
- [incident-a-single-deploy-step-recorded-nothing](#incident-a-single-deploy-step-recorded-nothing)
- [incident-a-superseded-run-must-cancel-without-disposing](#incident-a-superseded-run-must-cancel-without-disposing)
- [incident-a-truncated-xaml-comment-is-a-silent-compiler-exit](#incident-a-truncated-xaml-comment-is-a-silent-compiler-exit)
- [incident-extract-stopped-when-process-began-billing](#incident-extract-stopped-when-process-began-billing)
- [incident-heuristic-entries-are-a-version-not-a-set](#incident-heuristic-entries-are-a-version-not-a-set)
- [incident-see-inner-exception-is-not-a-diagnosis](#incident-see-inner-exception-is-not-a-diagnosis)
- [incident-a-kql-project-dropped-a-column-a-later-step-named](#incident-a-kql-project-dropped-a-column-a-later-step-named)
- [incident-locomo-is-judged-with-longmemevals-prompt](#incident-locomo-is-judged-with-longmemevals-prompt)
- [incident-whole-turn-vectors-drown-a-one-word-fact](#incident-whole-turn-vectors-drown-a-one-word-fact)

---

## decision-learn-is-buried-until-it-comes-back-with-a-purpose

Learn, the scheduled pass that scored each delivered turn against its own heuristics, is gone from the code, the deploy and the function app, and its data is not.
- **What went**: the learn function and `shared-purge-learn`, `evepipeline_learn`, `evepipeline_scheduled` and `evetrigger_scheduled` with their deploy rows, the Learn model seat and the Scheduled work group on Configure, the Learn purge box, the Learnings and average score on the Heuristics page, and the factory's admin grant on LearnState
- **What stays, unread**: the Learnings, LearnState and HeuristicScores tables and their rows, the Learn heuristics rows in Heuristics, the LearnModel and LearnSource columns of TurnConfigurations (written empty) and the LearnHeuristicsVersion column of Trials (written empty); no box purges them, because they are the record Learn comes back to
- **What stays, read**: past Logs rows of Type learn and past Costs rows of caller learn, so Learn's history and spend still show
- **Left alone in Azure**: the deploy cannot delete, so the two pipelines and the stopped trigger stay in the factory until a person deletes them, and the application registration's role wording still names Learn, because rewriting an enabled role is an identity change for no gain
- **Its records**: the sections that described Learn are in the private archive repository, `DECISIONS-LEARN-2026-11.md`, kept for when it comes back

**Breaks if undone.** Bringing the old code back brings back a pipeline that scores against seven heuristics nothing else reads, on a schedule that was never started, at a cost per turn.

## decision-eve-mcp-names-the-person-the-gateway-signed-in

Eve MCP admits only a person Entra signed in through eveappregistration, by way of the gateway's own sign-in (decision-the-gateway-signs-claude-in-with-its-own-token), and send_event records the turn under that person's object id, the same id the desktop records them under.
- **The MCP server's policy checks the sign-in**: validate-jwt on eve-mcp admits only a token the gateway's sign-in signed for Eve MCP, refuses anyone in eve-oauth-blocked, forwards the token to Eve Functions in Ocp-Apim-Subscription-Key, and on a 401 points Claude at the protected resource metadata, which names the gateway's sign-in and its one scope, eve
- **The REST API's policy checks the token again**: a variable set by the MCP server's policy never reached Eve Functions' policy, and Ocp-Apim-Subscription-Key is the one header reported to cross (Microsoft Q&A 5545150), so the token rides there and Eve Functions validates it itself, takes Eve-User from its oid and removes the header; Eve Functions is reachable at /functions on its own, so the second check is also what refuses a direct caller
- **The gateway's word wins**: the Eve-User header overrides any user in the body, which a model wrote, as Eve-Channel already does
- **Its tools**: the MCP server is named eve and offers enrich_prompt, which recalls for the person as fnEnrich does, decision-enrich-prompt-is-the-one-enrichment, fnEnrich's routes kept beside it until the desktop has moved, then send_event, the same function and route the desktop records through; send_transcript, its earlier name, was retired on the owner's word in 1.2026.1201.700, and fnEchoPrompt's and transcribe_turn's tools, operations and schema in 1.2026.1201.310, each deleted after the template, tool before operation before schema, since an incremental deployment never removes what a template stops declaring; that deletion code went in 1.2026.1201.1042 once a Deploy All had run it clean, so the next retired tool needs it written again
- **Not yet the wall-off**: the function app still queries Data Explorer as itself; passing the person's own sign-in through is the next step, and whose memory each call is about is decision-the-function-app-names-whose-memory-from-the-callers-token

**Breaks if undone.** Drop the REST API's check and anyone who finds /functions writes into any memory; drop the header and every Claude turn lands under "eve" again.

## decision-the-function-app-names-whose-memory-from-the-callers-token

Whose memory a call reads and writes is decided by NameAskingUser from the caller's own token, before the work sees the body, never from what a client or a model wrote.
- **A person names themselves, or anyone**: a token with a delegated scope is a person, named by its oid; a person holding Functions.Invoke is the owner's group until an admin role exists, so the body may name another user or everyone, and naming no one is that person
- **The gateway's person names only themselves**: a managed identity that forwards Eve-Channel or Eve-User is the gateway; the body's userId is replaced by Eve-User and exceptUserId, userIdStartsWith and everyone are removed; a gateway call naming no one is refused 401
- **The trial pipeline names its users**: a managed identity forwarding neither is the Data Factory, which runs steps for trial users
- **Eve-User and Eve-Channel count only from the gateway**: a person sending them directly is ignored, so nobody bypasses the gateway's sign-in by setting a header
- **A gateway turn mints its own ids**: TurnId, ExchangeId, ConversationId, PreviousTurnId and Timestamp are never taken from the body, and the conversation is the person's own for the day, claude-<oid>-yyyyMMdd
- **No one is nobody**: a purge naming no one is refused and everyone is said as everyone true; recall for an empty user list returns no turns

**Breaks if undone.** Read the user from the body again and anyone who reaches the gateway reads and writes any memory; let an empty list mean everyone and one forgotten field recalls or purges every person's turns.

## decision-purge-is-a-shared-function-per-kind-of-record

Each kind of record the Governance page empties is a function of its own in evefunctionapp, named `shared-purge-<kind>` and routed `shared/functions/purge-<kind>/invoke`, and every caller (the Governance page, a trial's purge step, an orchestration) calls it rather than running the commands itself.`shared-purge-transcripts` runs `PurgeRecordedData.Transcripts` (EventHubRecords, Transcripts and TurnConfigurations), `shared-purge-graph` runs `.Graph` (Nodes, Edges and the NodeFirstAndLastSeen view), `shared-purge-logs` runs `.Logs` and `shared-purge-costs` runs `.Costs`, each as the function app's identity, which holds admins on evedatabase. The Governance page calls one function per kind ticked, through `SharedPurgeClient.PurgeAsync`, and no longer signs in to Data Explorer for a purge.
- **One implementation**: the commands are `PurgeRecordedData`'s, run by `PurgeMemory` with the groups it is given; a trial's step passes Transcripts and Graph, each shared function passes its own
- **Transcripts and Graph apart**: the graph is built from the transcripts, so emptying it alone is for rebuilding it from the same turns, and shared-purge-memory was deleted on the owner's word
- **All users, one user, or all but one**: each takes an optional `userId` or `exceptUserId` in its body; with neither it clears its tables, otherwise it deletes by turn: see decision-a-user-purge-deletes-by-the-turns-transcripts-says-are-theirs

**Breaks if undone.** Each caller grows its own copy of the commands, and a per-person purge has to be written once per caller.

## decision-a-user-purge-deletes-by-the-turns-transcripts-says-are-theirs

Only Transcripts says whose a turn was (`Payload.UserId`); every other purgeable table names a turn by `TranscriptId` or `TurnId`. So a one-user purge first reads that user's turn ids from Transcripts, then soft-deletes those turns' rows from each chosen table, rather than adding a user column to every table. Data Explorer's soft-delete predicate may read only the table it deletes from, so the ids go in as literals, at most `TurnsPerCommand` (500) to a command.
- **Transcripts goes last**: within its group, and its group after Graph, Logs and Costs, so a purge stopped part way still finds the turns when it is run again; a user whose transcripts are already gone has no graph rows that can be found
- **The noun view is pruned after**: `NodeFirstAndLastSeen` keeps a noun after its Nodes rows go, so the nouns no remaining Nodes row holds are deleted from the view; a noun others also said keeps its first and last seen, which may still be the purged user's dates
- **All users but one keeps that user's turns by name**: one command a table, deleting every row tied to a turn that is not theirs, so the list is the kept user's turns rather than everyone else's
- **Costs are all users' only**. `PurgeGroup.ByUser` is false for Costs, the Governance page offers only All users while Costs is ticked, and a narrower purge of it is refused rather than widened
- **What stays for one user**: Logs rows tied to no turn, such as deploys

**Breaks if undone.** Deleting by a user column needs that column on seven tables and a backfill of every old row; deleting Transcripts first leaves a half-done purge unable to find the rest.

## decision-the-app-has-one-status-popup

Every wait or result that needs a popup shows a line in one popup, `StatusPopup`, under its own key: `Show(key, title, text, isWaiting, canHide)` and `End(key)`.WinUI shows one ContentDialog at a time, and at launch Data Explorer waking and a new build's test run both want one; with a popup each, the second fails to open. One popup holds every line, titles itself for one line or "Working." for several, and closes when the last line ends.
- **A wait that must finish holds it open**: Data Explorer waking cannot be dismissed, since a prompt is waiting behind it
- **A wait that may be hidden says Hide**: the start-up test run can be put out of sight and carries on; its result brings it back when it fails, and a pass ends it
- **A result says Close**: a failure stays until it is read

The other seven dialogs (Purge, sign-in, the manifest, two in Trials, the evaluation editor and Testing) still build their own and move onto it a pull request at a time.

**Breaks if undone.** Two popups at launch: the second throws, is logged, and its wait goes unseen.

## decision-every-record-names-its-source-as-it-identifies-itself

Every turn, feedback row and log line says what it came from, as that thing identifies itself, with no label around it. A typed turn names the desktop's computer name. A test turn names the computer that started the run, carried in the run's Detail as source. A rating of a recalled memory names the computer it was given. A log line names AppLog.CurrentSource: the computer's name on the desktop, and in the function app the Eve-Source header every client sends, which is the desktop's name. A line with no sender names the service itself, eve-functions, because a server's machine name is a random host. A Learn pipeline row names its pipeline.

Transcripts holds it in Payload.Source; Logs holds it in its own Source column, which replaced Actor on 2026-10-26, written last because ingest from a query matches columns by position, so every direct writer of Logs must add it in the same place. The Transcript tab shows it under From beside Where, and the Logs tab shows it in a From column beside Type. It is not shown on Configure.A seat's name ("Submit") is an internal stage, not a source. Rows written before each change carry no source and show none.
---

## decision-each-project-builds-on-its-own-before-the-tests

test.ps1 builds eve-interface and eve-functions each on its own before eve-tests runs. eve-functions shares the desktop's source by linking it, not referencing it: eve-interface is a WinUI net8.0-windows app on x64 and ARM64, eve-functions is an AnyCPU Linux target, so a ProjectReference cannot work either way. eve-deploy links the same files into its own context with its own packages and usings, so a file the link set misses can compile clean there and fail in its own project, which has been found inside Deploy All more than once. Building each project first catches it once per run, at a fraction of what tests that shelled out to dotnet build cost. Dropping the separate builds brings back missing-using failures found only at deploy time. eve-tests references eve-deploy, which lets it see the linked source's internals, rather than linking the same files again, since compiling them twice cost a build's worth of the runner's four processors on every run; so eve-deploy is built by eve-tests and is not a job of its own, and a test that needs another linked file needs it in eve-linked-source.props. The other builds run at the same time, each its own dotnet process, since none of them references another; running them one after another cost minutes and caught nothing more.

---

## decision-a-missed-link-is-caught-without-dotnet

tools/check-linked-source.py reads eve-linked-source.props, collects the type names declared in eve-interface and eve-functions files it does not link, and fails naming the file to add when a linked file or eve-deploy's own source uses one. It is Python, not a test in eve-tests, because the cloud workers cannot install .NET (the SDK's and NuGet's hosts are refused by their proxy), so a test that needs a build reaches them only after the push; twice in one day a worker pushed a linked file that used a new unlinked type, and the branch's build and its test deploy both failed in eve-deploy with CS0246 or CS0103. test.ps1 runs it before any build, and skips it with a notice where no Python is found. It matches names, not symbols: a name a linked file also declares as a member or constant, such as a property Prices or a table name QueueItems, counts only where it stands as a type, so a static call through such a name can be missed, and then the build still catches it. Dropping it brings back a failed branch deploy for every missed link a worker pushes.

## decision-a-branch-builds-only-what-changed-since-mains-last-green-build

On a branch, GitHub's build and test finds the newest main commit whose build and test passed and that the branch contains, and test.ps1 builds again only the projects whose own folder, or a folder whose source they link, changed since it: eve-functions, eve-deploy and eve-service link eve-interface, and eve-deploy links eve-functions. eve-tests is always built, since the tests run from it, and eve-deploy with it, since eve-tests references it. A change anywhere outside the five project folders, a props file or the workflow included, builds everything, and so does a commit git cannot read; documentation and Markdown are not counted, and neither is the manifest when only its Version line changed, since every round bumps it. main always builds everything, since its verdict is the one written to Logs. Adding a link to another project's folder without adding that folder to the project's Folders in test.ps1 lets a branch skip a build that would have failed, which main then finds after the merge.

---

## decision-a-failed-turn-is-not-recorded

A turn Submit did not answer sends no Transcripts row, on the desktop and through run_turn alike (TranscribeOutcome.SkipUnanswered); the person still sees the error in the bubble and Logs keeps it. Before this, the error text, the function's URL included, was recorded as Eve's response, so recall packed it into later prompts as something she had said and the update policies made nouns of it. Recording a failed turn again, even with the error marked, brings that back unless recall and extraction are taught to skip it. A test's Wait until recorded and Purge wait only for turns whose step succeeded, so a failed turn leaves them nothing to wait. Rows recorded before this change are still in Transcripts.

## decision-the-cost-dashboard-shows-only-what-the-vendors-report

The top of the Costs page shows what Anthropic's cost report and Azure Cost Management billed, as the costs pipeline captured them, each with the last day the vendor has reported, in tiles, daily bars and a donut of the month by who was paid; the tiles and the per-turn line follow the page's range, Month To Date or the last 30, 7 or 2 days, while the bars and the donut stay a calendar of the month. Beside them sits the month-to-date and projected table that was the Spend tab, at the owner's word the same day; its figures say in their tooltips when a day is Eve's own pricing rather than a vendor's report. Do not add declared budgets, typed-in credit or cap figures, or Eve's own estimates to the dashboard: a budget held on Configure was built once and removed the same day, and proposed twice without being asked. The vendors' APIs do not report the Anthropic credit balance or the Console's spend limit (the Spend Limits API is Enterprise only), so those stay in the Console. Under the dashboard is one table, folded vendor, then part (an Anthropic model or an Azure resource), then day, then the day's items (Eve's calls, or Azure's meters), opened by a click. Do not bring back tabs of per-call, per-day or per-resource lists, or a before-and-after Savings comparison: every one of them is a level of this table or was a one-time measurement.

## decision-the-anthropic-key-is-reread-on-a-timer-not-only-on-refusal

The function app caches the Anthropic key per warm worker and reads Key Vault again once the cached copy is 15 minutes old, as well as at once when Anthropic refuses it. The refusal path alone cannot see a rotation where the old key still works: on 2026-10-25 the key moved to a new Claude Console organization while the old one stayed valid, and warm workers would have gone on billing the old organization until they recycled. Removing the timer to save vault reads brings that back; a read every 15 minutes per worker costs nothing that shows on the bill. A new key is written as a new version of `eve-anthropic-key`, never a new name, and takes effect within 15 minutes without a restart.

## decision-there-is-no-vendor-arm-until-vendor-memory-can-be-shown

There is no vendor-managed arm. A Run plays Ephemeral (`none`) and Persistent Memory
Architecture (`persistent`) only, and run_turn refuses memory type `vendor`.
it's ours, it is not claude. Get rid of that, it's a lie", and "if we are going to make the claim
that we are comparing to the vendor memory. We should be able to prove that it is in vendor memory
or it is just raw".

**What the arm was, and why it was not vendor memory.** From 2026-10-21 memory type `vendor` ran
Anthropic's memory tool (`memory_20250818`) on fnGenerate's input. The tool is client-side: Claude asks
for file commands and the caller runs them against its own storage; Anthropic keeps nothing (Claude
docs, Memory tool,). Eve kept the files in
`VendorMemoryFiles` in our own database, so what the arm measured was the vendor's model choosing
what to write into our table, not memory the vendor holds. No vendor API offers memory it holds
across conversations: OpenAI's Conversations API and Gemini's Interactions API keep one thread's
history, which is session-bound, and the memory in the Claude and ChatGPT apps cannot be called,
reset or read from an API (checked 2026-10-23). A claim against vendor memory has to show what the
vendor holds and that it was cleared, and nothing reachable can.

**What remains.** `VendorMemoryFiles` was dropped with its rows in build 1.2026.1027.600, on the owner's word. Runs and Costs rows stored
under `vendor` stay as evidence: Compare keeps them in their group for Delete and End and shows them
nowhere, and those Costs rows still read under the caller they were stored with.

What breaks if undone: an arm named for the vendor that keeps its memory in our tables puts a claim
in the dissertation that the instrument cannot support. A vendor arm comes back only with a way to
show, from the vendor's own side, what it remembered and that it was cleared.

## decision-the-no-memory-trial-is-ephemeral-memory-architecture

The trial stored as `none` is named Ephemeral Memory Architecture in full and Ephemeral for short, beside Persistent
Memory Architecture and Persistent then the Architecture
suffix on both "for consistency", since the praxis already uses it. Ephemeral is Azure's word for Cloud Shell: nothing
persists beyond the session. It replaced Vanilla, the literature's word for a model with no memory, from build
1.2026.1104.1402; the stored word stays `none`, so old trials still read.

What breaks if undone: the pair stops naming the one variable a Run tests, whether anything carries past the session,
and the dissertation and the screen call the same trial by two names.

---

## decision-a-trial-purge-step-runs-the-shared-purge-in-process

**Superseded in 1.2026.1206 by decision-every-evaluation-asks-a-benchmarks-questions.** No evaluation has a purge step now; a trial's own users are separate from the start, and the shared purges are the Governance page's alone.

A trial's `purge` step runs `PurgeMemory`, the same runner behind `shared-purge-transcripts`,
`shared-purge-graph`, for Transcripts and Graph, in the function app's own process rather than calling those
functions over HTTP, so it empties exactly what the Governance page does without a second sign-in to its own
app. The commands are written once, in `PurgeRecordedData`. Trials happen in Azure and must not depend on
the desktop being open. Logs and Costs are never purged by a step, and the
authored tables never are (decision-test-telemetry-survives-the-purge). Every command is kept whole
in the step's row.

**Only the trial's own users, since 2026-11-08.** A trial talks as users named from its trial id (the trial id, and the trial id and question for each benchmark question), and recall reads only the asking user's turns, the graph included, so the step deletes the rows of every user whose id begins with the trial id (`PurgeWhose.UsersStartingWith`) and leaves the owner's memory and every other trial's alone. That is what lets trials play side by side later.

The function app's identity holds `admins` on the database. That lets it drop any table, and it is
accepted because nothing narrower clears `NodeFirstAndLastSeen`: `.clear materialized-view … data` writes the view's
hidden backing table, which neither the view's admins nor any table's admins reach
(platform-materialized-view-admin-cannot-clear-the-view).

**What was tried, and why it is not the answer.** From 2026-10-22 the identity held `admins` on each
purged table and on `NodeFirstAndLastSeen` one by one, because database admin was judged too wide. Both deploys of
2026-10-23 read every one of those grants back as held, and every arm of the owner's Run all still failed
its opening Purge with 403 on `_MV_mvNodes`, so no case could run. The owner chose database admin on
2026-10-23. Narrowing the grant back to tables and views brings the 403 back. Dropping the view clear
instead leaves the graph showing the purged nouns, so the arms would no longer start equal.

**A purge waits for the last test turn to be recorded.** Every turn reaches Transcripts through the
Event Hub seconds after it is answered, and a probe is usually an arm's last step, so a purge that
ran at once let the arm before land afterwards: on 2026-10-23 the Persistent arm apologised for "my
previous answer, which wrongly said I didn't know", which was Ephemeral's. Before it empties anything
the step reads the last prompt or probe any test answered since the last finished purge
(`TestRunTable.LastTestTurnSincePurgeQuery`) and polls Transcripts for it once a minute, to the same
ten-minute bound as Wait until recorded; past the bound it purges anyway and its row says the turn
was not recorded. Purging without the wait brings the leak back. A run with its own user, on the
backlog, is the complete isolation.

---

## decision-trials-play-side-by-side-up-to-a-limit

Play queues every trial it asks for at once, each trial of the run and each of its repeat runs (`TrialRequests.EveryTrial`, built with the same NextTrial and NextRun a finished trial once used), and starts the trial pipeline for each. evaluate-start-trial lets a queued or resumed trial start when fewer than `TrialQueue.MostAtOnce` (6) are running and it is among the first waiting, ordered by when its run was queued. A finished trial hands on nothing.
- **Why trials side by side cannot see each other**: each trial talks as its own users, named from its trial id; recall filters on the user, and a trial's purge step empties only users whose id begins with its trial id (decision-purge-is-a-shared-function-per-kind-of-record)
- **A cap still stops the run**: the cap is a spending limit, so a trial that hits it writes its run's still-waiting trials as stopped; trials of the run already playing finish
- **Groups queue in Azure**: the queue is read in evaluate-start-trial, because two presses of Play start pipelines that only meet in Trials; a run keeps its group from any of its rows, because a row written on older shared code may carry none
- **A run may play serial**: Run plays parallel, and its arrow picks Parallel or Serial by name; a Serial run plays one trial at a time, pass then memory (`TrialQueue.SerialBlocker`), the order carried as runOrder in every trial's Detail; a serial trial held by its own run takes no place in the queue, so a parallel run beside it still starts. It exists to test the claim above: in serial a later pass starts after an earlier one has written its memory, so a leak between trials would show as serial runs converging where parallel ones do not.
- **A run's order is fixed when it is queued**: the order is written on every queued row and read from any row of the trial (StickyRunOrder on the page, `TrialHistory.Of` in Azure), never from the latest alone, so no later row, a row from older code included, can change what a finished run says. It says what was asked; a run asked Serial and played by a function app that predates serial, as runs 1 and 2 of 2026-11-09 evening were, still reads Serial
- **The limit can be passed by one**: two trials checking at the same moment can both start; one over the limit is cheaper than a lock
- **A purge waits on its neighbours**: it still waits for the last turn any trial answered to be recorded, a few seconds while others play, and never loses a turn

The risk this carries: a trial left `running` or `queued` with no pipeline behind it holds a place in the queue; clearing stuck trials before Play marks those failed.

**Breaks if undone.** Back to one at a time, a two-memory evaluation with three runs takes six times as long; queueing without the user-scoped purge, one trial's purge empties the memory the others are measured.

---

## decision-accuracy-is-reported-as-the-studies-report-it

Beside the judge's grade out of ten, a run states each memory's **accuracy** as LongMemEval's studies report it: the answers the benchmark's own yes or no passed, over the answers it judged (`BenchmarkAccuracy`), and a gain as **percentage points** over the baseline, (new - old) / old is relative improvement, a legitimate figure the studies rarely use, because it flatters a low baseline. The run's summary block ranks Eve's memories among a reference set of published results (`PublishedResults`, `AccuracyRanking`) as a table of bars to one scale, each row naming its setting, Oracle (evidence sessions only) or S (the whole history, about 115k tokens), its n, its model and that model's Artificial Analysis Intelligence Index, so a stronger model posting a weaker score is seen.
- **The baseline differs**: the studies measure against full context, which here is Ephemeral Threaded; until that trial plays, the block says the comparison is against Ephemeral, unthreaded
- **Per pass, then averaged**: each pass is a replicate of the same questions, so accuracy is taken per pass over its questions and the passes are averaged (`BenchmarkAccuracy.OverPasses`), pooling every pass's answers read one question asked three times as , three questions, on build 1.2026.1109.1548.
- **Every number is shown worked**: a run's Analysis shows each answer's benchmark yes or no and four criteria's points, their sum out of 12 and the score out of ten, then each memory's score as the mean of its answers' points and its accuracy as the mean of its passes', each line written as the arithmetic (`RunWorking`).
- **The reference set is data**: each result is the source's own figure, as found on 2026-11-09, with its link; a result is added with its setting and source, never set beside another setting unmarked


**Breaks if undone.** A grade out of ten or a relative improvement set beside the studies' accuracy and points compares two different measures, and an Oracle score beside an S score compares two different tests.

---

## decision-a-results-report-is-one-form-kept-in-data-explorer

A run's results are kept as a **results report**, one form for every run, so two reports written months apart compare field by field. `BuildReport` builds it from the rows the Trials page reads and nothing else: the setting the run played, the Analysis (finding, comparison with the published results, each memory's accuracy, score, criteria and variability with their working, why the passes differ), each pass's trials, and every question with every trial's answer, its judgment and what Eve was given. An evaluation's report has the same form with its finished runs taken together and the answers left to the runs' own reports. The JSON is the record (`ReportJson`); the Markdown is how it reads (`ReportMarkdown`).
- **Recorded once, by the page**: when a run's Runs row says it finished, the Trials page writes its report to **Reports**, with the evaluation's beside it, if none in this form is there; the page is the one place that already holds every row a report needs, so the function app writes none
- **JSON in parts**: Data Explorer truncates a string value over 1 MB, and a 48-question run with what recall packed runs near that, so each report is written as rows of at most 300,000 characters and joined by Part; a report with a part missing reads as broken, never as whole
- **The played evaluation inside**: each run's report carries the evaluation exactly as its trials played it, with the benchmark's question ids, source and revision, so a question can be played again after its evaluation is deleted
- **One form, versioned**: `BuildReport.FormVersion` rises only when a field changes meaning or goes; a field added keeps it, as older readers ignore what they do not know
- **What earns a field**: a field stays only if it helps pinpoint a fixable challenge or shows progress from one run to the next; form 2 dropped each lowest answer's possible reason, a word match the chain of evidence showed to be wrong (`decision-packing-is-proved-by-the-marked-turn`).
- **Kept by a purge and by Delete**: Reports is authored, as Runs and Trials are, and deleting a run's trials leaves its report, which is the point of having one. And of where it lives: both Data Explorer and a file he keeps.

**Breaks if undone.** Without a stored report a run's results exist only as rows read back through today's code, so a change to how the page reads them silently changes what an old run says, and a deleted evaluation takes its questions with it.

---

## decision-a-run-is-a-row-of-its-own-beside-its-evaluation

A run is a row of its own in **Runs**, Evaluations' counterpart: Evaluations holds what is played, by version, and Runs each time it was, as Data Factory keeps a pipeline apart from its runs and as the standard words of 2026-11-01 put it, A run's row names its evaluation and version, who started it and when, its passes, its model and Judge model, its status and end, and the note on why its passes differ with what writing it cost. Rows are appended and never updated, and a run is its latest row by RecordedAt, as a trial is.
- **Written twice**: Play writes the queued row beside the trials it queues, so a run exists before any of them starts; evaluate-run-step writes the finished row when the trial it finishes leaves none of the run unfinished, its status read from the trials as `RunTable.StatusOf` reads it
- **The note is part of the run**: with more than one pass, the finishing call makes one model call on the run's Judge model (`JudgeResponse.NoteAsync`, Caller `note`) that reads every answer and judgment side by side and says what explains the spread; it scores nothing and no score reads it. a note that cannot be written says why in Note and the run still finishes
- **Older runs**: runs played before the table are still grouped from Trials by Detail.runId and show without a note; Trials keeps its evaluation snapshot and fingerprint columns until the table walk moves them
- **Two trials finishing together**: both may see themselves as last and write the run twice, note and all; the page reads the latest row, so it costs one extra note and nothing reads wrong.**Breaks if undone.** Without its own row a run is only a grouping recomputed on every read, so what belongs to the run, its note, its passes, its end, has nowhere to be written and its history is read nowhere.

---

## decision-a-run-plays-its-trials-in-passes

A run plays every trial of its evaluation more than once; each time through is a **pass**. An evaluation's Runs, stored under that name so saved versions still read and shown as Passes in the editor, is how many passes one run plays, three by default for a new evaluation or a LongMemEval draw. Play queues every pass of every trial at once under one run id (`TrialRequests.EveryTrial`), so the passes play side by side under the queue's limit; a pass is a trial's `RunNumber`. The Trials page shows one run, its line averaging each memory over every pass, and inside it a line per pass with that pass's own scores and its trials under it. This replaces the 2026-10-31 line in decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer that replication.with no word of its own: a run is still one press of Play, and its replicates are its passes.

**Breaks if undone.** Passes as runs of their own make one press of Play read as three, and a run's score is one pass, so a single odd answer or judgment decides it.

---

## decision-an-evaluation-records-its-trials

An evaluation records which trials it plays, Ephemeral and or Persistent, as `trials` in its JSON, in the order a run plays them. It replaces decision-a-run-plays-every-arm-and-a-case-names-none,
under which every evaluation played every trial and which trials to run was a check box held in the app's memory and lost on restart.
- **Absent is every trial**: versions saved before 2026-11-07 have no `trials` and play both, read through `Evaluation.PlayedTrials`.
 The older `memoryType` field stays nullable and ignored, because a saved version is never rewritten
- **Chosen in the one editor**: New and Edit are the same editor, and its Trials boxes are saved with the version. Taking a trial off a
 card saves the next version without it, and its runs stay; the last trial cannot be taken off
- **Every trial has its own play**: the evaluation's play runs every trial it records, and a trial's own play runs that trial alone

**Breaks if undone.** A trial choice held in memory is gone after a restart, so the card would quietly run trials nobody chose.

---

## decision-a-failed-read-is-not-an-empty-result

A read that failed must be distinguishable from a read that found nothing, everywhere it surfaces.

 and are opposite facts. If both render as "0 nodes, 0
edges, nothing injected", the screen states the opposite of the truth and gives the reader no
reason to doubt it while the log holds the error. So the failure is a typed fault carried in its
own field and told apart from an answer by that field, not by parsing a reason string. It is not
folded into `SkippedReason`, which already carries legitimate answers such as the graph holding
nothing that bears on the question, and those must keep rendering as they do. Mention resolution
and recall fail independently, and the display says which, because the remedies differ.

The tests assert that the two displays differ, not what the wording is. Pinning a string would turn
every rephrasing into a failure while doing nothing to stop the two cases collapsing back into one
sentence, and would pass on the day the empty case was made to say the same thing.

The Semantic Memory view keeps every state distinguishable: reading, not configured, empty, and
failed. Its read is wrapped in `Task.Run`, because an async method does not leave the calling thread
when it is called. Its body runs to the first yielding await on whoever called it, and on a UI
thread that synchronous prefix, acquiring a token and composing the queries, is a freeze. The wrap
is asserted on the source because it is one line that is easy to delete and impossible to notice
until the window stops responding.

---

## decision-a-failed-turn-fails-every-box-it-never-reached

A turn that dies fails every stage box it never reached.

The sections are created up front, all pending, so a stage that never lands is visible as pending
rather than simply absent. That is the right default while a turn is running and the wrong one once
it has stopped: a pending box with nothing left to fill it reads "working." for the life of the
bubble, which is exactly the silent-forever row the up-front creation exists to prevent.

It mattered less when the chat drew three boxes, all of which were filled in the middle of the turn.
It matters now that it draws six, because Transcribe and Deliver fill at the very end - a failure
anywhere earlier stranded both of them, plus whatever else had not run.

So the turn's failure path rewrites only the sections still pending, with the reason. A section that
already completed or failed has reported what happened to it and is left alone.

---

## decision-a-guard-calls-the-code-and-pins-both-halves

A guard test calls the code and checks what it returns; it never reads a source file, and it pins both halves of anything that must stay in step.

A test that asserts a `.cs`, `.kql` or `.xaml` file contains a string is satisfied by a comment as
readily as by the code, and once left two guards green with the real send deleted. When a claim cannot
be reached by calling the code, a seam is extracted so it can be; the rule is in CLAUDE.md.

A fact written in two places is pinned at both, and the two are compared, not each trusted alone. The
writer of a field and its reader use one `const`; a list that must match a script is read out of the
script at run time (`GraphSchemaScript` reads the table and function rows from the embedded `.kql`), so
there is one copy; every `AlsoRequires` has its `RequiredBy`. Fixing the loud half leaves the silent one
broken, and a test that counts nothing when its subject is empty must assert the subject is non-empty
first.

---

## decision-a-heuristic-entrys-kind-is-stored-not-derived

### A heuristic entry's kind is stored, not derived

`HeuristicEntries` rows carry a `Kind`. For `personalPossessive` it is `possessive`
(my, our) or `first person` (i, me, mine, myself, we, us, ours), and the two behave
differently in the score: a possessive also claims the word that follows it, and that
claimed word is what the Enrich query goes to the graph with.

Nothing in the text of `my` says it claims and nothing in the text of `me` says it does
not. A rule that worked it out from the word would be a list of words hidden inside a
function — the second source of truth the table exists to remove. So Configure shows a
kind selector beside its Add box and the kind is saved with the entry.

If you are tempted to split the kinds into two heuristic Ids instead: that was tried and
the query will not run. See `_history/platform-two-leftouter-joins-on-one-column-name-are-a-badrequest.md`.

---

## decision-a-probe-never-overwrites-what-a-step-reported

A run knows more than a probe, so a probe may not replace what a step reported when it actually ran.

A status verified against Azure must stay distinguishable from one remembered off the last deploy
result. Claiming existence from a stale file is worse than claiming nothing, so a remembered value
is labelled as remembered and never reads as CONFIRMED. The guard on the row,
`ProbeMayNotOverwrite`, protects exactly two states: Running, because it has not finished, and
Confirmed, because a second probe learns nothing the first did not. Every other state is a resting
verdict that a fresh read is entitled to replace, which is the whole purpose of probing. A guard
that quietly grows a third state starts swallowing corrections, so the test checks that every probe
entry point consults the guard and that the guard names exactly those two.

A row stays CONFIRMING until its verdict is published. Clearing it when its own probe returns drops
the row back to UNCONFIRMED, which says nothing has been established while the answer is in hand.
Each `Mark*` ends the checking, and the join's `finally` covers rows that never got a verdict. A
step is confirmed where it ends, not only when the run does, and the confirmation is awaited rather
than fire-and-forget: the next step in a Deploy All may depend on this one, and a probe racing the
step after it reads a resource while something else changes it.

A failed step still records the facts it observed. Facts go in the outputs whether or not the step
succeeded; verdicts go in the summary and the succeeded flag. But the record is guarded on the
output set being non-empty, because `DeployResultFile` treats presence in that dictionary as "this
step produced a value this run", and an empty entry for an ordinary failure erases the values
carried forward for every key the step owns.

---

## decision-a-probe-reports-what-it-saw-and-never-guesses

A probe reports what it actually observed, and refusal, absence and uncertainty are three different answers.

 and.are different answers, and conflating them
is how a tab starts lying about a deployment. `Unknown` is not `Missing`. A 403 is not a 404: a read
that returns a boolean turns.into , and a poll built on
it spends its whole timeout waiting for something that was never going to be allowed. A probe asks
for the resource, or classifies the status, so absence and refusal reach the caller as different
things. A refusal is `Denied` and lands on `Error`, not on the badge a resource gets when nothing
has been adopted to check it against: one is waiting on a decision nobody has made, the other is an
access problem that will never resolve itself. Consult `ReadsAsDenial` only on a failed read,
because a healthy body can contain the word "denied" in a setting value.

`Present` is not `Exists`. `Exists` asserts both halves of CONFIRMED: read live from Azure, and
matching the manifest as it stands now. `Present` asserts only the first, and maps to READY. No
probe may return `Exists` off a resource merely coming back; it earns it by comparing against
declared intent, whether that is the manifest or a value that only exists at run time. A probe that
compares nothing badges a check that never happened. A transport failure is retried and is not a
verdict on the resource; a refusal, a 404 and a bad request are real answers and are not retried.

Every probe has a deadline and it is actually applied, linked to the caller's token, so a probe that
never returns reports that instead of leaving every row on CONFIRMING while the toolbar reads Idle.
The deadline is per step through `ProbeTimeout`, which defaults to thirty seconds; a step that needs
more says so in its own file. The badge carries its meaning in its word and its glyph, never in
colour alone, and a test holds every state to a distinct label and a distinct glyph.

---

## decision-a-stage-raises-rather-than-degrading

A stage that cannot do its job raises; it never returns a quieter, emptier version of its answer.

An enrichment that silently returned the original prompt when the graph refused a connection would be
indistinguishable, in the chat and in the transcript, from a prompt the graph genuinely had nothing
for. A score of all zeroes when the model was unreachable would read as an answer that scored zero.
Those want opposite responses from a person reading them, so Enrich raises an `EnrichFailure` that
names the step, Learn's scoring does the same, and the layer one out flattens it.

The same holds for what a fallback would have to invent. Keeping the whole neighbourhood was right when
selection only narrowed a block the model would have received anyway; it is wrong now that every fact
in the enriched prompt carries a sentence saying why it is there, because a fallback would have to make
up those sentences or ship facts without them. An empty prompt is a precondition and raises too.

The turn's entry points, `EnrichClient.EnrichBestEffortAsync` and `TurnRunner.RunBestEffortAsync`, are
the only places a failure becomes an outcome, and they record it rather than hiding it. Enrichment
failing carries on with the prompt the user typed; Submit failing costs the turn its answer, and the two channels want
to fail differently, so it returns an outcome instead of throwing. A cancelled turn is rethrown in
both, because recording a failure for a turn the person abandoned puts a fabricated one in the corpus.

---

## decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready

Before a desktop turn runs its memory stages it reads the store once (`print Ready = 1`). A
stopped cluster's host does not resolve (platform-a-stopped-data-explorer-cluster-does-not-resolve), so a turn that
finds it stopped waits on Prepare's footer line, asks Prepare to start it, and runs whole once the store answers; if it still
does not answer, the prompt goes back in the box. Analyze swallows its read failures and Enrich fails soft, so without
this a turn sent to a stopped cluster answered with no memory and looked like a normal turn. Prepare being ready is not
enough on its own: it was checked when the conversation started, and the cluster can stop overnight with the window
open. A failure that is not a stopped cluster goes ahead, because Prepare cannot fix it and the stages report it.

The store answering is the verdict, not Prepare. Prepare reads the cluster through ARM as the function app, and that
read can be refused (a 403 while its role assignment is missing or propagating) while the cluster runs and the
desktop's own query answers; the owner was once stopped with Analyze already warmed against the store. So a failed
Prepare is weighed against one read of the store before anyone is stopped: if the store answers, the failure goes to
Logs and one line in the chat footer and the turn or view goes ahead; only when the store does not answer is the
prompt held, with Prepare's sentence in the footer, after Prepare has been asked once more. Undo this and every role or ARM hiccup
on the function app blocks a desktop whose memory is working.

A view that reads Data Explorer waits on Prepare or on startup and says "not configured" only once startup has
finished and no query URI is recorded or found live. The stores are null until sign-in and the live deployment read
have finished, so a view read before then is waiting, not unconfigured.

---

## decision-an-analyze-row-is-a-search-or-a-line

### An Analyze row is a search or a line

**An Analyze row stays only if it becomes a search of the graph for a word, a name or an edge type,
or a line in the packed prompt.** There is no third thing a row may be, and there is no role for a
row that is neither. A row that fails the standard is removed, not labelled.

#### What happened

Analyze carried twenty-six rows. Eleven of them fed something. Fifteen were read, scored, drawn in
the table, drawn in the mini-graph, written into the Enrich query as comments — and then fed
nothing. They were marked `Dead` in the map, with a reason each, and carried for months on the
grounds that showing a reader what was computed is better than hiding it.

That reasoning is wrong in one specific way: a row nobody can act on costs a query every turn, costs
a reader the time to decide it does not matter, and teaches them to skip the table. Fifteen such
rows teach them to skip it entirely, at which point the eleven rows that do feed something are
hidden too — by noise rather than by concealment, but hidden.

#### What breaks if this is undone

- **The `Dead` role comes back, and with it the habit of answering.with
 a label instead of a deletion.** The map has four roles now — node term, relationship type,
 filter, pack insertion — and each names a thing the row becomes. A fifth role that names nothing
 is how fifteen rows accumulated.
- **The mini-graph stops being a picture of memory.** It drew Analyze rows, clauses and merge lines
 — the machinery — because that is what there was to draw once dead rows were part of the subject.
 It draws the returned subgraph now. A reinstated dead row has nowhere to go in that picture, which
 is the test working rather than the picture failing.
- **The speaker arm comes back by the side door.** `about` and `telling or asking` existed only to
 say whose edges to read. Neither searched for a word and neither wrote a line, so both went, and
 with them the only thing anchoring a search on the speaker. The relationship arm now searches its
 edge types across the whole graph. Re-adding a row whose output is re-anchors
 it without anyone deciding to.

#### What this is not

It is not a rule against computing something and showing it. The Analyze table still shows every
row it runs, and the Enrich query still carries a comment for every row that shaped it, including
the pack insertions that write no clause. The rule is about what earns a row, not about what earns
a comment.

---

## decision-authorship-is-projected-on-read

Node authorship is projected on the read paths, and unknown authorship is never drawn as the user.

A read that does not project authorship yields a blank, and that blank is the same blank a
genuinely unknown author produces, so the defect hides inside the value it corrupts and nothing
downstream can detect it. The projections are asserted, not trusted. A node Eve minted on her own
must not look like one the person established.

`GraphAuthorPalette` reduces the open author key space to four buckets: `user`, `assistant`,
`backfill` and `unknown`. A hue per distinct author would recolour the graph the first time a
second caller speaks. Backfill is its own bucket and is tested before author, because a backfilled
row also reads `Author=user` and only because a migration said so; folding it in would draw an
unwitnessed graph as witnessed. An empty author is `unknown` and is never `user`, since guessing
the person is the laundering this field exists to prevent. The fill and the legend are built from
the one `Swatches` array, because a legend that names the wrong colour is worse than none.

`assistant` has to be both writable and read. If the extraction contract's wording forbids
producing the only other value, every row reads `user` forever; if nothing reads the value at the
answer side, a qualified line reaches the model looking like a stated one. A field that cannot vary
and a field nothing reads fail alike, so fixing either alone leaves the other failing.

---

## decision-callers-sign-in-as-themselves

Every call is made as a person or as a managed identity, never as the application registration, which holds no secret.

The desktop calls the function app, Data Explorer, the Event Hub and Foundry as the person signed in, through the Azure
CLI's public client, which the registration pre-authorizes for its `user_impersonation` scope so no consent prompt is
needed. The Data Factory calls the function app as its own managed identity, asking for
`api://{clientId}/.default`. The function app admits a caller by
the `Functions.Invoke` app role on its token, assigned by Role Assignment rows to you and the factory, so a
second person is admitted by assigning them the role and their calls carry who they are.

The registration still exists because App Service authentication needs an API to validate tokens for: it names the
audience, the scope and the role, and nothing signs in as it. Signing in as it again would put a secret back on the
desktop, a secret the deploy must mint, store, rotate and prune, and every call would arrive as the
same anonymous application whoever made it.

---

## decision-spend-is-capped-upstream-not-by-process

Eve keeps no budget of her own; the cap on spend is the Anthropic account's spend limit, which
sits above every caller.

Enforcing a budget in Eve made fnGenerate read Costs before every model call, which added a second vault
secret, a Kusto credential and a dependency on the cluster to the one door every model call goes
through. Do not put a spend check back in fnGenerate; raise or lower the account limit instead.

---

## decision-costs-are-captured-by-the-factory-and-only-read-by-the-desktop

What Azure and Anthropic actually billed is captured once a day by `{prefix}pipeline_costs` in the Data Factory, into
`AzureCosts` and `AnthropicCosts`, and the desktop's Costs tab only reads those tables. The owner ruled on 2026-10-18 that
no cost capture runs in the desktop.

A capture in the desktop would run only on days the app was opened, would spend the tenant's Cost Management quota
(12 query units per 10 seconds, 600 an hour, shared by every caller in the tenant) on every refresh, and would need
Cost Management Reader and the Anthropic admin key on the person's machine. The factory already has an identity, a
schedule and a linked service to the database, so it holds the grants instead: Cost Management Reader on the resource
group, Key Vault Secrets User on the vault, and the database `ingestors` role it already had, which covers `.append`
on every table, so the cost tables need no table grant of their own. Adding one would only be a second place to keep.

The two branches, Azure and Anthropic, have no edge between them, so an unset admin key, a refused cost report or a
throttled query stops one and never the other; the run still reports Failed, so the failure is seen, except for an
unset admin key, which skips its branch and leaves the run Succeeded. Each branch
maps its response to rows in KQL over the JSON passed into the command as a dynamic literal, reading Cost
Management's column positions from `properties.columns` because the API orders them as it chooses. A branch whose
answer runs past one page (`properties.nextLink`, `has_more`) fails by name rather than appending part of a window,
because a partial day reads as a whole one. The trigger is created started, because a capture spends
one query a day and no model call; a trigger a person stopped stays stopped.

---

## decision-a-cost-capture-rereads-a-trailing-window-and-readers-take-the-latest

Every capture re-reads a trailing window of whole UTC days, a week by default, and appends all of it with its own
`CapturedAt`; nothing in `AzureCosts` or `AnthropicCosts` is ever updated or deleted. A reader takes, for each day
the whole of that day's latest capture, and must never sum across captures, which counts a day once per capture.

Azure's cost for a day arrives 8 to 72 hours late and the current month is an estimate restated until about five
days after it closes, so a capture that read only yesterday would freeze the first, lowest guess. Appending rather
than replacing keeps every restatement visible, and readers taking the latest makes the newest number win without a
`.set-or-replace`, which would need table admin. The window ends where today began, so a partial day is never
captured; a day's first figure is the day after. A day that fails to capture is read again by the next six runs.

`windowDays` widens a run, and `windowEndDaysAgo` moves its end back, so a person backfills in slices: a single
response must fit one Cost Management page and one Anthropic page of 31 days, and a Web activity's response is
capped at 4 MB. Taking the latest capture per day and key instead would leave a charge that a later capture no
longer returns, such as one restated to nothing, standing at its old value.

---

## decision-fnparse-gives-every-part-the-lexicons-hold

fnParse gives each word Tags, every Universal Dependencies part any loaded lexicon gives it through Lexicon, sorted, and nothing is chosen between them: no lexicon comes first and no part is the word's one part. Every reader asks whether the part it wants is among a word's Tags, by one test, QuestionWords.TagsInclude: parse_nouns, which Nodes, TranscriptEntities and Enrich read their nouns from, Edges' and fnFindTriples' verbs and nouns, fnFindCompounds' runs. TaggedBy says lexicon, excluded or none. Beside Tags, fnParse gives Leans, the content part Brown and the treebank count most for the word, empty where neither counts it; the noun rule, QuestionWords.IsNounKql, keeps a word only when Leans is empty or NOUN and the word has three letters or more, and the verb rule, IsVerbKql, asks the same of VERB, so "think", "just" and "going" are not nodes and "and", "to" and "is" label no edge. A contraction is one token, so "don't" leaves no "don". What it costs: a word some lexicon calls a noun and no corpus counts is still a node, and a word some dictionary lists as a noun for a sense no one uses ("a", the vitamin) would be the nearest noun to a verb. So Exclusions proposes every word any lexicon calls both a noun and a determiner, each his to exclude. A verb is never its own source or target, since a source sits before it and a target after. Choosing one part per word again, or letting a lexicon's order decide, undoes it.

---

## decision-the-footers-bar-is-the-one-place-for-progress

Anything still going on, a read, a test's query, a deploy, Prepare starting Data Explorer or startup waiting on sign-in, is said on the footer's bar and its line, through FooterProgress (the state: what runs, how far along when known, a recent failure, the log sink's trouble) and FooterProgressBarStyle, and nowhere else. A page's own line says its result or its failure only, and a run's verdict, such as the Test page's with its tick or cross, is said on the footer's line through ReportFooterResult or ReportFooterActivityFailure and nowhere on the page. The line says what is happening and never which page asked: "Building eve-functions…", not. After Words said the Data Explorer wait above its table, again in its test and on the footer. A new page reads through BeginFooterActivity and CompleteFooterActivity, or RunFooterActivityAsync, and through DataExplorerWaitLine and ReadFailureLine, which hand a waiting page an empty line; writing "Reading." or "Waiting." into a page's line brings the repetition back.


The footer is the app's progress and nothing else of the app's identity: the header holds Eve alone, the name and the build at its right, level with the bottom of the name, every page's controls being on its own bar, Chat's conversation id being its footer line, and the footer's colour says its state, the side bar's dark blue a shade lighter at rest, light blue while anything runs, green while a result is news, red while a failure or the log sink's trouble is, drawn as a rounded rectangle, corner 8 as the boxes are, in that state's colours from the state theme in Styles.xaml, a solid pastel fill, a stronger edge and dark text of the same hue, on the dark window, its text at one size throughout then, of a fill washed so thin the dark showed through,and. Anything new that says a state takes its colours from that theme, through StateTheme, as the footer and the running, done and failed badges do. Do not grow or bold the line to draw the eye; the colour does that. Deploy All's outcome is said the same way, as the footer's result or failure, so a clean deploy reads green; and the footer starts where the side bar ends. Who is signed in, the conversation's id, Copy Conversation and New Conversation are Chat's and sit in Chat's header, not the footer; every page is drawn in one canvas, CanvasFrame, 12 from the header, the side bar's boxes and the window's right, with their corner of 8, and the footer is that canvas's width, 12 below it, so the side bar, the canvas and the footer sit on one grid.

---

## decision-buttons-left-filters-right

Every page's top bar is one PageBar: what acts (buttons and toggles; Auto refresh is a choice in Refresh's arrow, as Parallel and Serial are in Re-Run's, through StandardButtons.WithChoices or the same two buttons in markup) from the left edge in markup order, and what narrows what is shown to the right edge: each FilterField, and anything marked PageBar.AtRight, which is a search with its button, a filter's label, a check box that shows or hides rows (Questions' Contested, Conversation's Packed), Deploy's tenant and subscription, and Evaluation's run and question. A page with nothing that acts, such as Conversation or Words, has only a right side. When the two meet, the right side is pushed off the edge, never drawn over a button. The buttons stand most important first and Refresh last: Evaluation reads Re-Run, Cancel, Delete, Edit, Report, Refresh, and Deploy reads Deploy, then Confirm.A bar is one line: its buttons sit in a horizontal StackPanel, never a WrapPanel, because a wrapped second line is taller than the bar and is drawn cut off top and bottom, as Evaluation's were on build 1.2026.1123.703. A bar holds no status: a page's line, what it read or why it failed, is its footer line, through SetFooterPageLine, kept while another page is shown. This replaces the standard of 2026-11-14, status at the left and the filter then the buttons at the right; a bar laid out by hand in a Grid or StackPanel brings back the drift between pages that the one class ended.

---

## decision-enrich-calls-fnpack

Since 1.2026.1127.1222 fnEnrich no longer calls fnPack; it reads recall's pieces itself and ranks with RankTurns (decision-orchestration-lives-in-the-function-app). PackFunction keeps only the settings' lets fnEnrich reads, the names the rows carry and fnPack's name for the drop. Writing the ranking back into a Data Explorer function brings back a second copy that drifts from the one turns use.
---

## decision-recall-is-by-each-noun-vector

A past turn is found by the prompt's nouns, each embedded on its own, never by the whole prompt's vector and never by matching the words: query_transcript scores every turn of the users by each noun's vector against its prompt and response, the response weighed by the Eve weight, and against its own nouns and places (decision-recall-scores-a-pile-of-pairs), and RankTurns packs what clears the bar. The whole prompt's vector mixes what the question asks with how it asks it, so.was as close to any question about names as to the dog. fnParse(prompt, "nouns") keeps a noun or a name no lexicon also calls a word of grammar (an auxiliary, determiner, pronoun, preposition, conjunction or particle), so "has", "to", "is" and "my" are never embedded, though the graph's own nouns are left as the stop list makes them. A prompt with no noun recalls nothing. A single word's vector sits further from a sentence's than a sentence's does, so a bar set for whole prompts may pack less; Similarity on Enrich Settings is the setting to lower. Bringing back the keyword lane or the recall method brings back two ways of choosing that disagree about why a turn was packed.

---

## decision-chat-shows-what-enrich-ran

**Retired in 1.2026.1204.1541, with the Chat page**: what a chat is shown of enrich_prompt is now decision-enrich-prompt-is-the-one-enrichment's. What follows is kept as the record of what it was.

Enrich is seen in one place, Chat's prompt bubble, expanded, for the turn it ran; there is no page of its own. The bubble draws what the turn's Enrich returned, never a copy of it, so what is shown is what ran.

The first row is Inputs, the user, channel, prompt length and each setting a pill, each label centred on its pills. Then a row for each step of the design as the owner laid it out (EnrichTest.Design), there from the moment the turn is sent, drawn as Deploy draws its steps: its name and what it found on one line, and its badge (waiting, running, failed, or SUCCEEDED with the function its work ran in and that step's seconds, as SUCCEEDED (fnPack) 0.9 s) hanging off the row's bottom-right corner. Instructions, Parse with Embed inside it, Query Transcripts and Metadata start together under one bracket, all at one indent; Parse's header says its Words and Locations apart. Pack and Package are one row below, Packed Prompt.

The row pressed opens its function's own answer inside it: the instructions the turn packed, a pill each that expands to the whole instruction; Parse's Words and Locations, a line of pills each, starting under Parse's name, a word's pill expanding to what the lexicons call it and its vector, a place's to what holds it and its vector; the turns query_transcript found, closest first and only as many as Packed Turns allows; Metadata's when and people as pills; and under Packed Prompt, the prompt fnGenerate received, whole, its Markdown drawn, then what the Transcript and the Graph received for that turn, then the turns Pack weighed. A turn's row lands some seconds after it is sent, through the Event Hub, so Packed Prompt pressed at once can say it has not landed yet. A turn the cap cut shows as Not Picked, since it was not packed.

There is one drawing, carried to the bubble expanded last; a bubble expanded before it collapses, and each bubble keeps the row last pressed in it. Chat runs as any user with a memory, chosen from the user button in the prompt box, so a trial user's memory is asked as a real turn; Run's Chat button opens a new conversation as the question's trial user, chosen in advance, with the question typed and not sent. Instructions are added, edited and deleted on Enrich's Instructions page, not in the bubble. fnEnrich answers once, so every badge moves together until it streams its steps. Bringing back a page that runs Enrich apart from a turn brings back two drawings that can disagree.

---

## decision-a-turns-cost-is-its-model-cost

The Cost line under a chat turn's Deliver is the answering model's cost only, "model $0.0118", or "model unpriced" when no rate is known. Azure costs the same whether or not a turn is asked, so it cancels out of any turn-against-turn or configuration-against-configuration comparison, and a share of it per turn only fell as turns grew. Azure's bill stays on the Costs page, read from what Azure Cost Management reports. Do not bring a per-turn Azure share back to the line: it read seven days of cost and turns every hour to print a figure that separated nothing, and said "Azure unknown" whenever that read failed.

---

## decision-the-manifest-declares-which-channel-a-resources-cost-belongs-to

Every resource in deploy-manifest.json declares `costTieOff`: `desktop` or `shared`. A turn carries its own
channel's resources, split over that channel's turns, plus the shared resources split over every turn. The desktop
is the only channel, so every turn carries both, and every resource declares `shared` today. `telephone` is refused as
a misspelling would be: the phone's resources no longer exist, and AzureCosts was cleared on 2026-10-30, with build
1.2026.1030.1747, and starts fresh from there. AzureCosts is matched
to the manifest by ResourceId (a child path rolls up to its parent). The owner ruled on 2026-10-19 that a resource not in
the manifest is not part of a turn's cost: a deprecated resource such as Fabric must not exist in the manifest, so
whatever it still bills is not Eve's turns' doing. A ResourceId no manifest resource claims therefore has no tie-off
and is in no turn's share; it is still
listed on By resource as not in the manifest, and still counted in the month's spend, so the money stays visible. This
also leaves Microsoft Defender plan charges, set by tenant policy and declared nowhere, out of every turn. Undoing it
puts any leftover or tenant-wide spend back into each turn, where it reads as Eve getting dearer. A manifest that
cannot be read ties nothing, so the share is unknown rather than $0. All the views read the same tie-offs through
CostAnalysis, so they agree; a new resource without a tie-off fails the manifest test.

The earlier split by meter (Azure Speech and Toll Free Calls to phone turns, a hard-coded list of every-turn meters,
the rest fixed) is gone. It cannot be declared per resource, because one resource can carry meters of both kinds, as
the Communication Services resource did with the number's rent and the call minutes. If fixed-against-growing is wanted
again, it needs a per-meter declaration under the resource, not a second resource field.

---

## decision-the-admin-key-is-read-by-the-pipeline-at-run-time

The Anthropic admin key lives only in Key Vault as `eve-anthropic-admin-key`, and the costs pipeline reads it at the
start of each run: a Web activity asks the vault for it as the factory's managed identity, with secure output, and
the cost report call takes it in its `x-api-key` header with secure input.

An admin key can manage the whole Anthropic organization, not only read its costs, so where it can be read matters
more than for the API key. A key written into the pipeline definition or passed as a pipeline parameter is readable
by anyone who can read the factory, and turning off secure output or secure input prints it in the run history of
every run. Reading it at run time also means a rotated key is used by the next run with no deploy.

It is optional. Unset, the Anthropic Admin Key row says so and is not a failed deploy, the Azure branch still runs,
and the Anthropic branch is skipped naming the row; the deploy proves the pipeline by its Azure branch until the key is
set. An unset optional key skips its branch and the run succeeds: a key read that fails ends in the no-op `Skip
Anthropic costs without an admin key`, hung on the branch's last activity's Skipped edge, because Data Factory judges
a run by its leaves and a Fail there marked every daily run Failed. A failure after the key was read still fails the
run. The skip cannot tell a missing secret from a refused read, so it records Key Vault's message in the run.

The factory's Key Vault Secrets User is granted on the vault, not the secret, because a role cannot be scoped
to a secret that does not exist yet; it can therefore read `eve-anthropic-key` too, and nothing it runs does.

---

## decision-the-log-filter-matches-deploy-on-its-current-spelling

The Logs filter matches Deploy rows only on their current Type spelling. The old spelling was `app`,
and matching it would let back in thousands of old desktop INFO rows; the Deploy rows written before
the rename staying hidden is the cheaper loss.

Level is compared without regard to case, because four writers spelled it differently.

---

## decision-the-substance-query-scores-phrases-first-through-leftouter-joins

Substance was retired on 2026-11-21 with personalPossessive. AnalyzeHeuristics.All reads neither, so neither row runs, and this query is kept for the content-words work rather than deleted. A saved version would not bring it back: its Configure pane is gone too.

The substance query joins its entries from HeuristicEntries; none is typed into the query text.
Phrases are matched first, and every word inside a matched phrase scores 0. Both sides go through the
same `extract_all`, so words with apostrophes match.

The joins must stay leftouter. An inner join turns a sentence with no phrase match into a score of 0
instead of 100 percent.

---

## decision-analyze-filter-rows-are-merged-in-one-place

Every filter row must vote to shut the gate, and each threshold lives in its heuristic's version row.

A heuristic renamed in a way that reverses its direction gets a new Id: `smalltalk` shut the gate at
or above its threshold while `substance` shuts it at or below, so carrying the threshold across would
invert the gate with nothing to say so.

---

## decision-retired-model-deployments-are-named-and-deleted

A retired model deployment is deleted on every run, because it is still an endpoint anyone with access
can call and bill. Retired deployments are listed by name, never inferred, so a deployment a person
made by hand is never deleted. The Foundry account itself stays, for the embedding deployment. None is listed now:
gpt-5.4-mini read "already gone" on every Deploy All, so Housekeeping 6 took the deleting code out with it, and the next
deployment retired needs it written again.

---

## decision-the-cluster-runs-on-one-dev-node

Eve's Data Explorer cluster is one Dev(No SLA)_Standard_E2a_v4 node in the Basic tier. A dev cluster carries no Data
Explorer markup and runs one engine node and one data management node, where the smallest production cluster runs
two of each and pays markup on every engine core.

The production size cost about $9 a day in its first three days, about a third of it markup, and one person's Eve
does not need the SLA or the redundancy. The trade is real:
a dev cluster has no SLA, cannot scale out, and a node failure is an outage until Azure replaces it. Moving back is
the same in-place SKU change in the other direction.

---

## decision-the-deploy-manifest-declares-every-row

`deploy-manifest.json` is the one inventory of what Eve deploys: every Deploy row with its id, title, parent, resource type, description and edges, every resource's checked settings, and every grant. The Deploy tab is built from it.

`DeployStepCatalog.Build` walks the manifest's `steps` in order and asks only one question of the code: which class does this row's work; `eve-deploy all` and `eve-deploy person` both build their rows from it. A row marked `instance` runs its class against the instance GitHub deploys through `DeployInstanceStep`, and one marked `needsPerson` is left by a headless run to the desktop. `ManifestDeployStep` wraps that class and answers the title, resource type, description, AlsoRequires and RequiredBy from the manifest, so a step class holds no copy of them. A `generate` entry stands for rows built from data (each table, each function, each model), whose metadata is their own; a `roleAssignment` entry is run by `DeployRoleAssignment`. A row the manifest declares with no class behind it, a class answering to a different id, or a generator nobody builds stops the tab from loading rather than drawing a partial tree.

Putting a title or an edge back into a class makes two declarations of the same row, and the one the tab shows would not be the one anybody reads.

---

## decision-every-grant-is-a-role-assignment-row

Every permission the deploy grants is a row named , one per grantee and resource, and its grants are declared in the manifest under that row's id.

A grant folded into a resource step hides behind that resource's green row, and a grant split across steps cannot be
read in one place. So `DeployRoleAssignment` is one class driven by the manifest: `grantedBy` names the row, and the
row reads every declared grant on its plane (ARM role assignments, Kusto database and table roles, Data Explorer
cluster principals, Entra app roles), writes only what is absent, and reads back. Re-running a row changes nothing.

---

## decision-costs-store-tokens-and-money-is-derived-on-read

The corpus stores token counts, never money, and dollars are derived when they are read.

A dollar figure written into a row is an opinion about a price list, frozen at the moment of the
write, and an opinion written into ten thousand rows cannot be corrected. Token counts are a
measurement and never change. So `Costs` has no cost column, at call grain: one row per model API
call, not per turn, not per arm, not per session. The grain can always be coarsened on read and can
never be refined, and is the only question a cost record is kept to answer.

`Rates` is filled by the Model Rates deploy row and only ever appended to. Each model in the
manifest's `models` has a price in force: Configure's Models group value if it was edited,
otherwise the declared list price, with its source URL and the date it was read. Its `EffectiveFrom`
is that price's Last updated, the moment it was edited or the declared `effectiveFrom`. The row
appends a model's price only when the latest live row for that model has different prices, and never
updates or deletes, because a price is a property of a model at a time and a call is priced at the
rate in force when it ran. Edit a row in place and last month's total changes because this month's
price did, with nothing in the record to say why. A price change is therefore a new row with a new
`EffectiveFrom`, which editing the price in Configure stamps; changing a declared price in the
manifest without a new `effectiveFrom` shows as a difference the row will not write over. A live row
for a model the catalog no longer names stays, so a retired model's past calls stay priced. What the
bill depends on that the four columns cannot hold, such as Haiku 5.5's long-prompt tier, the 1-hour
cache write, the batch discount and the US-only multiplier, is listed per model in the manifest
rather than guessed at in code.

An unknown cost is not zero. A call with no applicable rate renders as a dash, never as `$0.00`,
because a column of zeros reads as free calls while under-reporting everything. The rate resolution
in `completion.py` duplicates `CostRate.Resolve` on purpose, because that file runs in Fabric and
cannot reference the C#. Keep the two in agreement and keep their tests driving the same cases.

---

## decision-every-run-audits-governance-beside-the-tests

Every Run, after the suite, audits what eve holds herself to beyond working code, and writes one Logs row of type test for each category, INFO when clean and ERROR naming where when not. The categories: Packages, what NuGet's advisories hold against every project's packages, transitive ones included (PackageAudit); Privacy, any value appsettings.local.json holds, the tenant, subscription, people's addresses and names, and any address that is not a placeholder; Secrets, keys and tokens by their known shapes, a line that names itself a stand-in excepted; Attribution, a dated note of who said what; and Language, words not fit to publish (GovernanceAudit).

It is an audit, not a test, so the rule against source-text assertions stands: no test reads a source file, and the audit reads every tracked file only to report, never to pass or fail the suite, so a new advisory or a slip in a document shows without stopping a deploy. What is private is learned from the local settings file, the one place it may live, so the audit knows the real values without anyone writing them down again. The corpus lexicons are skipped, since they are strangers' words; the archive is a private repository of its own and never read here. These rows are the evidence that eve's guardrails are checked every time, not once.

## decision-github-writes-its-open-pull-requests-to-logs

In Flight shows the pull requests open on GitHub and each one's build and test, but the function app holds no GitHub credential and a web page reaches eve through MCP alone. So GitHub tells eve: the workflow pull requests to logs runs whenever build and test or deploy eve finishes, lists the open pull requests with their head commit's build and test, and eve-deploy's pull-requests writes them as one Logs row of Type test, "Pull requests open | #481 build and test passed: Title | …", or "Pull requests open: none". In Flight reads the newest such row through get_logs. One row is the whole list, so a pull request merged or closed drops out with the next row rather than needing a row of its own to say so; a title's bar is written as a slash, since the page splits the row on bars.

The workflow is triggered by workflow_run because that event runs main's copy of the file as main, so it signs in through main's federated credential whatever branch's run finished; a pull_request trigger would sign in as a pull request, which no credential trusts. Giving the function app a GitHub token instead would put a credential that can act on the repository in Azure for the sake of a read.

## decision-declared-values-live-in-the-local-settings-file

Declared deployment values are read from the tracked `appsettings.json` with the untracked `appsettings.local.json` beside it laid over it, and are written only to the local file. Discovered values live in `eve-deploy.result.json`.

The declared set is `tenantId`, `subscriptionId`, `foundryTenantId`, `storageAccountName` and `overrides`, with the people beside them: `administrators`, `eveUsers`, `apiManagementPublisherName` and `apiManagementPublisherEmail`. The tenant, the subscription and the people identify one person's Azure, so they are never tracked: a fresh clone types them on Deploy, which writes them to the local file. `storageAccountName` and `overrides` may sit in the tracked file as defaults, and a value in the local file wins. Writing the merged view back would copy the tracked file's prefixes into the local one, so a write touches only the local file's own keys. `DeployState` routes those keys through `DeclaredSettings` and writes only discovered deployment output to the state record; undoing that split puts person-declared choices back in the volatile deploy record. `DeployState.HomePath` still finds the repository by the tracked file, so a missing local file never moves the deployment record.

`clientSecret` is never written anywhere: the desktop calls everything as the signed-in person, so no secret is needed. `SaveApplicationRegistration` saves `AZURE_TENANT_ID` and `MAAS_FUNCTION_APP_CLIENT_ID` in the Windows user profile and removes any `AZURE_CLIENT_ID` or `AZURE_CLIENT_SECRET` an older build left there, because Azure.Identity reads `AZURE_CLIENT_ID` as the client to sign in as, and `DeployState` refuses a composer that puts `clientSecret` in the discovered section.

`clientId`, `appUserId` and `appUserDisplayName` were removed from the declared set because the code does not read the tracked blank values as their home. `clientId` is saved and read as `MAAS_FUNCTION_APP_CLIENT_ID` in the Windows user profile, and the app user fields come from the signed-in account. Leaving blank tracked keys made the file look authoritative for values the app did not use.

A test run cannot reach the tracked file through `DeclaredSettings.Load` or `DeclaredSettings.Update`. Tests must use `LoadFrom` and `UpdateSnapshot` with an explicit test file, because the repository's settings files are shared with the real app and one careless test already proved it could write there.

---

## decision-dissection-is-pure-kql

### Dissection is pure KQL

**Superseded detail (2026-10-13):** Analyze's relationship-vocabulary query against `ResolvedEdges` was removed with the legacy graph reader. Analyze's existing `when` lines remain; Enrich no longer searches that graph.

**The decision.** `evefunction_dissect(prompt, saidAt, timeZone)` in `eveeventhouse` reads a sentence with nothing but
KQL: no model, no embedding, no vector, no Python plugin. It remains a separate KQL stage; its old relationship-vocabulary findings no longer drive Enrich.

**It returns one row per technique, not one wide row.** Each question it answers gets its own row, so
adding a technique is one more property bag rather than another column every caller has to learn. Each row
carries its own `How`, `Matched`, `Score` and `Rank` within its question, so a technique can be ranked
against the others answering the same question, and a weak technique can be measured and dropped without
touching the rest. The one wide row it replaced could say only what it concluded, never how well.

**The rows are a pivot, not a union.** Every finding is worked out in a single pass over the sentence and
fanned into rows once, because a union leg per technique re-parsed the sentence once each and took 6.5
seconds where one pass takes 0.7: see `_history/platform-materialize-does-not-cache-a-print-rooted-expression.md`.
The output shape is unchanged, and a new technique is still one self-contained addition.

**Search takes many findings; the reader sees few.** The function deliberately pulls more than is right for
a reader, because recall is what the graph lookup needs. Feeding the lookup only the top finding per
question cost two of eight cases found on the owner's twenty. The screen shows the best one or two per question
and says how many more went to search.

**Why it is not a model call.** Two spikes measured the alternative. Step one
(`_history/ARCHIVE-2026-10.md#2026-10-06-spike-what-does-this-prompt-mean`) found that plain KQL gets most of what
Enrich's Haiku "Identify" call got from a prompt before it was removed, in about 0.4 seconds against 10 to 20, and gets three
things Haiku does not return at all: when the thing happens as a real date, who the sentence is about,
and whether it is telling or asking. A step that is a thousand times cheaper, twenty times faster,
answers the same question and cannot fail the turn is not an approximation of the model call; it is a
different stage that happens to overlap it.

**What breaks if it is undone.** Making `evefunction_dissect` a model call puts a paid, slow, non-deterministic step in
front of every turn. Moving it out of the Eventhouse and into the desktop takes it away
from every future channel, each of which would then have to reimplement it; the
Eventhouse is the one place all of them already reach.

**Where it stops, and why that is not a bug to patch.** Pure KQL cannot tell a name from a nonsense token
(`Asdf qwerty.` yields a person called Asdf), cannot tell a course code from a person (`CS101`), does not
read tense, and decides person-or-place from a preposition in front of a capitalised word rather than
from any knowledge of the world. A sentence with `my` in it is about the speaker even when its subject is
someone else. These are the limits of reading words without meaning them, and each one is the price of
the step costing nothing. Do not add a model call to fix one of them: that trades the whole reason the
step exists for a single sentence.

**The ambiguities it resolves by fiat, which are written down because English does not settle them.**
"Next Friday" is the first Friday strictly after the day it was said. A date with no year is the nearest
one in either direction, not this year. "Tonight" is 20:00, "this evening" 19:00, "this morning" 09:00,
"this afternoon" 14:00, noon 12:00; anything else is midnight. A named day outranks a bare relative word,
and an explicit date outranks both, so.happens on the
Friday. A day name that disagrees with its date is not corrected — both are reported and the disagreement
is named.

**Relationship words come from the graph, not from a list here.** The everyday words in a prompt (my,
have, own, live, work, go to) are mapped onto the edge types `ResolvedEdges` actually holds, matched on
the edge type's first word. A vocabulary written into the function would go stale the first time the
graph learned a new kind of edge.

---

## decision-enrich-runs-once-before-every-arm

Enrich is awaited once per turn before any arm runs, and there is no second implementation of it anywhere.

The interface diagram puts Enrich ahead of the answer and gives the answer the enriched prompt, so
the turn awaits it before any arm is entered rather than starting it alongside them. An enrichment
that arrives after the arm it was meant to inform is an enrichment nothing used. Both arms read the
one enrichment; a second call would identify the parts again, at a second cost, with no guarantee of
agreeing.

An arm started before the enrichment lands answers from no memory at all. Running Enrich beside
the arm and collecting it later buys the row its identified parts and buys the answer nothing,
which is the arrangement that was reversed.

When Enrich does not answer, the turn records no interpretation and carries on with the prompt as
typed. There is no fallback enricher, because one would make every turn's enrichment depend on which
side happened to answer.

---

## decision-data-explorer-names-and-escaping-are-declared-once

Every table name and every piece of Kusto escaping is declared in one place, and nothing builds
either by hand.

Table names are `const` values in `EveTables`. A misspelt table in a write path fails loudly, but
in a read path it returns a count of zero from a query that succeeded, which reads as a healthy idle
system. A gate counting a table nobody writes to never trips, and an anti-join against the wrong
table re-extracts the whole corpus. `EveTables.DesktopReads` exists so the App panel is not
assembled by hand and left silently incomplete.

Every string literal, in a query, a predicate or a `.set-or-append` row, is `KustoText.Quote`: one
double-quoted form with backslash escapes, and no value reaches a query through a quote a caller wrote; a fixed word of the code, a role or a status, may still be written into the query's text. Private copies agree
with each other, which is what makes them dangerous: a fix lands in one and the rest stay on the old
behaviour.
removal of that formatting?"; there were three (KustoText's doubled single quote, KustoRowRenderer.Text and
a JSON serializer on Transcript's search), and the first was wrong, see
incident-a-doubled-quote-drops-the-apostrophe. Nothing removes the formatting: Kusto returns values plain.

`KustoScriptSplitter` tracks string literals, because a docstring line that begins with `.` or `//`
would otherwise be cut into unterminated commands. The tables and functions Data Explorer's rows are
built from are read out of the embedded `.kql` by `GraphSchemaScript`, so the list is held once and a
probe's subject cannot drift from the script.

---

## decision-data-explorer-names-follow-microsofts-capitalized-form

Every Data Explorer table and column name starts with a capital letter and joins its words without
separators: `Nodes`, `Edges`, `NodeId`, `TranscriptId`, `Created`. The owner ruled it on 2026-10-15,
taking Microsoft's own lean from the Kusto entity-names page, which recommends a leading capital so
a name never collides with a keyword. Underscores are allowed but not used; dashes are not used at
all, because a dashed name has to be quoted as `['name-like-this']` everywhere it is read.

Kusto names are case-sensitive, so `nodes` and `Nodes` are two tables. That is why the move from the
lowercase graph tables is a migration in the Graph Schema step and not a `.create-merge`: a
create-merge of `Nodes` beside a live `nodes` makes an empty second table, and every reader then
reports a healthy graph with nothing in it. The migration refuses to run when both names exist,
renames one column at a time so a run stopped part way resumes, drops only the derived Nodes
view, and checks each table's row count before and after.

A table the transcript turn is joined to calls that column `TranscriptId` on both sides of the join.
Values written by the platform itself, such as the activity names in `Logs`, are row values and keep the
spelling they were written with.

---

## decision-every-dissect-row-is-its-own-query

Each Dissect result row is assembled as its own KQL query from named steps, not by calling a monolithic stored function.

The old `Dissect` and `Dissection` stored functions made every finding arrive from one body of KQL. That was fast to call but hard to prove: one row could not be run on its own, a reader had to search far above the row to learn where a value came from, and retiring the stored functions would have moved the only readable copy out of source. The current source keeps each step in `DissectionSteps`, renders only the steps a row needs, and sends the whole query text for that row.

Dependencies are read from the step text after string and regex literals are stripped. A hand-maintained dependency list would be a second version of the same claim and would drift from the KQL the row actually runs.

Undoing this puts Dissect back behind a shared stored function body, so a changed row cannot be reviewed, tested or quoted as the exact KQL Eve ran.

---

## decision-every-embedding-is-made-in-the-function-app

Every vector Eve stores or searches comes from `text-embedding-3-large` on `evefoundry`, so any two can be compared,
and every one is made in the function app by `embed_text`: one class that calls the model directly as the app's identity,
takes a list of texts and returns a vector or a reason for each. It is private, with no route and no MCP tool. The owner,
2026-12-01.

A turn is embedded off the hub, by embed_turn: send_event puts the turn there, embed_turn reads it on its own consumer group,
embed_text gives the prompt and the response their vectors, and the Transcripts row goes to the hub, where Transcripts' update
policy only types it (decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub). Enrich embeds the prompt and the words
EntityVectors does not hold with embed_text, before recall.

A turn's nouns and places are still found in Data Explorer, by TranscriptEntities' policy as the row lands; their vectors are
made by `embed_entity_vectors`, a function app function on `functions/embed_entity_vectors/invoke`, which reads the texts
EntityVectors lacks for the turns or user it is given, embeds them with embed_text, and sends each as an `entityvector` record,
which EntityVectors' policy, `route_entity_vectors`, only types. A live turn's embed_turn starts it after the row is sent without
waiting, and it waits up to a minute for the turn to land; a trial's copy runs it once, for the question's user, when the whole
history has landed and before the question is asked, so a question is never scored on vectors its history lacks. The same route
fills a backlog when called with neither turns nor user.

Data Explorer cannot embed as a row lands, because an update policy may not call out (platform-an-update-policy-cannot-call-out);
`fnEmbed`, the cluster's own embedding function, is called by nothing once EntityVectors' policy stopped calling it, and waits
on the owner's word to be retired with its callout policy, its managed identity policy and the cluster's role on the account.

Changing the model makes every stored vector incomparable with every new one, so a model change is a re-embed of
every row, not a one-line edit.

**Superseded in part**: by `decision-recall-is-moving-to-four-lanes-built-when-first-used`, built 2026-12-05; where the two differ, that section is true of the code.

---

## platform-a-jobs-hub-delivers-a-long-job-again-while-it-runs

An Event Hub trigger checkpoints a message only when its function returns, and a long step holds its message for many minutes, so when the function app scales and the hub's partitions are handed between hosts, the new owner reads from the last checkpoint and runs the same job again while the first is still running. Seen on 2026-12-11: every import_benchmark job ran twice, two to four minutes apart; LongMemEval S's two runs each dropped and refilled the set's staging table under the other and both failed, and Oracle was staged twice at once. A step therefore takes a claim on its set or lexicon before it starts, a sixty-second lease on a blob under claims/ in its container, renewed every twenty seconds while it runs (IDownloadStore.TryClaimAsync); a delivery that finds the claim held writes that a step is running and ends, so its message is checkpointed. Download, import and stage of one set share one claim, since each reads what the one before wrote.

**Breaks if undone.** Any step longer than a partition hand-off runs twice at once, and two imports of one set destroy each other's staging table. A host cut off mid-step holds its claim for at most a minute.

---

## platform-an-update-policy-cannot-call-out

Data Explorer refuses an update policy whose query calls out: a plugin such as `ai_embeddings`, which fnEmbed invokes, fails it with
UpdatePolicy_CalloutProhibited, and the whole batch the policy was given is refused
with it, not only the row that needed the call. The same call runs in an ordinary query or command. Nothing in a test sees this, since
only the cluster applies it: `.show ingestion failures` does, and Deploy's Event Hub probe counts the day's failures. Found 2026-12-01, 113
turns refused in a day.

---

## decision-every-turn-records-its-timings

Every Transcripts row carries `Payload.Timings`: `PromptToAnswerMs` and a list of spans, each a Stage, a Step,
a StartMs and an Ms, on one clock that starts when the prompt is complete. The owner asked for it on 2026-10-16, for
tracking progress and for the dissertation: the desktop starts it at submit and stops `PromptToAnswerMs` when the
answer is on screen.

Spans carry a start as well as a length because work now overlaps, and a list of durations would add up to more
than the turn took and hide the saving. Enrich's steps come from Enrich's own clock and are placed from where the
call began; the part of the call outside the function, sign-in, transport and the log write, is a span of its
own named , so the hop is measured rather than spread across the steps. Transcribe adds
its response embed with no start, because it runs after the channel's clock has stopped; a turn send_event
sent carries none, since Claude times nothing and Data Explorer embeds it offline, on no clock. The desktop also records
the wait for its Raw and Transcript comparison arms and its price read, both before Deliver, so `PromptToAnswerMs`
has no unexplained gap. Phone rows recorded before
2026-10-30 carry a Synthesize span before her first word, so a comparison against them reads Synthesize and Deliver
together. A name in the list is a contract
that a chart reads, so a stage is renamed by adding the new name and keeping the old one readable.

---

## decision-the-data-explorer-row-confirms-every-point-it-sets

The Azure Data Explorer row builds `evedataexplorer` and `evedatabase` from the definitions in this repository and
copies nothing from anywhere else, so its row depends only on the resource group and the application registration
and starts with the first rows of Deploy All. Its size is decision-the-cluster-runs-on-one-dev-node.

Its confirmation reads back every point the row sets, so a green row means the whole cluster is as declared, not
that it exists. The cluster's settings are declared in deploy-manifest.json; the principals and the database's
retention are read from the ARM template itself, so the template stays the one declaration of them. A stopped
cluster reads as Differs and Deploy starts it, because auto-stop parks an idle cluster and an ARM deployment does
not wake it. The ARM deployment keeps one stable name, so a re-run replaces its record rather than adding one.

What breaks if undone: a confirmation that checks only that the cluster exists reads green over a cluster whose
principals or retention drifted, and a deployment named per run fills the resource group's history with copies.

---

## decision-every-kusto-call-goes-to-azure-data-explorer

On 2026-10-17 Compare showed Azure Data Explorer at parity or better on every workload, and the owner ruled to move
the Kusto work there and get ready to retire Fabric. Every Kusto reader and writer now addresses `evedatabase`
on `evedataexplorer`: the desktop through `GetKustoQueryUri`, which reads only `dataExplorerQueryUri`; Enrich
and fnGenerate through the function app's
`MAAS_KUSTO_QUERY_URI` and `MAAS_KUSTO_DATABASE`; the pipelines through the Data Factory's
`{prefix}linkedservice_dataexplorer`; and every grant step through
`DataExplorerDatabase.LocateAsync`. The Eventhouse is left standing and nothing is deleted.

The Eventstream cannot follow: its destinations are the Eventhouse, a Lakehouse, a custom endpoint, a notebook,
a derived stream and Activator, with no outside Azure Data Explorer cluster. It is replaced by an Event Hub; see
decision-records-reach-data-explorer-through-an-event-hub. Undoing
this means pointing every one of those callers back, not one setting; there is no fallback to the Eventhouse,
because a silent fallback would make a half-moved state look whole.

---

## decision-a-deploy-row-shows-under-everything-it-needs

A Deploy row is drawn under its tree parent and mirrored, drawn lighter, under every other row it needs, as an
email shows under each of its categories; the owner asked for it on 2026-10-17. The dependency graph is a web and the
tree is one path through it, so a row nested in one place hid what else it waited. A mirror is the same row,
so its badges, detail and tick are the same everywhere and Deploy All still runs it once. A mirror has nothing
drawn under it: the row is opened in its own place, which keeps the list finite.

Each row carries one badge, its own State, which never stands in for anything else. A second Children badge, summing
up everything drawn under the row, was removed on 2026-10-21 at the owner's word once the tree opened fully expanded, because
the rows themselves are on screen. A collapsed row still cannot hide a failure: its badge shows the worst state beneath it.

The type name is a link that opens the row's detail, in place of the separate chevron. Rows are plain white, without
alternating bands. What a person collapses or
expands is kept by step id in DeployTreeCollapseChoices, held by the window, so a reseed that builds new rows keeps it until
the app restarts; Expand and Collapse set every row. Making the rows hold their own expanded state again loses it on the
next reseed.

---

## decision-a-row-waiting-on-configure-reads-configuration-pending

A Deploy row that cannot proceed until a person sets a value on Configure answers
`DeployStepPresence.AwaitingConfiguration`, and its badge reads CONFIGURATION PENDING whatever the setting is; the
comment names the setting and the Configure group that holds it, the group's label read from ConfigureGroups. No
row uses it yet; the owner keeps it for rows to come, and its tests drive a stand-in step. Answering NOT PROVEN
with a pending phrase instead puts the reason back in the badge and makes each such row word it differently. A row
waiting on work done outside the app, such as a key added to the vault, keeps its
own badge, because Configure is not where its remedy is. CONFIGURATION PENDING is not a success: the row stays
ticked after a run and its dependents do not count it as done.

---

## platform-an-arm-database-script-takes-only-create-and-alter

A Microsoft.Kusto/clusters/databases/scripts resource refuses its whole script, before running any of it, when a command starts with anything but.create,create-or-alter,create-merge,alter,alter-merge,enable,add or let; ARM answers ScriptContainsUnsupportedCommand with the lines. The first Deploy All of 1.2026.1127.749 failed so on every.set-or-append seed,drop and.rename. Those go to the cluster as commands of their own, and DataExplorerSchemaScript.RunsInItsRow sends them to their rows; putting one back in the script fails the whole schema.

---

## decision-the-database-schema-is-one-arm-script

Every table's and function's create and alter commands, policies included, go to Data Explorer as one database script, the ARM resource Microsoft.Kusto/clusters/databases/scripts named eveschema, deployed by the Data Explorer Schema row; the cluster runs the commands one after another in an order that puts each table or function after what it reads. Sent as 49 rows of commands, two at a time, the guarded seeds still met as ingestions, which a one-node Dev cluster takes about one at a time, and Deploy All failed on 429s. The script's forceUpdateTag is its own hash, so ARM runs it again only when it changes; every command in it is create-merge, create-or-alter or a guarded seed, so a run with nothing new changes nothing. A database script holds only create and alter commands at database level that finish in order (platform-an-arm-database-script-takes-only-create-and-alter), so the guarded seeds, the drops and renames of retired objects, fnEmbed's cluster callout policy and Nodes' async materialized view still run in their own rows, after it; an ingestion, a seed included, waits for one ingestion slot, so two seeds never meet. The table and function rows stay, each confirming what it holds. A script stops at its first failing command, so one bad command fails every object after it in that run; sending the rows one by one again brings the 429s back.

---

## decision-a-column-rename-runs-before-the-schema-script

A column a person has ordered renamed is listed in `DataExplorerSchemaScript.ColumnRenames` as table, old name and new, and the Data Explorer Schema row renames it with `.rename column` before it applies the script, one rename at a time and only while the old name stands. The schema file declares the new name alone.
- **Why before**: the script's `.create-merge` adds any declared column the table lacks (platform-kusto-create-merge-adds-a-renamed-column-at-the-end), so run after it, the new name arrives empty beside the old, the rename then fails on a name that exists, and the table row's conform offers to drop the old column and its values
- **Why not in the script**: an ARM database script refuses `.rename` (platform-an-arm-database-script-takes-only-create-and-alter)
- **Run again, changes nothing**: an absent table is made by the script with the new name, and a table already renamed runs no command, so a deploy stopped part way resumes
- **Both names standing is refused**: each could hold rows, and joining them is a person's decision, never a deploy's guess
- **What breaks if undone**: a renamed column declared without its rename leaves the old column's values stranded under a name nothing reads, or lost on the conform's drop

---

## decision-every-table-in-data-explorer-is-its-own-deploy-row

Under the Azure Data Explorer row, which holds only the cluster and its database, every table and every shared
function is a Deploy row of its own, typed plainly as Table or Function and named for what it is: the owner ruled on
2026-10-17 that a row per table says what exists, where a row per script said only how it was built. The commands
that name a table, from the graph schema script or from the Event Hub definitions, are applied by the Data Explorer
Schema row as one script (decision-the-database-schema-is-one-arm-script); a table row runs only what a script cannot
hold, conforms its columns, and confirms every declared column, plus whatever else that table carries: Transcripts its Vector16 encoding,
EventHubRecords its mapping and batch, Nodes its NodeFirstAndLastSeen view, the lexicon tables their row counts, and a table
fed by an update policy that policy and the function it calls. fnParse, fnParseRows and fnEmbed with its callout
policy are function rows.

What a row needs is read from its own commands: every other table or function they name, with string literals
stripped so a docstring is not a dependency. A command in the script that names no table or function stops the
build rather than going unrun. Two tables whose seeds read each other, Heuristics and HeuristicEntries, are each
given both tables' commands in the script's order and neither requires the other, because splitting them would
run one table's seeds before the rows they read existed; every seed is guarded, so the second run adds nothing.

The Eventhouse keeps its Graph Schema and English POS Lexicon rows until Fabric is taken apart; their checks are
the fuller per-table checks too.

---

## decision-eve-runs-without-fabric

The owner ruled on 2026-10-17 that Fabric is emptied entirely. fnGenerate, fnEnrich and Transcribe are C# HTTP
functions in `evefunctionapp` (eve-functions), sharing eve-interface's Data and Providers code.
The costs and trial pipelines run in Azure Data Factory `{prefix}datafactory`, deployed from
`azure-data-factory.json`. The capacity, the workspace, the four Fabric functions, both connections, both Fabric
pipelines, the capacity wake and the Python tooling are gone from the code; nothing deletes a cloud item.

What was kept on purpose, and what breaks if it is undone:

- **The routes keep Fabric's shape**: `api/{item}/functions/{function}/invoke`, item being process, enrich,
 transcribe or prepare. The item segment keeps each item's routes apart in one app, and `PrepareClient` finds the
 prepare route beside the process route by host, so a flatter route breaks Prepare.
- **The envelope keeps Fabric's shape**: 200 with `{"status":"Succeeded","output":{.},"errors":[]}`, and 500 with
 `Failed` and one `InternalError` whose properties carry `error_type` and `error_message`. The desktop's parsers
 read it unchanged; a new shape has to ship with every client in one deploy.
- **A function calls the fnGenerate core in process**, under its own caller, not over HTTP and not with a client of its own,
 so fnGenerate stays the one model door, the one reader of the Anthropic key and the one Costs writer; see
 decision-fngenerate-is-the-one-model-door-and-never-retries.
- **The ledger writes never retry.** They go through `NonRetryingKustoClient`, never `KustoRetry` or
 `KustoStore`: a write whose answer was lost may still have landed, and a retry then doubles a Costs row that is
 summed into money.
- **Every function escapes KQL through `KustoRowRenderer.Text`**, the desktop's writer too: backslash and quote first,
 `\n` `\r` `\t` by name and every other control character as `\uXXXX`. Until 2026-10-26 each function had its own
 copy because the shared one dropped those characters; a copy that drifts stores different text for the same turn.
- **The functions run as the function app's own identity**: Key Vault Secrets User for `eve-anthropic-key` only,
 viewers and ingestors on the database, Event Hubs Data Sender, and Cognitive Services OpenAI User on the Foundry
 account because embed_text calls the model as the app. They no longer read the application registration's secret.
- **Callers sign in as themselves.** You ask for `api://{clientId}/user_impersonation` and Data Factory asks for
 `api://{clientId}/.default` as its managed identity; the registration asks for v2 tokens, because App
 Service authentication validates the v2 issuer. See decision-callers-sign-in-as-themselves.
- **Logs rows from the pipelines carry the pipeline's name as their Source**, written `@{pipeline.Pipeline}`, so a
 reader finds a pipeline's rows by that name.

The order of the Data Factory rows and the guard on the caller role are their own sections:
decision-the-data-factory-pipelines-come-after-the-code-and-the-roles-they-call-with and
decision-the-caller-role-is-written-only-behind-easy-auth.

---

## decision-records-reach-data-explorer-through-an-event-hub

Every channel sends its transcript, log, cost, turn configuration, judgment and report records to one Event Hub, `{prefix}eventhub/records`, and Azure Data
Explorer reads it through its own `dataexplorer` consumer group as the cluster's system-assigned identity. The
address is ours to choose, so producers compose it from the deploy header or declare it as a constant; nothing
looks it up. Key authentication is disabled on the namespace and every sender holds Azure Event Hubs Data Sender.

The data connection lands each record whole in `EventHubRecords` (one dynamic column, kept a day), and update
policies do the rest: transcript records become Transcripts rows, log records Logs rows, and cost, turn configuration,
judgment and report records Costs, TurnConfigurations, Judgments and Reports rows (through `fnRouteCosts`,
`fnRouteTurnConfigurations`, `fnRouteJudgments` and `fnRouteReports`), typed by each table's own declared columns, routed on the `RecordKind`
send_event stamps. So no producer names a table and no event property is set. The function app writes no row to Data Explorer
directly: fnGenerate's Costs row and fnEnrich's Logs lines go the same way, because a direct `.set-or-append` per
call is a management command, and enough of them at once is how the cluster answers 429. What stays direct is what is
read back at once: Trials, TrialSteps and Runs, which the pipeline, History and Purge poll; the owner's own edits, which a page
shows the moment they are saved; and the bulk loads, already one command each. A report part is at most 150,000
characters, so with every character escaped it stays inside the Event Hub's 1 MB event.

Every record is sent by send_event, the class `SendEvent`, compiled into the desktop and the function app alike, each
sending under its own identity, the desktop as the signed-in person with the SDK's retries and the function app as
its managed identity with none, since a duplicated row is a duplicated turn or a call charged twice; it stamps
`RecordKind` from the kind it is given and batches to the hub's message limit.
could make everything sent to the event hub go through a single function. Making it send_event?", then "i like
following the code, so send it is". The public route of the same name, the desktop's and Eve MCP's, takes only kind
transcript, with the person stamped by the gateway, so a model can neither send another kind of record nor name whose
memory it writes; send_transcript, its earlier name, was retired on the owner's word in 1.2026.1201.700. A second sender undoes the
one place a record's kind and its batching are decided.

Extract Nodes moved with it, and this crosses a stage boundary the owner ruled on 2026-10-17: an update
policy on Transcripts runs `fnNodesFromTranscripts` and `fnEdgesFromTranscripts` as each Exchange lands, in place
of the Activator starting the Fabric pipeline. Both are derived from the pipeline's own queries, and `fnParseRows`
is fnParse's own body widened to many rows, so the two cannot tag or link differently; the derivation throws if
the source query stops matching. A failure is now an ingestion failure in Data Explorer rather than a Logs row,
and the Data Explorer Event Hub Connection row's check reports the last day's count.

Ingestion is queued with a ten-second batch, the shortest Kusto allows, not streamed: streaming forbids an update
policy that reads another table, and fnParse reads the lexicon. A turn is queryable some seconds after it is sent,
not instantly. Undoing this means restoring a trigger for Extract Nodes as well as a route for the records.

---

## decision-what-every-channel-does-runs-once-in-the-function-app

The owner's rule, 2026-10-19: anything more than one channel does is one function in the function app, called by each, and
the channels keep only presentation. fnGenerate, fnEnrich, Transcribe and Prepare work this way, and a channel
added later calls them rather than carrying its own copy.

Undoing this for any shared step puts the logic in two places that drift, and hands each channel's identity rights
that only the function app's identity should hold. A channel-side step that looks like a simplification is a stage
moved across a boundary, which is the owner's decision and not a round's.

---

## decision-prepare-is-one-function-with-blocking-and-warming-steps

Prepare is one route, `prepare/functions/prepare_conversation`, run as the function app's identity and called through
`PrepareClient` by the desktop. Each step it reports is blocking or warming. Blocking means a
conversation cannot work without it: the first is `start Azure Data Explorer`, which reads the cluster's ARM state
and, when it is Stopped, asks Azure to start it. Warming steps (the model key, the Kusto sign-in and a tiny query,
the Event Hub sign-in) run only once the cluster is Running, each on its own, and a warming failure is reported and
holds nothing back.

The function never waits for the start. A cluster start takes minutes and a Flex Consumption HTTP call is cut off
long before that, so each call is short and idempotent and the client polls: every 5 seconds, giving up after 20
minutes. A route that refuses outright (a 4xx other than 408 or 429) fails at once, because a route that is not yet
deployed would otherwise hold every turn for the whole bound.

While a blocking step is unresolved a turn waits rather than failing: the desktop shows one popup with a progress
ring and the step's own status line and elapsed time, and closes it when every blocking step is ready. A read
anywhere in the desktop that finds the
cluster stopped asks Prepare's blocking item to resolve again rather than starting anything itself. When the step
fails or the bound passes, the desktop says so with what to do (as a popup only when the store itself does not answer;
see decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready).

The start needs `Microsoft.Kusto/clusters/start/action` on the cluster. No narrower built-in role carrying it was
found, so the function app's identity holds Contributor scoped to the cluster alone, granted by Role Assignment Call
Handler Data Explorer, and reads the cluster's ARM id from `MAAS_DATA_EXPLORER_CLUSTER_ID`.

fnGenerate, fnEnrich and Transcribe have no `prepare_conversation` route of their own. The single Prepare warms the worker
in-process, not each client's HttpClient and token, so a turn's first call still opens its own connection.

---

## decision-transcripts-vectors-are-stored-as-vector16

`PromptEmbedding` and `ResponseEmbedding` in Transcripts carry the `Vector16` encoding policy, which the Eventhouse
step sets every deploy. Vector recall reads both columns for every past turn on every prompt, and Vector16 stores
each number at 16-bit (bfloat16) precision instead of 64-bit, a quarter of the storage, and speeds up
`series_cosine_similarity`. The owner chose it on 2026-10-16. bfloat16 keeps about three significant digits,
so a similarity should move only around the third decimal place; if the trace shows otherwise, this is the place to undo.

The policy applies to rows ingested after it is set. Rows already stored may be re-encoded later but are not
guaranteed to be, so a size comparison made straight after the deploy can understate the saving. Setting it needs Table
Admin, which the deploying person holds as the Eventhouse's creator.

Source: https://learn.microsoft.com/en-us/azure/data-explorer/kusto/management/alter-encoding-policy

---

## decision-vector-recall-is-scored-in-kql-against-a-heuristics-threshold

Enrich ranks past exchanges by meaning inside the Eventhouse: `series_cosine_similarity` scores the prompt's vector
against each row's `PromptEmbedding` and `ResponseEmbedding`, a turn scores the higher of the two, and only the top
five come back. The owner ruled on 2026-10-16 that all comparison happens in KQL, so no vector leaves the Eventhouse
except the one being searched with. Moving the scoring into Python would mean pulling 3,072 numbers per past turn
out of the cluster on every prompt.

All five are shown in the Enrich trace whether or not they are packed; a turn is packed only at or above the
threshold, which is the Heuristics row `recallSimilarity` (Stage Enrich, Purpose prompt packing). Keeping it there
rather than in Enrich's source means a change on the Configure tab is a new version, explained and dated, that every
channel reads on its next turn with nothing republished. Graph Schema seeds it at 0.5, a starting point for
`text-embedding-3-large`, where related text tends to score about 0.4 to 0.6. The query falls back to 0.5 when no
live row exists, so a missing or retired seed lowers nothing to zero.

Turns packed by meaning join the noun matches after them and never duplicate one, by TurnId. A failure of vector
recall stops Enrich with its own step named, rather than silently packing nouns only, so a broken threshold or
vector shows as broken.

---

## decision-logs-is-one-table-typed-by-a-row-value

There is one `Logs` table, its kind is a row value rather than a table, and it has no retention policy.

Every kind of log is one row per event, stamped with a time, naming what happened and how it ended.
They differ only in which columns they happen to carry, and that difference used to be paid for in
DDL: a new pipeline meant a new table, a new renderer, a new store, a new reader and a new tab
filter. A new kind of log is a new `Type` value and never a new table, for the same reason `Nodes`
and `Edges` refuse a table per entity type. `Outcome` is never a boolean: an attempt that produced
nothing and an attempt that failed are different findings and both are written.

There is no retention policy, because retention is per table and cannot be scoped to a `Type`. A
span chosen to expire narration would take the corpus history with it. The seven-day hot cache is
caching and is not retention: it decides only what sits on local SSD, nothing is deleted, and a
query for a year-old row still returns it, a little slower. History keeps the word it was written
with. A renamed `Type` value is mapped on read by `LogVocabulary` and never rewritten, because
rewriting edits the record of what happened. The once-per-row ledger is the reason it matters: a
filter that knows only the new spelling matches none of the old rows, every transcript reads as
never attempted, and the next pass extracts the whole history again and writes duplicates. Readers
match every spelling a value has ever had.

The table name is declared in code, from `EveTables.Logs`, and is never taken from a deploy capture.
A recorded copy can only agree or be stale, and a stale one wins if it is read first. The
environment variable override stays as a deliberate diagnostic escape hatch. Application Insights
must not come back: it keeps a second record of the same lines in a store no query by `TurnId` can
read.

---

## decision-names-belong-to-the-who-row-not-the-first-person-row

### Names belong to the who row, not to the first-person row

Analyze row 26 used to be `needs memory`: 53 lines of KQL that answered yes to a
sentence carrying a first-person word **or** a person's name **or** a family word, and
also worked out weekdays, months, place names and back-references that it never used.

It is now `personal possessive`, which tests one thing: does the sentence carry a word
from the heuristic's list, and if a possessive does, what word does it claim.

The name arm is deliberately not carried over. Row 4 is `who` and it already finds the
people in a sentence; a second row that also found them produced two readings of the
same fact that could disagree, and when they disagreed nobody could say which one the
gate had used.

The cost is real and was accepted: "The landlord is filing an insurance claim for the
water damage." and now score 0% on row 26. They still
reach the graph, because `meaningful` scores them well above its threshold and the gate
shuts only when **both** filter rows are at or below theirs.

`needs memory` was never a row of the `Heuristics` table, so retiring it is its removal
from `DissectionMap` and `DissectionRowQuery` plus this file — not a `Retired = true`
append.

---

## decision-narration-is-written-under-the-run-that-caused-it

Every narration line is written under the run that caused it, and an unattended run is a channel rather than a blank.

The scope is on the run rather than on each line. `RunAutoDeployAsync` is the whole of a Deploy All,
so one scope at the top covers every line it writes, including the lines no step owns: the timings
block, "Deployment succeeded", "Recorded deployment". Left to fall through they land under the
desktop's own type, and a `Logs` query for `deploy` returns the middle of a deployment bracketed by
rows that read as the desktop talking about a turn. The reverse holds too: the desktop rebuilding
its own providers in `ReconnectRuntime` is the desktop's work whoever asked for it, so it declares
that itself rather than inheriting `deploy` from its caller.

An unattended run writes `Channel=system`, never empty and never a person's channel. The three
channel names answer. And for a harness or the sleep pass the
answer is that there was no person. Empty also means. so
`where Channel == ''` would collect deliberate and unfinished rows together. A person's channel would
put harness spend inside. The only number the column is kept. The
measure harness writes its `Costs` under the same `system` channel, and the run stays separable by
`TurnId`. `Channel` is the caller's channel, not the writer's component.

Each sleep loop writes under its own actor, named for where it ran and not for what it did. The
activity stays `extraction` in all of them, because it is the same extraction against the same
contract and that equality is what makes the rows comparable. If two loops shared an actor, "did the
replacement change what gets remembered" could not be asked of the corpus at all. A retired actor is
kept, not reused: a name reused for something else silently rewrites what the rows already written
under it say.

---

## decision-one-key-one-home-in-the-deploy-state-file

Every deploy value has exactly one key in exactly one section of the state file, and a missing value is named rather than defaulted.

The file has two sections. Declared is what a person chose and no deploy step produces: a tenant, a
subscription, a storage account somebody created by hand. Discovered is what a deployment produced
or read back. The declared key set is listed in `DeployState.DeclaredKeys` rather than inferred from
who wrote last, and the test for membership is whether a redeploy can produce the key. If it can, it
is discovered. The sections are disjoint and `Flatten` returns a conflict rather than a winner,
because a lookup that has to be ordered across two homes is the precedence rule again.

`DeployResultFile` writes only what a deployment actually produced. A step that succeeded writes; a
step that ran and failed omits, because naming a resource that may not exist would point the app at,
say, a new database inside the previous cluster; a step that did not run carries its previous value
forward, because nothing was attempted and the last thing observed is still the best answer. A step cancelled before it
confirmed counts as one that did not run: nothing it did was seen, and withholding its value made a cancelled deploy leave
the app without its Data Explorer address on 2026-11-10. With
one file there is no second copy to fall through to, so removing that carry-forward is how a tidy-up
turns into a regression. The previous copy is read by nothing on purpose, for the same reason.

An environment variable is the first override and stays first, for pointing at a second stack. Then
the recorded value. Then a failure that names the key, the step that produces it and the variable
that overrides it. A default that can send a real, billed result to the wrong place is worse than
none. A failed state write must fail the step: a declared name cannot be reconstructed by
redeploying, so a write that only logs is a value lost while the step reports green. Leave
`FindPath` alone; it also decides the write target through `ResolveWritePath`, so widening it moves
where the file is written. Readers use `Locate`, which adds a second candidate after it.

---

## decision-one-source-fingerprint-decides-whether-a-step-rebuilds

One fingerprint over contents and paths decides whether a step rebuilds, and it never contains a timestamp.

`SourceFingerprint` hashes the contents and the paths, in a fixed ordinal order with forward
slashes, and nothing about the files rather than in them: no file times, no attributes. Directory
enumeration order belongs to the file system, so an unordered hash differs between two machines
holding identical source and each rebuilds what the other just built. A fresh clone has every
timestamp wrong and identical content, and it must not rebuild. Paths are in because a file that
moved without changing would otherwise hash the same and fail a build that had been skipped. There
is one implementation so there is one rule about what counts as the same source.

The call handler's fingerprint lives in an app setting, not in a deploy message: Flex Consumption discards
the message, so the comparison always says different and the step republishes every run. The
question is asked of the source, because a publish is not reproducible.

A user data function publishes only on a byte difference plus the fingerprint, and compares only
what Fabric actually stores. `resources/functions.json` is consumed at publish and never stored, and
`.platform` carries a `logicalId` Fabric assigns; comparing either reports a difference that cannot
clear, and the step fails a publish that worked. Sources are matched by full logical name, never by
suffix, because both functions call their module `function_app.py` and a suffix match publishes one
function's code into the other.

---

## decision-permanent-resources-are-reported-never-replaced

A permanent resource is never dropped and recreated; a difference in one is reported and, where it cannot be converged, left alone.

The whole reason a resource is permanent is that something outside the run depends on it still being
the same resource. So a divergence this code cannot fix in place is reported and the step fails; it
is never resolved by replacement. Names carry no timestamp, which is what makes a redeploy address
the same resource instead of leaking a new one: a timestamped name mints a new principal, account or
workspace each run and abandons the last, along with its grants, its quota and, for the Eventhouse,
the corpus. A read that is neither a clean success nor a clean 404 is not an answer about the
resource, and treating it as absent would write over something that was simply not read.

The outcomes are absent, present and correct, present and divergent, and present and unconvergeable.
The ordering between them is the safety property: an unconvergeable difference must outrank a
convergeable one when outcomes are ordered, or a run half-fixes a resource it should not have
touched at all. A Guard setting is checked and never written. A capacity SKU is recorded and never
converged, because a person may have rescaled it by hand, and a deploy that scales it back is the
system overriding someone with better information than the file.

Absent is not empty. An administrator block missing from a response is not "there are no
administrators": that turns a claim about the response into a claim about the capacity, and the
converge then acts on a fact nobody established. An unresolved manifest token, such as
`{signedInUser}`, is a failure to establish and answers `Unknown`. Comparing against the literal
token reports a difference on a resource that is correct.

---

## decision-locations-are-recognized-offline-from-a-lexicon

The places a turn names are recognized after it lands, not while it is answered, and written to Nodes as place nodes, by TranscriptId and Author as nouns are (Locations, the per-turn table that held them until 1.2026.1126.436, is gone): an index of locations the graph identifies the way it identifies nouns, not a reference of everything.the owner calls this **asynchronous transcript mining**, the dissertation's term (2026-11-25), and it is the first of the work done while Eve is not answering, which he likens to sleep without calling it that. It is the kind of thing Azure AI Search does in a skillset: its Entity Recognition skill finds entities in categories that include Location, and its Custom Entity Lookup skill looks for text from a user-defined list of words and phrases (learn.microsoft.com/azure/search/cognitive-search-predefined-skills and cognitive-search-skill-entity-recognition-v3, cited by the owner's word). Eve takes the second way inside Data Explorer: the graph's update policies on Transcripts look each word up as the first word of a name in Locations, which reads every place source and keeps a longer name only where the whole of it is in the text, case kept, so a place is a proper name.

Locations_GeoNames holds GeoNames' continents (with the adjective a prompt asks by, as "European"), countries and first-level regions, each with what holds it: England is a region of the United Kingdom, in Europe. GeoNames is free under CC BY 4.0; Import GeoNames, on Metadata's Sources page, under Places, fetches countryInfo.txt and admin1CodesASCII.txt from download.geonames.org when they are not on this machine, and loads them through staging; turns from then on are read against them. A one-word region that is only a direction or a kind of place ("Central", "North") is left out, since alone in a sentence it names nowhere. It is apart from the four word lexicons, and on a page of its own rather than Lexicons, so fnParse never reads a place as a word's part; the Locations page lists every place it holds as lines of pills.

fnEnrich reads them too, embedding a prompt's places with its nouns and following the graph's in edges. Undo the offline step and every prompt waits on the lookup; fold the places into Words and fnParse tags them as words.

---

## decision-every-kind-of-term-has-one-shape

A term a turn can name, a noun, a place and whatever kind comes next, is held the same way whatever its kind: one merged view per kind named for the kind as the customer reads it, Words and Locations, and each source named for the kind and its source, Words_Treebank and Locations_GeoNames, with what is made on the way suffixed for its place in the process, as Words_Treebank_Staged; source tables of one column shape, Term, Tag, Parent and Count, still to come; one recognizer per kind, fnRecognize_<Kind>, taking text and returning Term and Kind; Nodes holding every term a turn names with its Kind; and Edges built from Parent once at import, so a hierarchy is walked the same way for every kind. fnPack runs every recognizer on the prompt, embeds every term and walks every edge, and never names a kind. Without one shape each new kind brings its own tables, its own per-turn table and its own step in fnPack, as places did between #233 and #240, and the readers of each must be found and changed one by one. Parent is what makes a kind walkable: a place's country and continent, a noun's hypernym. It ships in big changes, each alone: the names and merged views, with the per-turn Locations table and fnRecognize_Locations gone (1.2026.1126.436); then one column shape and the recognizers with Nodes by kind; then the edges and fnPack.

---

## decision-orchestration-lives-in-the-function-app

The order of a turn's steps, what runs beside what and what waits on what, is C# in the function app; Data Explorer holds the smallest functions that sit close to the data, each one query that reads or scores rows and returns them. The function app is what every channel calls, so the desktop, the phone and trials share one copy of the order; a step that is its own call reports its own time, which one KQL query running many steps cannot, as fnPack's 88 seconds showed with no way to say which part spent them. Ranking, capping and packing are logic, not reads, and are tested as code. Putting the order back into one large KQL function hides every step's time and result behind a single reply.

---

## decision-a-place-within-the-prompts-place-is-a-hit

A turn that names a place inside a place the prompt names, by GeoNames' nesting of region in country in continent, is found by the prompt's word for that place at 1.0, as the pair Location>Within: "european" names Europe, and a turn that names Spain or England holds a place whose continent is Europe. fnEnrich adds these rows to the pile before Score By Word, so Coverage counts them. Vectors cannot do this: "european" never cleared the bar against "spain" or "england" in Run 9, so every turn there had one hit, "maria", and the place lane, which picks only after every turn over the bar, never reached its cap. Scoring nesting by similarity instead, or leaving it to the place lane alone, sends recall back to turns that only name the person.

Since 1.2026.1127.945 Within reads the graph's "in" edges, which every turn's Transcripts row writes, beside TranscriptEntities' places. A history copied into a trial user never wrote its places to TranscriptEntities, so Run 11 found no Spain or England turn by "european"; reading TranscriptEntities alone brings that back.

---

## decision-recall-is-a-scored-pile

**Built in 1.2026.1222.847.** Everything found goes in the pile, each with a score, and the best scores are packed; what a thing is called, and how many there are, never decides what is recalled: a word is recalled by how well it scores, never by whether it was labelled a place or a noun.
- **A word both parsers find is both**: parse_nouns' nouns and parse_locations' places are one rule, `NounsAndPlacesNamed`, read by Nodes and by TranscriptEntities alike, and neither drops a word the other found; enrich_prompt's own parse, `MergeParsed`, keeps both too
- **Counted once, at its best**: being both is no advantage, since rank_turns keeps one score per transcript and word and the chunk pile keeps the best per word, and the readers of Nodes count a node's transcripts, not its rows
- **A place still counts whole**: a word that is a place is left out of the lexicons' noun shares, as it was before it was also kept as a noun (decision-a-noun-counts-as-much-as-the-lexicons-agree)
- **What breaks if undone**: a rule that sorts or excludes by label rather than by score has to show it is needed; the label rule removed here made a place-noun unreachable as a noun and kept two copies of the extraction that could drift

## decision-recall-ranks-a-turn-by-its-word-sum

RankTurns scores each past turn by each prompt word, the word's best pair for that turn, and ranks turns by their Word Sum: each word's score times its weight, added up. A word's weight is one over the share of turns, as a percent, that it clears the bar in, so "countries" at 89% weighs 1/89, "maria" at 78% weighs 1/78 and "european" at 0.96% weighs 1/0.96.A word no turn clears the bar in counts as if one did, so its weight stays finite.

Single-word vectors have no true zero: with text-embedding-3-large two unrelated nouns land about 0.2 to 0.4, so at a 0.3 bar "countries" cleared it in 281 of 314 turns of Maria's history and "maria" in 245, and every turn tied. Ranked by Coverage, a count of words over the bar, the three European turns came 183rd to 200th; by the plain Word Sum, 3rd to 5th; by the weighted Word Sum, 1st to 3rd at about 1.05, with travel turns next at 0.17. Ranking by a count again, or by an unweighted sum, lets a word found in nearly every turn decide.

The share is taken at the rarity bar, recallRarityBar, default 0.9, not at the pack bar: once summaries and four lanes gave every word more texts to land in, every word cleared 0.30 in every turn and every weight was 0.0100, which is no weighting at all. Taking the share at the pack bar again flattens rarity back out. recallPackDeviations, above zero, further packs only a turn whose Word Sum stands that many standard deviations over the mean of every scored turn's.

Coverage and Score By Sentence are still returned and shown on a record from before 1.2026.1127.1040, which ranked by them.
---

## decision-recall-scores-a-pile-of-pairs

**Retired with the transcript search (decision-recall-reads-chunks-alone).** query_transcript is dropped by Deploy All in the Transcripts row and RecallQueries.Pile is gone; a record from before still names a turn's pair as Noun>Sentence, Location>Sentence, Noun>Noun or Location>Location, which RankTurns reads. The chunk pile keeps its rule that a noun never meets a place.

---

## decision-a-turns-entities-are-embedded-as-said

Each turn's nouns and places are kept as the turn said them in TranscriptEntities, a row per TranscriptId, Author, Entity and Kind (Noun or Location): "European" is kept as European, never as the place GeoNames files it under. Each distinct text's vector is kept once in EntityVectors, keyed by that text, so "England" said in forty turns is embedded once.A word scored against a whole sentence lands low, since the sentence's other words dilute it; scored against the turn's own words, europe and england sit close. Transcripts keeps the sentence vectors, so recall scores a prompt's words against both, and scores each distinct text once before giving the score back to every turn that said it.

TranscriptEntities' update policy, find_transcript_entities, finds a landed turn's entities by the one rule Nodes is written by, parse_nouns and parse_locations, a word both find kept as both (decision-recall-is-a-scored-pile), and finds nothing for a turn it already holds, since the hub delivers at least once; It runs in Data Explorer as the row lands, so no caller waits on it and a turn adds no management command. Each text's vector is made once, in the function app, by embed_entity_vectors, and only routed into EntityVectors (decision-every-embedding-is-made-in-the-function-app). embed_entities, the function app's earlier way of doing this, was retired on the owner's word in 1.2026.1201.310 with its consumer group, its app setting and its receiver grant, and so were find_turn_entities and fnEmbedTranscriptEntities, the queries it ran; an incremental deployment removes nothing, so the Event Hub row deleted the consumer group after its template, TranscriptEntities' row dropped the two functions, and the setting went because no step declares it; that retirement code went in 1.2026.1201.1042 once a Deploy All had run it clean. A kept history's entity rows are copied with its turns, ids prefixed as the turns' are, and share the vectors already made. TranscriptEntities purges with Graph by turn; EntityVectors belongs to no turn and goes only when every user's Graph does. Deploy All fills neither, since a fill inside it answered 429 and stopped the rows after it. Embedding the place's GeoNames name instead of the word said, or keeping a vector per row again, undoes what these tables are.

---

## decision-a-prompts-places-are-embedded-with-its-nouns

fnEnrich adds the places a prompt names, by GeoNames' name for each, to the nouns fnParse keeps, so each place is embedded by embed_text and scored exactly as a noun is, and the prompt bubble lists it with the nouns."European" is an adjective fnParse drops, so without this the prompt's only reach toward Europe was the graph's "in" edges; a place found here and a noun found by fnParse that are the same word are embedded once. The graph step stays beside it: the embedding finds a turn near Europe in meaning, the edges a turn naming a place inside it.

---

## decision-a-prompts-places-pack-after-meaning-within-one-cap

fnEnrich finds the places a prompt names by the function the graph is written by, parse_locations, and picks the user's turns whose Nodes hold one of them or whose "in" Edges lead to one, so "European" reaches a turn that names England though no noun of the prompt is near it in meaning.on the steps proposed.

A place's picks come after meaning's, in meaning's order, under the one Packed Turns cap, so a place never pushes out a turn that cleared the Similarity bar; a place pick is not held to the bar, since the bar is what missed it. Its Reason names the place. A turn Eve could not answer is left out, as meaning leaves it out. Hold a place pick to the bar and the Spain and England miss comes back; give it a cap of its own and a prompt naming a continent could pack every turn that names any country in it.

---

## decision-a-place-is-a-node-with-in-edges-to-what-holds-it

Each place a turn names is a node in Nodes, by the name GeoNames knows it by ("European" is europe, "Bavaria" is bavaria), and Edges holds an "in" edge from a region to its country and from a country to its continent, joined to that turn, so a prompt that names one level reaches a turn that names another. The place rule is written once, in the Data Explorer function parse_locations, and called by fnNodesFromTranscripts, fnEdgesFromTranscripts, find_transcript_entities and fnEnrich alike, so the graph and a prompt cannot name different places; each table keeps its one update policy on Transcripts. A place node is left out where the turn's own nouns already hold that id, so England, which a lexicon already calls a name, is not weighed twice. Turns recorded before this build gain no place nodes or edges; a backfill would have to add only the places, since writing Nodes again would double every noun. Undo the shared rule and the index and the graph drift; give a place no in edges and "European" never reaches England.

---

## decision-a-turn-eve-could-not-answer-is-not-recalled

A turn where Eve said she does not know is recorded with Answered false, and recall leaves it out.

Its words sit as close to the question as any answer's do, closer than the turn that holds the fact.scored two.turns above. So no Similarity bar can separate them. And he chose that the model says so. fnGenerate's instruction asks Eve to end such a reply with `[no answer]` on a line of its own; fnGenerate takes the tag off, holding back any streamed tail that could still be the tag so it is never drawn, and returns `answered`. The desktop carries it to TranscribeTurn, which writes the `Answered` column. A row from before the column, or from a client that does not say, reads as answered, so nothing already recorded is dropped. A caller that sends its own instruction is never asked for the tag. Undo it and recall packs Eve's own ignorance as evidence again; rename the tag and both the instruction and `ReadAnswer` must change together, which the instruction's hash and a test hold.

## decision-fngenerate-is-the-one-model-door-and-never-retries

Every model call goes through fnGenerate, and fnGenerate fails rather than retrying.

The answer, the judge and the desktop's comparison arms travel through it. A stage decides what to send;
fnGenerate sends it and knows nothing about why. A second route to
the model is a second key, a second failure mode and a second place the Costs row can go missing, so
only the desktop's Raw and Transcript arms construct the client, in one place. Its Logs rows are still typed
`process`, its name before fnGenerate, and older rows `infer`, which LogVocabulary maps onto `process`.

There is one send and never a second, and nothing in the module loops. A 4xx from Anthropic for an
exhausted balance or a tripped spend limit is a statement about the account, not the moment; retrying
it burns the timeout and reports the same thing, and a retry loop against a spend limit is how a
billing problem becomes a rate-limit ban. The failure comes back as a typed record so out of credit
can be told from a malformed request.

The streamed call is the same door, not a second one: the same key through `AnthropicKeyCache`, the same
request built by `GenerateModelCall.BuildRequest`, the same failure kinds and the same one Costs row, with
the answer handed on as it is written.

Nothing that spends money is guessed. The model and the caller are required and have no default: a
default model decides the most expensive line in the bill without the stage that is calling, and a
default caller writes a complete-looking Costs row against the wrong stage. The smoke harness takes its
model as an argument and every endpoint from the recorded deployment, checked before the call, because
the spend has already happened by the time a wrong default is discovered.

---

## decision-retrieval-belongs-to-enrich-not-to-any-client

No client asks a model anything before the answer, and no client holds a query shape or an instruction.

Retrieval is a stage, the stage is `evefunction_enrich`, and a client that performs any part of it
answers differently from the other one. The instruction, the model name, Enrich's graph query and
the heading the enriched prompt is built around exist once, in one Python copy. That single copy is
what makes every channel enrich a prompt the same way, and it is the only way to guarantee it. The
`instruction` argument to fnGenerate stays empty for every caller in the desktop, because an instruction
typed there is a stage's logic on the client side of the boundary.

A second copy in a client, even , is the defect the tests hunt. Every other
test would still pass with it, and it makes that channel's rows incomparable with the rest without
anyone changing either channel. Any model call in a client has to be on the permitted list, which is the
inventory: adding to it is a decision, not an omission. The desktop's own vocabulary for reading the
graph is allowed; what is forbidden is Enrich's query, its mention prompt and its planning steps.

The scans are source scans because the thing forbidden is a call that never happens, and no fixture
can fail to observe a call that was never written. Moving this logic back into a client needs the
user to say so first.

---

## decision-schema-changes-may-only-append

A schema change may add columns and nothing else; anything further stops and asks a person.

`EnsureTableAsync` reconciles and never drops or recreates. The Eventhouse is permanent and its rows
are what Eve remembers, so a drop on a drifted table would silently delete the corpus on a run whose
purpose was to stop doing that. Nor is a conflict resolved by guessing which columns were meant:
both are this code deciding, on its own authority, that data nobody has looked at is worth less than
a schema match. An unreadable schema is not an absent one, because a create reached from a refused
read runs `.create table` over a table that exists and holds rows.

The one exception is a pure-suffix addition, and it does not weaken the rule, because appending a
column touches no row: existing rows read null and existing queries return what they did. The test
is exact rather than charitable. Every column the table already has must still be present, in the
same position, with the same type. A rename is a drop plus an add, a type change reinterprets
written values, and a reorder moves data under a name, so each still throws, says what differs and
waits for a person. The reconcile is an `.alter-merge`, never a `.create table` and never a drop.

A rename a person has ordered is not reconciled here at all. It is written as its own migration,
named for what it moves, that checks the shape it expects before the first command and stops on any
other: see `decision-data-explorer-names-follow-microsofts-capitalized-form`. This rule still stops an
unplanned rename, which is the one that loses data.

A column the owner has ordered dropped is the same: it is named in `DataExplorerSchemaScript.ColumnDrops`
and dropped before the schema script, followed at once by the table's routing function, since the
script's `.alter table … policy update` is refused while the table still has a column its function no
longer writes, and an ARM database script cannot hold a `.drop`. Each drop runs only while its column
stands. Transcripts' four prose-summary columns went this way. This rule still stops a drop nobody ordered.

No table is mirrored to OneLake, and that is what keeps deletion possible: a mirrored table refuses
`.delete table. records`, so adding a mirroring policy takes away retention, correction by
removal and any delete-my-data request, from a one-line command that does not look like it costs
that. The script splitter has to keep a docstring containing a newline, a leading full stop and a
`//` as a single command. Split inside the quotes, it sends Kusto a command with an unclosed quote
and a second one named after a random word, and the error points at the sentence rather than at the
wrap.

---

## decision-secrets-are-referenced-never-copied

A secret lives in Key Vault and everything else holds a reference to it, never a copy.

There are two secrets: the Anthropic key, which the function app reads as its own managed identity, and the
Anthropic admin key, which the costs pipeline reads at run time as the Data Factory's
(decision-the-admin-key-is-read-by-the-pipeline-at-run-time). A person puts each in the vault, and no deploy step
ever fetches, logs or returns either value; each step checks that its secret is present, enabled and unexpired
without reading it. A copy anywhere else would be a second place to rotate, and one that would
go stale in silence the moment somebody rotated the first. Nothing signs in with a client secret any more:
decision-callers-sign-in-as-themselves.

The vault is named, never searched. `DeployKeyVault` creates it under a name the manifest declares and
`DeployContext` composes, and `VaultNameTests` fails on any other vault name in the repository, because a stale name
still looks like a valid one and fails as a 403 or 404. A step that goes looking for a vault it could have named will
find the old one as readily as the new one, and they hold different secrets.

---

## decision-stage-boxes-stay-collapsed

A stage box stays collapsed until the reader opens it.

The earlier rule was that a finished stage kept its steps on screen, so the reader could see what
had happened without clicking. In a turn with six stages that means the response bubble grows a
wall of step lines nobody asked for, and the stage that is actually running scrolls away. The
reverse rule is that the box reports its own state in its header and opens only on a click.

This reverses `AFinishedStageStillShowsItsSteps`, which pinned the old rule and is why the defect
survived: the markup said collapsed by default, the property did not, and the test asserted the
property. The replacement pins both halves, because either half alone passes on the defect.

---

## decision-test-cases-are-declared-in-the-repository-and-deployed

**Superseded on 2026-10-31 by decision-evaluations-are-data-made-in-the-app.** The cases lived in a repository file that the
TestCases deploy row wrote back into the table on every deploy. The owner replaced it: evaluations are data, made in the app, and
Deploy writes none.

---

## decision-test-cases-are-versioned-rows-in-data-explorer

A test case lives in the Data Explorer table `TestCases`, one row per save, and a row is never updated.
Since 2026-10-31 an evaluation can be deleted whole, every version and its trials together
(decision-evaluations-are-data-made-in-the-app); a single version is still never deleted. The case is the whole JSON in `Case`; `Id`, `Version`, `SavedAt`, `SavedBy`, `Name` and
`Category` sit beside it so a query can filter without reading the JSON.

**Why a table and not a file.** Testing sits above everything, and a case must be runnable by
something other than the desktop that wrote it: a run on the Data Factory, or another machine. A file
beside the app is on one disk and in no one else's reach.

**Why append-only.** A run will name the case Id and Version it played. If a case were edited in
place, last week's score would silently become a score for today's wording, and the dissertation's
history of how each case changed would be gone. So Save reads the highest Version for the Id and
appends one above it; the list reads `arg_max(Version, *) by Id`. A wrong version is corrected by
saving another, never by `.delete` or `.set-or-replace`.

**Why a purge keeps it.** Isolation between testing sessions is a purge of what turns recorded, not a
memory scope. `TestCases` is in `PurgeRecordedData.AuthoredTables`, never in a purge group; moving
it into one would delete every case at the first purge between two runs.

**The JSON is published.** `TestCaseJson` is the only writer and reader: camelCase names and enum
values, a pinned property order, nothing written that a step's kind does not use. Data Explorer's
dynamic column keeps neither whitespace nor key order, so Raw JSON writes the case through
`TestCaseJson` rather than copying the column's text. Renaming a property or an enum value
breaks every row already saved and every quotation of one; add, never rename.

**Samples are gone.** The sample file and Insert sample evaluations were replaced on 2026-10-31 by New from
LongMemEval: decision-evaluations-are-data-made-in-the-app.

---

## decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables

A run is played by one orchestrator, `run_evaluation`, a Durable Functions orchestrator in evefunctionapp, and every piece of work it
asks for is a function of its own: `read_fingerprint`, `purge_memory`, `load_history`, `read_benchmark_question`, `check_recorded`,
`run_turn` and `judge_response`.
parts and tests separated similarly", "it has to be event driven.
function app seems better".
- **A piece receives its inputs and returns its result**: it writes what it exists to write (Transcripts for `load_history`, the purge
 commands for `purge_memory`, Costs through fnGenerate for a model call) and nothing about the trial. Trials, TrialSteps and Judgments
 are written by `run_evaluation` alone, from what the pieces return
- **The test for a piece**: what it receives and what it returns each fit in one line, and its tests call it without the trial's
 tables behind it. A piece that fails the test is still part of the orchestrator
- **The orchestrator decides and records, and does no work itself**: which step is next (DecideNextEvaluationStep), one trial at a
 time, the caps, Runs above 1, resume, new conversation and session ids, waits as durable timers, and every row. It may not read
 the clock, a random number or the network itself, which Durable requires and which keeps the lines clean
- **Each piece has its own test file**, named for it, beside the orchestrator's own
- **Names**: verb first, as the naming standard requires; the owner said `evaluation_run`, and the standard gives `run_evaluation`
- **One pass, one step**: each pass of the orchestrator plays the trial's next step through TrialEntryPoints, whose reads, writes
 and pieces are all activities and whose clock and ids are Durable's, waits on a Durable timer as long as the step asks, then
 starts over with ContinueAsNew on the trial to play next, so the history never grows with the run. A pass that throws marks
 the trial failed through the FailTrial activity, as the trial pipeline's failure branch did
- **No ConfigureAwait(false) on the step path**: Durable replays an orchestrator on its own thread, and an await that leaves it
 breaks the replay, so TrialEntryPoints awaits plainly; the pieces, which run as activities, keep theirs
- **Every activity's input and result is a record that survives JSON**, because each crosses Durable's storage; a tuple does not,
 so none is used, and RunEvaluationTests round-trips each one
- **The task hub is EveEvaluations** in the function app's own storage, reached with its managed identity, which needs Storage
 Queue Data Contributor beside the Blob and Table roles it had
- **Built in three slices**: the pieces drawn out of TrialEntryPoints with advance_trial calling them; then `run_evaluation` and
 `start_evaluation` on Durable Functions with Play calling the starter, from 2026-11-07; then advance_trial and the trial pipeline
 deleted, which the owner agreed on 2026-11-07, once a Smoke Test has played end to end through run_evaluation

**Breaks if undone.** Work folded back into the orchestrator can only be tested by playing a trial, and a piece that writes trial rows
cannot be called on its own, to judge an old answer again or to try a judge of another family.

## decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time

**In force again since 2026-11-08.** Durable took the function app down (incident-durable-functions-took-the-function-app-down), so run_evaluation is parked and Play starts `{prefix}pipeline_trial` for the queued trial again, which calls evaluate-start-trial until ready and then evaluate-run-step one step at a time, as below.
- **Stuck trials are cleared before Play or Resume**: a trial left Queued, Resumed or Running holds the queue for every later trial, so when no `{prefix}pipeline_trial` run is Queued, InProgress or Canceling (the factory's queryPipelineRuns), every unfinished trial is marked failed with the reason; an answer that cannot be read clears nothing
- **The split, one function at a time**: advance_trial splits into evaluate-start-trial and evaluate-run-step, one pull request each, with the pipeline still the orchestration. Both functions run the same `StartAsync`, so evaluate-run-step still waits its turn and stamps the build for the next trial a finished one hands. evaluate-run-step followed the same day, and TestAdvanceTrial, left with no caller, was deleted on the owner's word on 2026-11-09, its step renamed `RunStepAsync`

A test run is played in Azure, not by the desktop. The Testing tab writes a queued `TestRuns` row
holding the case's JSON snapshot, its version and the exact model id the case's family resolved to,
then starts `evepipeline_test_run` with `runId`, `caseId` and `caseVersion` as the signed-in person.
The pipeline is one Until loop: a Web activity calls `advance_test_run` in the function app as the
factory's identity, the function performs the run's next step and answers `done`, the run to advance
next and `waitMinutes`, and a Wait activity waits that long before the next call.

**Why a job.** A case spans real time: a wait of an hour, a session break, a turn that has to reach
Transcripts before the probe that recalls it. The desktop may close in between, and no HTTP call
lasts that long. The factory holds the clock and the function holds no state between calls, so a
run survives both a closed app and a recycled function worker.

**Why one step per call.** Each call reads the run's rows, does exactly one step and writes its
rows, so a call is short and a failure is one step's. A Wait is a `started` row carrying when it
ends; each later call finishes it or answers the minutes still to wait, at most 60 per call. Microsoft
Learn's Wait activity page states no maximum for `waitTimeInSeconds`, so no Wait is asked for more
than a slice; its Until activity page gives the loop a 7-day default timeout and a 90-day maximum,
and the loop is set to 90 days. A run that outlasts it, or whose call fails, is marked failed in
`TestRuns` by the pipeline's own Kusto command and is continued with Resume.

**The flow lives in one function.** `DecideNextTestStep.From(case, step rows, startedAt, resumedAt,
now)` decides every step: the first step with no succeeded attempt runs; a step left `started` by a
call that never finished runs again as a new attempt, except a wait, which carries on; a failure
since the latest resume ends the run, and one before it is retried as the next attempt; a cap ends
the run `stopped: cap`. A step is (RunId, StepNumber, Attempt), every attempt is kept, and a reader
takes the latest row of each. Follow-ups that depend on a probe's result, repeated blocks and
branches are added by extending this function and the case, never the pipeline. Repeats run one after
another as child runs, each with its own RunId, `ParentRunId` naming the first and `RepeatNumber`
counting; Run again records the run it came from in `ParentRunId` with `RepeatNumber` 1.

**Each run records which Eve it played against.** The queued row carries `EveBuild`, the desktop
build that started it; the first call of each pass writes a `running` row with `FunctionBuild` (the
`MAAS_CALL_HANDLER_SOURCE` hash Call Handler Code recorded and each function's own fingerprint),
and `InstructionSha256` (fnGenerate's instruction), so a battery's before and after an enhancement can be told apart;
`LearnHeuristicsVersion` is written empty while Learn is buried.
`BatteryRunId` is empty until batteries exist.

**What breaks if undone.** A runner in the desktop stops the run when the window closes. A call that
plays a whole case outlives the factory's call limit and the function host's. Flow rules written into
the pipeline need a redeploy for every new flow and cannot be tested without a factory. Retrying the
Web activity could play a turn twice, so its retry is zero.

## decision-test-telemetry-survives-the-purge

`TestRuns` and `TestSteps` are in `PurgeRecordedData.AuthoredTables` beside `TestCases`, never in
a purge group, so no box on the Data page can empty them. A purge between testing sessions is how one session is isolated from the next; the
runs are the measurement of those sessions, and scoring will read them later. Purging them would
erase the before of every before-and-after the moment the after was set up. A step row keeps the
`TurnId` of a turn the purge removed from Transcripts, which is expected: the row is the record of
what was said and answered, and holds the prompt, the packed prompt and the response itself.

## decision-run-turn-is-the-shared-turn

`run_turn` (`turn/functions/run_turn/invoke`, `TurnEntryPoints`) runs one whole turn in the function
app in the desktop's order and with the desktop's stage code: Analyze through `AnalyzeStore`, Enrich
through `EnrichClient`, Submit through `TurnRunner` with its one TurnConfigurations row, and the record
through `TranscribeClient`. The clients reach the fnEnrich, fnGenerate and Transcribe entry points in the
same process through `InvokeInProcess`, which answers with the same envelope as their routes, so the
parsing is the clients' own. Its caller passes the exact model id; it resolves no family.

`memoryType` picks which of the desktop's prompts answers: `none` is the raw arm's (the person's
words, no Enrich, Costs caller `raw`), `transcript` is the transcript arm's (Enrich's interpretation
seeds the cue-scored transcript recall, injected under the prompt, caller `transcript`), and
`persistent` is the answering path (Enrich's packed prompt, caller `submit`). `vendor` is refused: decision-there-is-no-vendor-arm-until-vendor-memory-can-be-shown.

**What moved into shared code, and what did not.** The transcript arm's composition and its recall
moved from MainWindow.Turn.cs into `TranscriptArmPrompt` and `RecallTranscriptTurns`, and the recall
records moved out of TranscriptStore.cs into RecallResult.cs; `TurnRunner` takes an optional Costs
caller. The desktop calls the moved code and runs exactly as before: it still runs its own turn, its
comparison arms and its bubble, and switching it to call `run_turn` is a later round. Until then two
orchestrations of one turn exist, and a change to the desktop's order or stages must be made in both.

## decision-a-turn-records-the-turn-before-it

Every Transcripts row carries the turn before it in its conversation as its own column, PreviousTurnId, and its user as UserId, both
captured once as the row is written. Recall's pair before is then a lookup by id, and the user filter reads a column, rather than a
window over every exchange in the conversation and a parse of Payload on every row of every query. Capturing at write costs once; a
derived or parsed value costs on every read, forever.
constantly parse?", then.

Every writer fills it: load_history names the exchange before in the same session, a trial names the last turn it answered in the
conversation (TrialEntryPoints.PreviousTurnId), and chat names the last turn it recorded there (PreviousTurns). A conversation's first
turn has none. Rows written before the columns existed have them empty, so a reader falls back for those alone: UserId to Payload.UserId,
and the pair before to the latest earlier turn in the conversation. Every reader of a Transcripts row's user, recall, Purge, the Graph,
Transcripts, the trial users and a trial's memory, asks through TranscriptUser, so the column comes first and the fallback is written once.
Undoing it puts the window and the parse back on every recall. Payload keeps its UserId, because the rows written before the column read it.


the need for expensive model compute to achieve the same end".

## decision-memory-is-recalled-by-user

Every recall reads only the asking user's turns: Enrich's vector and noun recall, and the transcript
arm, filter Transcripts on `Payload.UserId`. Nodes and Edges carry no user of their own and reach it
through `TranscriptId`, so the noun lookup keeps a node only when its turn is the user's. A desktop
turn's user is whoever the header's user menu names, the signed-in Entra object id unless Test User is chosen for testing, a new `test-user-` id with no memory each time, and a desktop that is not signed in recalls nothing rather than sharing ; a test run's user is its `RunId`, so cells and runs can
play side by side. A caller that names no user recalls nothing, and Enrich fails its recall step with
`NoUserMessage` rather than reading everyone's turns.

**Why.** A PMA arm answered a test with the owner's real dog from his own memory on 2026-10-23, and
LongMemEval cells run side by side would recall each other's histories; either makes a score
meaningless. Reading everyone's turns when the user is missing is the same leak with a blank name.

**Breaks if undone.** Drop the filter and every test result is contaminated by every other run and
by the owner's life, and the owner's prompts recall test turns as if he had said them.

**Rows written before users.** A row whose `Payload.UserId` is not the asker's is not recalled, so
rows written before 2026-10-27 (no user) and old phone rows (the number that called) are purged

dissertation is done". Never rewrite them with `.update table`: it re-runs the Nodes and Edges update
policies, which stamp `Created = now`, so it rebuilds the graph and moves every LastSeen.

## decision-memory-records-which-test-and-user-made-it

A turn a test plays is said by the test persona: `UserId` is the run's `RunId` (`eve` before
2026-10-31), `UserDisplayName` is `eve`, the channel is `test`, and the record's `Payload.Test` names `RunId`, `CaseId`, `CaseVersion`,
`StepNumber`, `Attempt` and `SessionId`. A person's turn keeps the user its channel knows, and its
`Payload.Test` is null. Nodes and Edges carry the turn as `TranscriptId`, so a node or an edge reaches
its origin by joining on it; `MemoryOriginReader` writes that join, and the Graph tab shows each
turn's origin under it.

**Why.** A purge between sessions is the plan, but within a session a recalled fact can come from a
person or from a test, and a result has to be traced to the exact test that planted what it
recalled. The same fields are what a selective purge of one run's memories would select.

## decision-the-model-catalog-declares-the-choices-and-their-prices

The models Eve may run on are declared once, in `deploy-manifest.json`'s `models`, each with its vendor, its family and its list prices; a seat names a family, the catalog holds only the latest of each, and every record holds the exact id that ran.

A model that can be chosen but has no price produces unpriced calls that read as cheap, and a price
for a model nobody can choose is dead data. One list closes both: `ModelChoices.From` builds the
Submit and Judge dropdowns from the catalog, one "{family} (latest)" item per family with the id it
resolves to beneath, and Model Rates appends a `Rates` row for every catalog model. Add a model to the
dropdowns any other way and it runs unpriced.

SEATS NAME A FAMILY. The owner ruled on 2026-10-19 that model selection is by family. The seat stores
"Sonnet", not an id, so a new Sonnet reaches every seat by changing the catalog alone. The family
resolves to its newest model, the last of it listed, at the moment the value is used: a desktop turn
at Submit, a trial when it is queued. `defaultFamily` marks what a seat with nothing stored
runs; its newest model is the baseline. Nothing is compiled in: the desktop reads the manifest,
and Deploy All writes the resolved baseline for the function app, which does not, as
`MAAS_BASELINE_MODEL`. Put a model id back into code and it will name a model the catalog has
dropped; the function app refuses a turn with no model rather than guess.

ONLY THE LATEST OF EACH FAMILY. A seat cannot reach an older member, so it would be priced and never
run; claude-sonnet-5 left when Sonnet 5.5 came in at the same price. `Rates` keeps a retired model's
rows, because Model Rates only appends, so its past calls stay priced, and Model Rates reports them as
live rows the catalog does not name. Drop a model before Deploy All has appended its row and its calls
stay unpriced until a row is appended by hand.

THE RECORD HOLDS THE EXACT ID. Costs and TurnConfigurations name the id the vendor answered on, or the
id sent when nothing came back, and Baseline names the default family's id at the time of the turn. A
family in the record would make two turns on different models read as one. A remembered seat holding
an id from before families reads as the family whose ids share its prefix, so "claude-sonnet-5" opens
on Sonnet (latest); one no family covers stays selected, shown as and warned
about, rather than moved, because a silent move would change what a seat runs on without anyone choosing it.

---

## platform-a-dev-cluster-takes-two-commands-at-once

The Dev(No SLA) Standard_E2a_v4 cluster, one node, answers 429 Too Many Requests when several management commands arrive at once, and Deploy All at Concurrent Deploys 8 sends that many: on 2026-11-26 Heuristics, ContestedQuestions, Instructions and HeuristicScores all retried on 429, and Heuristics ran out of its five attempts, so HeuristicEntries and fnPack were never attempted. DataExplorerClient lets two commands from the app run at a time, whatever Concurrent Deploys says, so the other kinds of row still run eight at once and Data Explorer's rows queue in the app rather than at the cluster. A slot is held for one attempt only, never across a retry's wait. Raising the cap past what the cluster admits brings the 429s back.

---

## platform-set-or-append-matches-columns-by-position

`.set-or-append` matches a query's schema to the table's in full and by position, not by name. A projection that
is a column short is a rejected command, not a partial write with defaults, and a reordering compiles, deploys and
is rejected at run time with a message about two schemas that look identical.

So every writer into a table names every column in the table's order, and the command and the table's schema are
read and changed together. A writer that cannot write its own Logs row cannot write one saying so.

---

## decision-the-function-app-requires-a-token

App Service authentication on the function app requires a token: `requireAuthentication` is true and an unauthenticated request is answered `Return401`.

Every caller already presents one: the desktop as the person signed in, Data Factory as its managed identity. Requests without a token were allowed through only because Event Grid and Communication Services delivered calls to the same app anonymously, and the phone was removed on 2026-10-30. A 401 rather than a redirect, because every caller is a program that cannot follow a login page.

Undoing it lets an anonymous request reach `CheckCaller` again, which refuses it by role, so the role check becomes the only gate instead of the second one. A future channel that cannot carry a token belongs in an app of its own, not in a hole in this one.

---

## decision-the-caller-role-is-written-only-behind-easy-auth

`MAAS_CALLER_ROLE` is written onto the function app only after App Service authentication has been written and read back matching, and never while it is off.

Easy Auth refuses a request without a token before it reaches a function (decision-the-function-app-requires-a-token), but it does not check roles. `CheckCaller` reads the caller's roles from the `X-MS-CLIENT-PRINCIPAL` header and admits only a token carrying `Functions.Invoke`, and that header is only evidence when Easy Auth is on: Easy Auth strips any copy a client sends and writes its own from a validated token. With Easy Auth off the header is whatever the client chose to send, so a role check on that app would admit anyone who typed the role into a header.

So the Call Handler step writes `authsettingsV2`, reads it back, and only a read-back with no differences lets the role through `FunctionAppCallers.MayWrite`. An app created by the step is created without it for the same reason. A failed or differing read-back leaves the role unwritten and fails the row; the functions then refuse every caller, which is the safe direction. Who holds the role is decided by app role assignments, never by this setting.

Undoing the order, or writing the role on an app whose authentication is off, makes every model function, and the Anthropic key and the Costs table behind fnGenerate, callable by anyone who can reach the host.

---

## decision-the-comparison-arms-score-per-turn-and-share-scaffolding

The comparison arms share scaffolding and are scored per turn, so only the memory under test differs.

The transcript arm is what the graph arm is measured against, so anything that changes it without
failing anything invalidates the comparison. Raw turns are injected rather than an evaluator
summary: the graph arm reasons over a raw neighbourhood unaided, and handing this arm a pre-reasoned
view would measure the evaluator instead of the retrieval strategy. Everything wrapped around the
retrieved content is the graph block's, apart from what the two shapes genuinely require, with the
same character budget and the honesty wording copied verbatim, because a paraphrase is a
difference and a reader comparing the arms would take it for retrieval. Without the honesty
instruction this arm speculated where the graph arm declined.

The projection injects the timestamp only. Score, conversation id and interpretation key are kept
out of the prompt as confounds: the score is the ranking algorithm leaking in, the graph arm does
not see its own resolution confidence, and the interpretation key is generated summary text, which
was removed from the graph prompt and must not return on one side only.

Both row shapes, one per turn and one per exchange, are unpivoted into role and text before
scoring. The score multiplies by 2.0 for a user turn, "a user stating something outranks Eve
repeating it". Scored as a collapsed row that weight would land on Eve's words or vanish, and
either moves the baseline. No wording may make a rendered block the limit of what the model may
say: a sentence that told it to answer only from the block made it throw away a retrieval that had
worked.

---

## decision-the-data-factory-pipelines-come-after-the-code-and-the-roles-they-call-with

The trial pipeline row runs after the Call Handler Code and the Data Factory Role Assignment rows it calls with; the factory itself waits on neither the Call Handler nor its code.

The trial pipeline's Web activities post to the function app's host as the factory's managed identity, and the functions they call must be published and must find the invoke role on the token, so it needs the Call Handler Code and Role Assignment Data Factory Call Handler first. The pipelines' commands run as the same identity, so they need Role Assignment Data Factory Data Explorer. The factory row deploys the factory, the linked service and the dataset only, so nothing waits on itself.

The Call Handler names no caller, so it no longer waits for the factory: a new caller is admitted by assigning it the role, not by redeploying the function app.

The costs pipeline row waits on neither the code nor the Call Handler. Its proving capture queries Cost Management, reads the admin key and appends to AzureCosts and AnthropicCosts as the factory's identity, so it runs after Role Assignment Data Factory Resource Group, Key Vault and Data Explorer and after both cost tables, and never after the optional Anthropic Admin Key row: decision-the-admin-key-is-read-by-the-pipeline-at-run-time.

---

## decision-the-foundry-account-holds-no-text-model

1. `evefoundry` hosts no text-generation model. `gpt-5.4-mini` was Sleep's extraction model until 2026-09-29, when extraction moved onto `evefunction_process` and the shared Sonnet baseline; `DeployMicrosoftFoundry.RetiredDeployments` deletes it on every run. Restoring a chat or completion deployment under `evefoundry` is a regression: every text model call goes through fnGenerate.

2. Its one model deployment is `text-embedding-3-large`, declared in `appsettings.json`'s `foundryModelDeployments`. The owner ruled on 2026-10-16 that embedding runs on Azure OpenAI inside the account Eve already has, after a spike timed it at 0.12 seconds in the Eventhouse against 6 seconds for the in-Fabric model. See `decision-every-embedding-is-made-in-the-function-app`.

3. The account itself stays because it holds that embedding deployment. `MainWindow.DefaultFoundryHost` is the host's last resort when nothing is deployed or overridden, not a text model host.

---

## decision-the-graph-is-a-labeled-property-graph

### Ant Trails use occurrence tables, not a property graph

The active memory index is Ant Trails, built from word and verb occurrences rather than model-authored claims. `Nodes` stores one noun occurrence per row and `Edges` stores each verb relationship occurrence; both retain the source turn as `TranscriptId`, the author and the creation time. Repeated occurrences remain separate evidence.

`fnParse` is the KQL parser used by the Extract Nodes pipeline. It applies the published word and suffix lexicons, treats capitalized unknown words as `PROPN`, and does not lemmatize verbs. The pipeline writes to `Nodes` and `Edges`; `NodeFirstAndLastSeen` is the materialized view over `Nodes`.

Enrich recalls prior exchanges by matching parsed prompt nouns against `Nodes`, then joins matching TranscriptIds to `Transcripts`. The current graph does not resolve claims, aliases or accepted facts; those are future memory capabilities.

---

## decision-the-graph-view-receives-data-never-markup

Everything that crosses into the graph WebView crosses as data and is written with `textContent`, never as markup.

Node labels, edge types and attribute values are model-authored text that reached the database by
way of a language model, which makes them the least trustworthy strings in the process. The only
path into the page is `PostWebMessageAsJson`, which the browser receives as a parsed object. It is
never interpolated into script, so there is no `ExecuteScriptAsync` in the host, and the renderer
writes every value with `textContent`, so a label containing a quote and a script tag is drawn as
those characters and not run. That is why the hover card is built by hand: force-graph's own tooltip
takes `innerHTML`, and it stays switched off.

For the same reason the detail rail is native XAML, and every state that is not "a graph was read
and it has nodes" is drawn by `GraphOverlay` in front of the WebView rather than by script
injected into the page. A page cannot report the absence of its own WebView, and a blank canvas
cannot say why it is blank. Adding a state message to the page reintroduces the injection path.

The renderer keeps a pristine clone of each snapshot because `force-graph` mutates inputs in place: it writes layout coordinates onto nodes and replaces link endpoint ids with node objects. Filtering an already-rendered snapshot compares object endpoints against string ids and silently drops every matching edge, so every filter pass reclones from the saved raw data.

---

## decision-the-storage-account-is-created-under-the-declared-name

The call handler's storage account is created by Deploy All under the name a person declares in storageAccountName, and adopted when it is already there.

A storage account name is unique across all of Azure, so no name this engine composes from the prefix can be guaranteed available; the name stays a person's choice. The step checks the declared name's availability before it creates, and a name another subscription holds fails the step with that said plainly, so the person picks another; it never invents one. With nothing declared it adopts the one account the permanent group holds, and stops when it holds several. Adopting is not doing nothing: the step reconciles the settings it owns and confirms it against Azure. Going back to adopt-only means a new deployment cannot be made by Deploy All alone.

---

## decision-the-raw-baseline-is-isolated-in-both-directions

Raw is given the bare prompt and makes one stateless call, and nothing it produces re-enters the system.

Since build 1.2026.1021.1901 the arms run only in run_turn, played from the Testing tab; Chat answers
with persistent memory alone and has no Raw or Transcript section. What follows holds for run_turn's
`none` and `transcript` arms.

Raw is the control arm of the comparison, and its value depends on two properties that nothing in
the type system enforces. Any graph context or interpretation summary leaking in means the control
is measuring the treatment, and the comparison silently becomes meaningless rather than visibly
broken. Raw holds no thread: both comparison arms make one stateless call with their own prompt, and
the rule is that whatever Raw is given is its own prompt and nothing else. It also
makes one call and nothing more, because anything wrapped around a control arm would make it a second treatment.

Nothing Raw produces is recorded as the turn's answer or reaches extraction. Extraction writes what
it learns back into the graph, so feeding it the control would have the graph learning from its own
baseline and contaminating every later comparison. The only answer that may reach the corpus or the
graph is the canonical one, from Submit, which the transcript row carries.

Both are properties of wiring: a change that passes the build can still break either one.

---

## decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it

The speaker's node is keyed `user` (`GraphSpeaker.CanonicalKey`), and the Graph view's keyword walk reaches it but
never steps out of it. Every turn is one person's, so `user` is adjacent to nearly everything, and a walk through it
reaches nearly everything on the next hop: a keyword filter that does that is a slower way of drawing the whole graph.

The rule matches the key as well as the id, because a Nodes row's id can be a hash while only its NormalizedKey
reads `user`; a rule on the id alone looks right and stops working the moment an id is anything else. Seeds are
exempt, so typing `user` still returns the speaker's neighbourhood. The walk defaults to one hop for the same
reason, and a one-hop filter looks correct on a small graph where neighbourhood and component are the same set, so
the counts are asserted at 1, 2 and 3 separately.

---

## decision-the-deploy-tree-is-the-execution-plan

The Deploy tree and its Parents | Children column are the execution plan: Deploy All runs a row once every row
it depends on has finished, and nothing else orders it. The owner ruled on 2026-10-16 that Deploy All runs in parallel;
before then a depth-first walk of the tree was the run order, and sibling order carried dependencies nobody had
declared.

The real structure is a DAG and a tree cannot hold it. Edges the tree cannot draw, the ones that cross tracks,
are declared through `AlsoRequires` and `RequiredBy`, and since those edges are now the whole of the order, a row
that needs another row and does not say so will start beside it and fail. A dependency is declared from both
ends, since an empty column reads as , and the names match row titles exactly so nobody
goes looking for a row that does not exist. A drawn dependency that does not exist is worse than no tree, because a
reader cannot tell which edges to trust, and `DeployTreeEdgeTests` checks each edge against something visible in
the code, such as a constructor argument or a consumed value.

Connections are declared as requirements of the pipelines that address them by GUID. At most four rows run at
once, because Azure and Fabric throttle a burst of control-plane calls from one caller, and the person signs in
once before any row starts so that rows starting together do not each ask. While more than one row runs, every line a
row writes to the Deploy log carries its title.

Column headings are compared against row widths, because a mislabelled column is worse than no
column; two copies of one width drift without anyone seeing it. A filtered tree keeps a matching
row's ancestors as context and never its children, so one match does not become forty rows. There is
no pinned running-step row: row objects are replaced while a deploy is walking them, so a copy of
the running row can disagree with the row it copies, and a duplicate is a second source of truth.
The status line and the spinner in the list are the row itself.

---

`DeployScheduler` holds that order, so `eve-deploy all` and `eve-deploy person` start rows by the same rule; each caller supplies what a row does when it runs, is blocked or finishes.

## decision-the-transcript-row-is-sent-once-with-the-interpretation

One transcript row per turn, sent once, carrying the interpretation, composed by one shared writer.

The prompt buffers onto the turn and the single row goes out at response time, because the row's
payload carries the interpretation and the interpretation is produced partway through the turn. It
is the strongest term in the transcript recall score, five points against three for a literal text
match, so a row sent earlier without it is a silent recall degradation. The enriched prompt arrives
as a parameter, not a field each host remembers to set, so a channel that forgets fails to compile
rather than writing an empty column. A null does not clear it: and
 are different facts, and only the first is worth recording as empty.

The turn stamp is taken by `Transcriber.Begin` before the work, not where the row is written. The
write comes after the arms and the answer, so a stamp taken there is when the answer arrived rather
than when the question was asked, and turns reorder against anything else on a clock.

One row shape serves every channel. A second implementation would not fail anything; it
would work, and would quietly make the two channels incomparable, which is exactly why it is
guarded. A channel that never writes its turns leaves nothing for extraction or recall to read.
Since 2026-10-04 the row is built as a `TurnRecord` by whichever channel took the turn and sent by
one shared function, `evefunction_transcribe`; there is no longer a writer per host. Payload names
and the recall KQL must match case-exactly: KQL dynamic property access is case-sensitive, so a
path that differs by one letter evaluates to null on every row, recall still runs and looks
healthy, and it degrades to literal substring matching. No compiler can see that mismatch.

---

## decision-the-persons-words-and-the-packed-prompt-stay-two-values

A turn carries the person's words and Enrich's packed prompt as two values and never merges them. Submit answers
the packed prompt; the turn's record keeps both, so the Transcript row shows what was asked beside what the model
was given. A turn that was not enriched answers the person's own words, the only case where the two are the same
string, because an empty packed prompt would ask the model to answer nothing.

Both are strings, so a call site that swapped or merged them still compiles and still runs. What it silently
destroys is the record: the question stored would be the packed preamble, and recall and every comparison would
read Enrich's header as what the person said.

---

## decision-recall-packs-chunks-and-falls-back-to-turns

**Superseded in 1.2026.1206 by decision-recall-is-one-list-of-transcripts-and-chunks.** Chunks no longer replace turns wholesale on the whole prompt's vector alone; transcripts and chunks compete on one list.

enrich_prompt reads the person's own chunks beside the turns' recall: query_chunks matches the prompt's vector against each chunk's in Chunks,
the latest of each place in each turn, and keeps the closest at 0.45 or closer, as many as Most Chunks Packed on Enrich Settings says, five by default. When any chunk clears that bar the Packed Prompt carries a Chunks
block, one chunk a line with the day it was said and its kind, newest first, and no turns; when none does, the turns recall ranked are packed as
before. Only the person's side is read, UserSummary, because eve's chunks are her reading of them and fill with build numbers and status lines.
The summarizer is told who spoke, so a chunk names the person rather than "the speaker", and keeps what the person thinks, wants, likes or plans,
since a preference is what a later question most often asks after. Chunks wait on the prompt's vector, read only when it came in time; a vector
that is late or fails, or a chunks read that fails, packs the turns and says why.
- **Made with no cap, recalled with one**: making chunks and recalling them are separate; summarize_turn reads every piece of a long side, PieceLength at a time, each with room for all its chunks, so a document keeps every fact, while recall packs only the top few into the Packed Prompt
- **Owned, and dated beside the words**: the chunk's day is its Created, never its words (decision-a-chunk-holds-no-date), and the summarizer is told that what one speaker asks another to do is the other's, so eve's instructions to the person never read as eve's own plans; the person is named as they signed in, read from their own turns when a turn through MCP does not carry it, and the answer's side is said as the answer, its chunks the claims themselves, since a model wrote it

---

## decision-recall-is-one-list-of-transcripts-and-chunks

**A prompt of several chunks has a list for each (decision-each-prompt-chunk-is-recalled-for), and a word is compared only with the nouns and places a chunk says, never its vector.**

**Since recall reads chunks alone (decision-recall-reads-chunks-alone), only chunks are on the list**: the by-words and by-chunk comparisons run, by transcript does not, and no transcript is a candidate.

Recall compares the prompt three ways, every one by vector, and puts what each finds on one list: by words, the prompt's nouns and places against each transcript, as query_transcript always has, and against each chunk, by the chunk's own vector and by the nouns and places the chunk says in TranscriptEntities; by chunk, the whole prompt against each chunk's vector; by transcript, the whole prompt against each turn's four lanes, the Response's weighed by the Eve weight. A candidate, a transcript or a chunk, is scored by its best comparison, the list sorted best first, nothing under the Similarity threshold, and the best Most Packed of it packed, transcripts and chunks counted together (RecallList, EnrichPrompt.PackList).
- **One scale**: a Word Sum runs past 1, so the words' score is its Word Score, the Word Sum over the sum of every prompt word's rarity weight, which reads on a cosine's 0 to 1; a chunk's words are weighed by their rarity among the chunks, as a turn's are among the turns
- **No double packing**: a chunk whose transcript is packed adds nothing, and neither does a transcript one of whose chunks is, so whichever scored higher goes in
- **Three comparisons for the dissertation**: each packed item names what earned it, Word Score with its words or prompt with its similarity, so a run says which comparison found the answer

**Breaks if undone.** Back to chunks on the prompt's vector alone, recall ignores the nouns, places and rarity the graph and the pile were built for, and a long multi-part prompt, whose vector sits near no single fact, packs no chunk at all.

## decision-a-summary-is-kept-a-chunk-a-row-in-one-table

embed_turn splits each speaker's summary into its chunks and sends each as a Chunks row with its own vector, its kind, its place in the summary
and the time the turn was said; the Prompt's chunks and the Response's share the one table, told apart by Author (UserSummary or EveSummary), as
TranscriptEntities tells its speakers apart. A chunk is whatever one line of a summary holds, so its kind is a column, fact, opinion, preference
or plan as the summarizer marks it, and not a table of its own: a table per kind would be the same shape four times, read four times by recall
and cleared four times by purge.
One vector for a whole summary blurs a dozen chunks
together, and a chunk-sized match is what a question about one thing needs: the grain MemoryAgentBench's Conflict Resolution showed was missing.
Created is when the chunk was said, not when it was summarized, so attribute history reads chunks in the order they were told. The one-field
summaries keep the words alone and stay on Transcripts' rows while recall still matches them.
---

## decision-enrich-prompt-keeps-what-it-packed-in-its-own-table

A chat's Packed Prompt is kept by enrich_prompt itself, one PackedPrompts row per person and prompt sent through the records hub, and
Transcripts shows it beside the turn whose Prompt matches the same person's words, the latest kept before the turn. send_event is not
asked to carry it: in a chat the answer is written by the chat's model between the two calls, and a model asked to paste the Packed Prompt
back costs tokens and can change it. Joining at read time, not in embed_turn, means a turn recorded before its PackedPrompts row has landed
still finds it later. A person who says the same words twice is shown the packing nearest before each turn. The table is keyed by person
and words, not by turn, so a purge for one person does not reach it until it carries a turn id.

---

## decision-token-counts-split-input-and-output-with-cache-inside-input

Input and output are counted separately, cache reads and writes sit inside input, and thinking is subtracted from output.

Every character injected into a prompt is paid for on the way in, on every turn, whether or not it
is relevant. Output volume is a property of the answer, not of the retrieval strategy. Collapsing
the two into one number hides the thing the comparison exists to measure.

Anthropic's `input_tokens` counts only what was sent uncached. `inputTokens` is the sum of uncached,
`cache_read_input_tokens` and `cache_creation_input_tokens`, so it means everything that went over
the wire. The two cache numbers are a breakdown of it rather than an addition to it, and are kept
apart only because they are priced in opposite directions. Add either to the total and the same
tokens are counted twice; read `input_tokens` alone and a cached prompt is under-reported almost to
nothing. Thinking is likewise a breakdown of output, so it is subtracted from `OutputTokens`, which
then means the visible answer alone.

There is one `TokenLedger` per approach, passed explicitly rather than held in ambient state. The
arms run concurrently, so an ambient accumulator would mix them and the mixing would be invisible.
Every model call is charged to the approach that caused it. Let any of them land in a shared bucket
or another arm's and retrieval reads as no more expensive than doing nothing, which inverts the
finding the experiment exists to produce. Nothing in the type system enforces this, so the tests
assert the wiring against source text.

---

## decision-transcribe-is-part-of-deliver

Transcribe is the second half of Deliver, sent by one function, reached by identity.

The owner's ruling, 2026-10-04. The turn is four stages: Receive, Enrich, Submit, Deliver. Transcribe
was never a stage a person waits through — it is what Deliver does after the answer is already in
front of them. Drawing it as a fifth stage made the chat claim the turn was unfinished when it was
finished, and made every channel responsible for its own record.

One function, `evefunction_transcribe`, sends the row for every channel, the way every channel
already calls `evefunction_enrich` and `evefunction_process`. Two channels composing their own
rows was not a hypothetical drift: when the desktop and the phone did, they wrote different field
sets, under different environment variable names, against the same hub. The fuller shape won and
the function owns it, so a field added for one channel cannot go missing on another.

The record carries how delivery went, because it is now written after the answer is delivered and
that outcome is a fact about the turn worth keeping. A failed record is logged as an error naming
the turn and never holds or fails the turn; there is no retry, because a person is not waiting and
a lost row is cheaper than a stalled answer.

The owner's ruling, 2026-10-05: everything RBAC. Nothing reaches `eveeventstream` with a key or a
connection string — not the function, not the desktop, not the call handler, not a
deploy step. The custom endpoint's Entra ID authentication is the only way in, at audience
`https://eventhubs.azure.net/.default`, proven live on 2026-10-05 for both describe and send. An
earlier comment claiming an identity attempt here failed with invalid-audience is no longer true.
Access is governed by Fabric workspace membership, not by an Azure RBAC scope: the namespace is
Fabric-managed and is not a resource in the subscription, so there is no scope on which to assign
an Event Hubs Data Sender role.

---

## decision-transcripts-started-fresh-on-2026-10-15

The owner ruled on 2026-10-15 that the captured turns were not worth porting into the new Transcripts shape: they will
be replaced several times before testing. The Eventhouse step empties Transcripts, alters it to the new shape and
empties Nodes, Edges, LearnState, Learnings, HeuristicScores and TurnConfigurations, because every one of them names
a turn and would otherwise point at nothing. Costs and Logs are kept: they record what happened, not what was said.

The other tables are emptied first and Transcripts is reshaped last, so a run that stops part way still finds the
old shape and runs again. It runs only when Transcripts is exactly the shape every row had before that day, so a
second deploy changes nothing, and an unknown older shape still stops at the schema conflict check rather than being emptied. This is the
one place a deploy deletes rows, and it is here because a person ordered it, not because a schema did not match.

---

## decision-tuning-numbers-stay-out-of-the-diagram

The threshold, the round limit and the timeout stay out of the diagram.

They are turned in response to what the corpus shows: an acceptance bar that proves too harsh, a
round ceiling that proves wasteful, a timeout that proves tight. A contract diagram that had to be
redrawn to change one of them would make tuning an act of architecture, and the drawing would go
stale the first time somebody tuned without redrawing.

So `completion.py` is the only place they are written down, and the test that pins them pins the
declarations rather than comparing them with a picture. What the diagram does say about Refine is
what the stage is for, not what it is set to.

---

## decision-what-a-log-row-must-and-must-not-say

An idle pass writes no row, a failure always writes one, and nothing is hidden from a reader.

 and "this failed" are opposite facts about the system. A reader who cannot tell
them apart either investigates a healthy system every morning or ignores a broken one. The two are
told apart by the absence of a row: a failure cannot be mistaken for an idle pass if an idle pass
writes nothing to mistake. So a failure writes a row on the Failed path as well as the Succeeded
one, and a logger on the Succeeded edge alone leaves a failed pass silent, which is the case where
the row matters most. Whether the schedule is alive is Fabric's run history to answer.

A run that extracted something writes a per-row detail log inside the loop, chained behind the
attempt log, rather than one summary row. A summary proves the pipeline runs; it does not say which
transcript was read, which keys were new, or what the model returned that was thrown away, so a wrong
extraction and a right one leave the same evidence. A detail writer that ran once per pass could
only describe the last transcript of the batch. Rows group by the run id, which is the `LogId` up to
the first pipe; the presence of a pipe is what makes a row a detail, so a new pipeline that follows
the convention groups correctly without a list to update.

Consecutive identical rows collapse into one line with a count and a range, and are never hidden.
Hiding them lies by omission: a reader cannot tell.from "did
not run at all". The Logs tab must never scope by session or conversation. A pipeline row's
`ConversationId` is provenance, not session, and the tab shows the system's rows, not the session's,
because the reader was not present for any of it. One renderer, `GraphRowRenderer.RenderLogs`,
escapes every row and renders every row handed to it, so escaping cannot diverge between writers and
a transcript containing a quote cannot end a literal and change the command being run.

A failed Deploy probe's working line is an ERROR row only when that line names a difference or failure. On 2026-10-03 a failed Sleep Scheduled Pipeline had only the summary at ERROR while the useful sentence, `GET jobs/Pipeline/schedules -> absent`, sat at Info; promoting every confirmed probe would bury the actual finding under clean checks.

---

## platform-the-graph-page-loads-three-js-r159-before-the-graph-bundle

The graph page loads its own three.js, pinned at r159, before `3d-force-graph`. The graph bundle carries its own three.js and does not expose it, so the label sprites need a second copy; three.js warns about multiple instances and still works, because its scene graph checks duck-typed flags (`isObject3D`, `isSprite`) rather than `instanceof`. The order matters: three.js first, so the graph bundle does not overwrite the global. r159 is the last three.js with a UMD build (removed at r160), so the pin is a dead end, not a version to bump; moving past it means moving the page to modules.

---

## platform-a-stopped-data-explorer-cluster-does-not-resolve

A stopped Azure Data Explorer cluster does not answer with a status: its host name stops resolving. Every read fails
with `HttpRequestException: No such host is known (evedataexplorer.westus3.kusto.windows.net:443)` over a
`SocketException` 11001, which reads as the network being down or the address being wrong, and is neither. So
host-not-found against a `*.kusto.windows.net` host means stopped, and `DataExplorerStoppedFailure` is the one place
that decides it. A query does not wake the cluster; only an ARM start does, which is Prepare's blocking step. Auto-stop
parks a cluster that sees no queries or ingestion for days, and tenant automation can stop it sooner.

---

## platform-data-explorer-auto-stop-is-five-days-and-only-on-or-off

Azure Data Explorer's auto-stop stops a cluster after five days with no queries and no ingestion; the period is fixed
by Azure and cannot be shortened or lengthened (Microsoft Learn, "Automatic stop of inactive Azure Data Explorer
clusters"). The only control is the cluster property `enableAutoStop`, true by default. Eve does not set or check it:

they already do it". Do not add an idle-period setting or an on-off choice: there is nothing for the first to reach,
and Prepare starts a stopped cluster either way.

Auto-stop cannot explain a cluster found stopped the morning after it was used: that is well inside five days. In this
tenant the stopper is Microsoft's governance automation: see platform-the-tenant-stops-the-cluster-every-morning. Whatever stops
it, Prepare starts it.



---

## platform-a-packaged-app-cannot-install-into-appdata-or-register-an-any-user-logon-task

The desktop is an MSIX package, and what it and the processes it starts write under AppData goes to the package's private copy, which no other
process sees. So eve-service, published to %LOCALAPPDATA%\eve on build 1.2026.1215.514, would have been a path Task Scheduler could not
find. It is installed beside the clone instead, in `eve-installed`, as `maas-packages` is. The first install then failed with "Access is
denied" from `schtasks /SC ONLOGON`: a logon trigger that names no account fires for any user, and only an administrator may register that.
The task is registered from XML whose LogonTrigger and Principal name this account, at LeastPrivilege, which a standard user may do.

What breaks if undone: an install under AppData reports success and starts nothing at the next sign-in; an ONLOGON task with no account is
refused on every machine where the owner is not elevated, which is every start of the desktop.

## decision-the-desktop-writes-its-sign-in-where-the-service-reads-it

The desktop and eve-service share one browser sign-in, its record in %LOCALAPPDATA%\eve and its tokens in %LOCALAPPDATA%\.IdentityService. The
desktop is an MSIX package, so without a declaration its writes there go to the package's private copy and the service never sees them, which is
why the owner was asked to sign in from the tray while the desktop was signed in. Package.appxmanifest excludes those two folders from write
virtualization, Windows 11's flexible virtualization, under the restricted capability unvirtualizedResources; an older Windows ignores it.

What breaks if undone: the desktop's sign-in stays where only it can read it, and the service asks for a second sign-in. Opening the manifest
in Visual Studio's designer has been reported to drop unvirtualizedResources, after which the package is refused for naming excluded folders
without it; the manifest is edited as text.

## platform-a-scheduled-task-ignores-a-run-asked-for-by-its-own-child

eve-service updates itself by starting a script and exiting; the script waits for it to end, swaps the folders and starts the new copy.
The script is a child of the task's process, so Task Scheduler still counts the task as running while the script runs, and the task's
MultipleInstancesPolicy of IgnoreNew drops a `schtasks /Run` the script asks for. Build 1.2026.1215.754 swapped itself in on the owner's
machine and then nothing started: no tray icon until the next sign-in. The script starts `eve-service.exe` itself instead.

What breaks if undone: every self-update leaves the service stopped until the owner signs out and in again.

## platform-a-package-version-part-has-no-leading-zero

An MSIX package version is four numbers, and Windows refuses to register a package whose part starts with a zero:
`1.2026.1021.0816` fails with DEP0700. So a build cut before 10:00 Central writes
its hhmm without the leading zero (0816 becomes 816, 0905 becomes 905), and a branch cut in January to September
does the same for monthday (0105 becomes 105). The branch name keeps all four digits; only the manifest drops the
zero. Without this, every morning round's first local deploy fails before the app starts.
---

## platform-the-tenant-stops-the-cluster-every-morning

The cluster is stopped every night at about 06:45 UTC (00:45 Central): Logs show it found stopped from 06:45Z on 16 December
2026 and failing from 06:46:40Z on 21, 06:47:59Z on 22 and 06:47:58Z on 23 December. In October the stop came at 08:50 UTC
from `MCAPSGovernance-AutomationApp`, Microsoft's cost-governance automation for this tenant, as the cluster's Activity log
showed on 18, 19 and 20 October; the Activity log names who stops it now. It is a Microsoft policy that cannot be changed or
exempted, and nothing in the deploy can switch it off; `enableAutoStop` has no bearing on it.

So every night the cluster is gone for 20 to 25 minutes, until the wake's Prepare starts it; Prepare writes a Logs row of Type
prepare each time it asks for a start, so the outage's end is read. A stopped cluster's host does not resolve, so every tool
answers DataExplorerStoppedFailure's sentence, and triage_errors files the host-not-found rows and the timeouts in the ten
minutes before them as one cause, "Error in Data Explorer: stopped". The owner chose to live with the stop rather than
schedule a start. Do not chase the overnight stop again, and do not read a failure from evefunctionapp in that window as a
defect: those are callers asking while the cluster is stopped or still coming up.
---

## platform-set-or-replace-needs-table-admin

Kusto's `.set-or-replace` needs table admin; the `ingestors` role does not cover it. Without it the
LearnState watermark advance is refused with a 403 and every Learn pass fails after doing its work.

The grant is scoped to the LearnState table, because database admin would let the caller drop any
table.

---

## platform-easy-auth-refuses-every-client-unless-the-policy-is-written

App Service authentication refuses every valid token with an empty 403 unless
`validation.defaultAuthorizationPolicy` is written, even with nothing restrictive in it.

Microsoft's page says an unset `allowedApplications` lets any client in the tenant through. On
evefunctionapp (Flex Consumption) the authsettingsV2 body without a policy showed in the portal as.with none listed, and a token with the right
audience, issuer and `Functions.Invoke` role was refused before the function ran. Choosing "Allow
requests from any application" wrote `defaultAuthorizationPolicy: { allowedPrincipals: {} }` and
`jwtClaimChecks: {}`, and the next turn went through.

So the deploy writes both objects explicitly and treats an absent policy, or any `allowedApplications`
list, as a difference. Do not add the desktop's sign-in client to `allowedApplications` instead: the
role in the token is the check, and a list would need every caller's client id kept in step by hand.
An empty 403 from the function app is this, not a missing role, which Eve's code answers with a 401
that names the reason.

---

## platform-json-elements-do-not-outlive-their-document

### A JsonElement does not outlive its JsonDocument

`JsonDocument` rents its buffer from a pool and returns it on `Dispose`. A `JsonElement` is a cursor
into that buffer, not a copy of it. `rows.EnumerateArray.ToArray` materialises the *enumeration*,
not the values: every element in that array still points at a buffer that `using` has already handed
back. The first read afterwards throws

```
System.ObjectDisposedException: Cannot access a disposed object.
Object name: 'JsonDocument'.
 at System.Text.Json.JsonElement.get_ValueKind
```

and nothing before that read fails, so the mistake survives compilation, review and the whole test
suite. It only shows up when the code meets a real response.

This has now been made twice in this repository against the same Kusto v2 response shape:

- `GraphStore.ReadTable` returns rows and guards itself with `.Select(row => row.Clone)`.
- `HeuristicsStore.ReadPrimaryTable` returned the same shape without the clone, and the Heuristics
 tab read as.for two days, catalog and Learnings both empty, while the Eventhouse held all seven seed rows.

**A helper that parses a response must not return `JsonElement`.** Return the values. `HeuristicsResponse`
flattens the primary result table to `string?[]` per row inside the `using` scope and hands those out;
`TranscriptStore` keeps the whole parse inside the scope and builds its records there. Either is
safe. `Clone` is safe too, but it is one word that a later edit can drop without any signal, which
is how this happened.

The signature is the tell: if a `private static` method body contains `using var … = JsonDocument.Parse`
and its return type names `JsonElement`, read it carefully.

---

## platform-kql-string-ordering-uses-strcmp

### KQL string ordering uses `strcmp`

For a deterministic one-way pairing of two string values, use `where strcmp(name, name1) < 0`. A live Eventhouse query using `where name < name1` failed with `General_BadRequest`; the equivalent `strcmp` comparison executed successfully on 2026-10-12.

---

## platform-kusto-clients-clone-rows-and-retry-only-transient-statuses

A Kusto reader hands back rows that stop being valid once the reader moves on, and only transient
statuses may be retried.

A `JsonElement` is a cursor into a `JsonDocument`, not a copy, and `JsonDocument.Parse` rents its
buffer from a pool. A `using` on the document returns that buffer when the method returns, and the
rows already handed out throw.on the first field read. It looks
intermittent and is not: an empty result never dereferences anything, so the defect appears on the
first day there is a row to show. `KustoTable` clones each row so it owns its bytes, and every
store reads through it.

Which statuses are transient is a fact about the service, in `KustoRetry.IsTransient`: 408, 429,
500, 502, 503 and 504. The blanket `>= 500` retries 501 and 505, which are permanent, and 505 is
live here because every caller pins HTTP/1.1. Leaving 500 out is worse: it is what Kusto returns
for a cold start or resource pressure, and giving up on it returns an empty result that reads. With no error, in recall and in the Logs tab.

Waiting is separate from the fact. A single ingestion runs at a time, so a throttled append clears
about ten seconds later, and a budget shorter than that retries while the answer is still no.
Kusto sends no `Retry-After`, so backoff is computed. Fabric capacity exhaustion is also a 429 and
no retry reaches it; retrying harder makes it worse. Read frequency counts as much as read cost.

---

## platform-a-materialized-view-admin-reads-back-from-its-own-show

A view's admins are granted with `.add materialized-view V admins` and read back with
`.show materialized-view V principals`, whose Role column Microsoft documents as `Materialized View V
Admin`. On build 1901's first deploy the grant ran and the read-back reported Absent with no rows
logged, so the documented form is not yet proven against the deployed cluster. The matcher accepts
any view-scoped admin row (`Materialized View …` naming this view, the view with its database, or no
view) for the grantee's app id or object id, and never a `Database …` row, which a view's answer may
also list. An Absent read now logs every row it saw.

Do not tighten the match back to one exact string until a deploy log shows the row the cluster
actually writes; an unproven exact match fails a grant that was made.

---

## platform-kusto-grants-use-add-never-set

A Kusto principal grant must be added, because setting replaces the whole list and revokes
everyone else.

`.set` removes every other principal on the role. On a re-deploy that would revoke every other
grantee's access to the same database, so every grant in this repository
is `.add database ['db'] role ('principal') 'description'`.

Kusto roles are not ARM role assignments. They are granted with a control command against the
Eventhouse's own endpoint and read with `.show database principals`, and they must never be
declared with a `grantedBy` that names an ARM applier: `DeployAccess.GrantsFrom` would sweep the
grant into the role-assignment applier, find no ARM role named `viewers` and fail the step.

Two more surprises sit in the same command. `viewers` and `ingestors` are not supersets of each
other, since `ingestors` allows ingestion , so a step that grants only
viewers reads fine and fails with 403 on the first `.set-or-append`. And the grant says `viewers`
while `.show database principals` reports `Database {databaseId} Viewer`, so a probe searching for
the command's own word never finds a grant that is held and shows a healthy resource as red. The
principal can be an object id or an app id; a freshly created identity may not resolve at first.

---

## platform-kusto-keywords-cannot-be-let-names

A KQL keyword cannot be the name of a `let`, and the error never says which word is wrong.

`let last = owed | summarize arg_max(IngestedAt, TurnId);` is a syntax error. `last` is a KQL keyword, so
the parser stops at the binding and reports `Syntax error: The incomplete fragment is unexpected` with a
`General_BadRequest` and no line, no column and no mention of the name. The same query with the binding
renamed `lastOwed` runs. Measured on 2026-10-03: `SleepQueries.ExtractRange` and `LearnRange` both bound
`last`, and every run of `evepipeline_scheduled` from the moment the parent was created failed at its range
Lookup with that message.

This is worse than it looks from a generated query. The text is assembled from interpolated fragments and
only ever reaches Kusto through a pipeline Lookup, so the failure arrives as an ADF `UserErrorKustoReadFailed`
wrapped around a Kusto `SyntaxException`, and the obvious suspects - the connection, the Lookup's two type
strings, the pipeline parameters - are all innocent. The fastest way to the answer is to pull the query out
of the deployed definition and POST it to the cluster unchanged.

Other short English words that are KQL keywords and have been reached for as binding names: `by`, `on`,
`and`, `or`, `not`, `in`, `between`, `has`, `contains`, `set`, `print`, `range`, `count`, `where`, `order`,
`asc`, `desc`, `true`, `false`, `null`, `bin`, `toscalar`. Prefix or qualify instead of shortening.

It happened again on 2026-10-22: `TestRunTable.QueueQuery` bound `latest`, also a keyword, and every test run failed at advance_test_run's first call, reported as SYN0002 at line 1, position 5. The guard read only pipeline definitions, so a query built in C# was never checked. KustoReservedWords now holds every keyword Kusto.Language's parser refuses as a let name (read from its SyntaxKind list, `earliest`, `latest`, `title` and `query_results` among them), and EveryQueryAdvanceTestRunSendsIsComplete builds each query advance_test_run sends and checks it. A query a function builds in code needs the same test as one a pipeline holds.

---

## platform-materialized-view-admin-cannot-clear-the-view

### Admins on NodeFirstAndLastSeen is granted and the clear is still refused

**What happens.** The function app holds admins on NodeFirstAndLastSeen (the deploy reads it back as granted on 2026-10-23 at
08:44 and 13:14), and a test case's Purge step still fails on `.clear materialized-view NodeFirstAndLastSeen data` with 403
UnauthorizedTableAccessException: the principal. The clear writes
the view's hidden backing table, which the view's own role does not cover.

**Why it surprises.** Learn documents Materialized View Admin as the role for a view, and the grant row was added for
exactly this command. Any purge that runs as an identity without database admin leaves the graph view full,
which is why the function app holds database admin (decision-a-trial-purge-step-runs-the-shared-purge-in-process).

## platform-kusto-create-merge-adds-a-renamed-column-at-the-end

### A renamed column is a new column to.create-merge, and a positional write then fails with a bare 400

**What happens.** `.create-merge table` adds any declared column the table lacks and never drops or renames one. When
Experiments became Evaluations, the schema file declared `EvaluationId, EvaluationVersion, Evaluation, RunNumber` where
`ExperimentId, ExperimentVersion, Experiment, RepeatNumber` had stood, and Deploy's `.create-merge` appended the four
new names at the end. Trials held 23 columns while the app wrote 19. `.set-or-append` matches columns by position, so
every queued trial was refused with.and no reason: not in
the response, and not in `.show commands`. The rows run alone as a query succeeded; the same write ending `| take 0`
was refused whatever single value was held plain. `Trials | getschema` showed the 23.

**Why it surprises.** Deploy reports the table ready, the declared schema in the repository is right, and reads keep
working, because a query names its columns. Only the write fails, and it says nothing about why.

**Why Deploy missed it.** A table row was confirmed when every declared column was present; a live column nothing
declared was allowed on purpose, because `.create-merge` never removes one. That tolerance is exactly what let Trials
read CONFIRMED with four leftovers ahead of its new columns.

**The rule.** A table row is CONFIRMED only when its live columns are the declared ones exactly: the same names and
types, no others, in the declared order. Running the row conforms it without a hand step: after its commands it runs
`.alter table` with the declared columns, which keeps every declared column's data, restores the order and drops every
column nothing declares then "if data must be lost then warn,
get approval, then do it". An empty leftover or a reorder goes ahead; a leftover that holds values is named with its
count in a question, and dropped only on Discard and continue. Where nobody can be asked, the row stops. Rows
themselves are never deleted.

**Where it lives.** `GraphSchemaScript.SchemaDifference` and `DeployDataExplorerTable` (its check and `ConformAsync`);
`eve-graph-schema.kql` declares the tables; `KustoCommandDiagnosis` runs the checks and zero-row probes after a 400.

---

## platform-kusto-throttles-a-command-before-it-runs

### A 429 on a command means it did not run, so it is safe to send again

**What happens.** On the Dev cluster the ingestion capacity is 1. A test run plays its arms at
once, and each arm writes rows (TurnConfigurations, TestRuns), so two
`.set-or-append` commands land together and the second is refused with HTTP 429 and
`ControlCommandThrottledException`: "The management command was aborted due to throttling. Retrying after some
backoff might succeed." Microsoft Learn, Capacity policy, Management commands throttling.

**Why it surprises.** `NonRetryingKustoClient` sends every request once, because a retried append that timed out
may already have written its row. A throttle is not that case: the command was turned away at admission, so it
never ran, and an arm that failed on it failed for nothing.

**The rule.** The writes a test run makes go through `KustoThrottle.SendAsync`, which sends again only on 429,
waiting 2, 5, 10, 20 and 25 seconds, about a minute in all; anything else, a timeout or a 5xx included, comes back
on the first answer. Costs and Learn writes stay on one send, as the eve-interface README states.

**Where it lives.** `KustoThrottle` in eve-functions; `KustoRetryTests` pins which statuses are sent again and the
length of the waits.

---

## platform-kusto-throttles-the-log-write

### Kusto throttles the log write, and a throttled write used to vanish

**What happens.** Eventhouse answers a burst of control commands with HTTP 429. A Fabric
`AzureDataExplorerCommand` activity with `retry: 0` fails immediately on that 429. Where the next
activity depends on the `Completed` edge — which is how the scheduled parent is wired, so that a
missing log line cannot stop a pass — the failure is swallowed and nothing is written anywhere.

**Why it surprises.** The pass looks healthy. The run history shows the activity red, but the pass
green, and the Logs table simply has no line for it. The watermark WARN written by.was the line that went missing: the one line whose whole purpose
is to tell the owner the state was repaired.

**The rule.** Every activity that writes to the Logs table carries a retry policy (currently 3
attempts, 30 seconds apart). A log write is the same row every time, so retrying it cannot create a
second truth — unlike a call to a model, which must stay at `retry: 0` because two calls for one row
would both reach the raw table.

**Where it lives.** `FabricPipelinePublication.RetryFor` decides, by whether the command names the
Logs table; `ThrottledLogWriteTests` pins it across all three pipelines.

---

## platform-materialize-does-not-cache-a-print-rooted-expression

`materialize` does not cache an expression rooted in `print`, and a union over one is re-run per leg.

`evefunction_dissect` was written as `let base = materialize(print s = prompt | extend. );` followed by a union of
twenty-nine legs, each `base | project.`. Every leg re-ran the whole of `base`. Measured on 2026-10-06
against `eveeventhouse`: one leg 0.48 s, five 0.84 s, ten 2.19 s, twenty 4.08 s, twenty-nine 6.25 s - linear
at about 0.21 s a leg - and twenty-nine legs that each did nothing but `base | project Question = "x"` still
took 4.72 s. The work is in `base`, not in the techniques, and `materialize` did not stop it repeating.

The reason is that Kusto's cost model decides what is worth caching, and a `print`-rooted expression has no
table behind it, so it is judged cheap and inlined whatever `materialize` says. Nothing in the response says
this; the query simply gets slower in proportion to how many times the name is mentioned.

Two ways out, one of which is a trap:

- Packing `base` into a single dynamic scalar with `toscalar` and unpacking it per leg. With a toy bag of
 three fields twenty-nine legs ran in 0.33 s. With the real bag of seventy-nine fields the same query took
 **35.7 s**, because the scalar is re-evaluated at every field reference and there are seventy-nine of them
 in each leg. Do not reach for this.
- Computing every result inside the one pipeline as elements of a packed array, then `mv-expand`ing once.
 The name is then mentioned exactly once, so there is nothing to cache and nothing to repeat. This is what
 `evefunction_dissect` does now, and it runs in 0.65-0.88 s.

The shape that makes the second work for both single-answer and many-answer results: build one property bag
per answer, give a many-answer bag an `items` array, concatenate them all, `mv-expand` the bags, then
`mv-expand coalesce(f["items"], pack_array(""))`. A bag with no `items` key expands exactly once and falls
back to its own fields, so one projection serves both kinds. `mv-apply` nested inside `mv-apply`, and
`mv-apply with_itemindex`, both work inside such a pipeline, which is what makes it possible to keep the
per-item scoring that the union legs used to do with `mv-expand`.

---

## platform-sas-uploads-must-not-carry-an-authorization-header

A SAS URL already carries its authorisation, and adding a bearer header makes the upload fail.

`UploadForIngestion.UploadAsync` puts a file into the cluster's temporary storage through a SAS URL,
which carries its own credential in the query string.
Azure Storage rejects any request that also presents an `Authorization` header it cannot parse,
with 401 `InvalidAuthenticationInfo`. That error names authentication and reads as a broken token
rather than as one token too many.

Setting `request.Headers.Authorization = null` does not suppress the header. `HttpClient` merges
`DefaultRequestHeaders` into any request that has not set them, and null leaves the header unset
rather than marking it absent, so the ARM bearer token goes out anyway. That is why `UploadAsync`
takes no `HttpClient` and builds its own with no default headers or handler chain: there is no
client there that could be carrying a token. Do not add the parameter for convenience.

---

## platform-two-leftouter-joins-on-one-column-name-are-a-badrequest

### Two leftouter joins on the same column name are a BadRequest

The Eventhouse answers `General_BadRequest` — with no line, no column and no useful
message — when a query does this:

```kusto
| join kind=leftouter possessives on word
| join kind=leftouter firstpersons on word
```

The first join brings the right side's key across as `word1`. By the second join there
are two candidate columns whose name starts `word`, and `on word` no longer resolves.
The error does not say so.

Join once to a list that carries the distinction as a column, and decode it afterwards:

```kusto
let entries = HeuristicEntries
| where Id == heuristic and Timestamp == version
| distinct word = normalized, Kind;
| join kind=leftouter entries on word
| extend possessive = iff(Kind == "possessive", word, "")
| extend firstperson = iff(Kind == "first person", word, "")
```

This is why `HeuristicEntries.Kind` is a stored column rather than two heuristic Ids.
Two Ids would have meant two joins, and two joins do not run.

The bisection that found it, in case a `General_BadRequest` ever has to be chased again:
`mv-expand` alone ran; one join ran; two joins failed. Cut the query down until it runs
and add back one pipe at a time — the message will never name the pipe for you.

---

## platform-winui-surprises-that-cost-a-launch-or-a-keystroke

WinUI behaviours that already cost us a crash on launch or a swallowed keystroke, collected so they are not rediscovered.

Markup that gives a control an initial value raises that control's event during the XAML parse:
`SelectedIndex="2"` raises `SelectionChanged` and `IsChecked="True"` raises `Checked`. The generated
`Connect` assigns each `x:Name` field as it goes, so every control declared later in the markup is
still null when the handler runs, and a null dereference inside an `async void` is an unhandled
exception on the constructor's own stack. The app dies at launch. Initial values are set after
`InitializeComponent`, and a handler refuses to act until a ready flag says the controls exist.

A `TextBox` with `AcceptsReturn` handles Enter itself and marks `KeyDown` handled, and a `KeyDown`
attribute in XAML only subscribes to events still unhandled, so the handler is never reached for a
bare Enter. It has to be `PreviewKeyDown`, which tunnels before the box sees the key. Ctrl+Enter is
read by the box as a command and inserts nothing, so the handler puts that break in itself. Tests
over the Enter decision passed while the handler was unreachable; the subscription is pinned too.

`TextTrimming` draws an ellipsis only when the last visible line overflows horizontally. `MaxLines`
cuts vertically and draws no mark, so a field ending at its own newline looks small rather than
truncated. The truncation mark goes into the string, and a reader never has to know the control's
rules to know whether they are seeing all of a field.

A horizontal `StackPanel` measures its children with unbounded width, so `TextWrapping="Wrap"` has
nothing to wrap against and the text clips mid-word. The prompt sits in a `Grid` with a star column.

`Task.WhenAll` does not start tasks; enumerating the sequence does, and each item runs synchronously
on the enumerating thread until its first suspending await. A sweep over deploy steps started from
the UI thread freezes the window before the first request leaves, so it is started with `Task.Run`
and whatever it writes is marshalled back.

Code that needs a value from an `App.xaml` resource reads that resource and throws on a missing key
rather than falling back to a hardcoded default, so a renamed key breaks at the first render.

---

## platform-data-explorer-stops-itself-only-after-five-idle-days

Azure Data Explorer stops a cluster on its own only after five days with no query or ingestion (enableAutoStop, on by default; Microsoft Learn,), and never starts one again by itself. A trial therefore needs no wake of its own: Play writes the trial's Trials row, which needs the cluster running, and a playing trial queries it every call, so it cannot go idle mid-run.
- **Where a stop comes from**: five idle days, or a person; a cluster found stopped at launch is woken by Prepare, which the desktop calls

## incident-durable-functions-took-the-function-app-down

On 2026-11-07 the first deploy of run_evaluation's Durable bindings (#45) took the whole function app down: Prepare stopped
answering, then Enrich and fnGenerate answered 500 with an empty body, and the portal's detectors redacted the exception. Queue and
table private endpoints, which Durable needs, did not bring it back, nor did a restart; deploying the code from before #45 did.
The Durable bindings are out of eve-functions' build (`EvaluationFunctions.cs` is kept, not compiled), so Play's call to
start_evaluation is refused until they return.
- **Lesson**: a new trigger type or extension changes how the host starts, so it ships alone, on its own pull request, and is
 proven by a chat with memory, not only by its own functions appearing in the portal's list
- **Before it comes back**: read the host's own start-up error first, because nothing Eve writes runs early enough to see it

## incident-a-deploy-that-stops-a-trigger-across-its-minute-loses-that-run

The night of 2026-12-22 the nightly pipeline never ran and nothing said so: a GitHub deploy stopped evetrigger_nightly at 07:46:56 UTC to rewrite it and started it again at 07:47:22, and a schedule trigger that is stopped at its minute skips that run and does not make it up. Every deploy rewrote every trigger, unchanged or not, so with deploys every few minutes any schedule could fall in the gap. WriteWithTriggerAsync now leaves a running trigger alone when it already holds the schedule (DataFactoryTriggerRules.HoldsSchedule) and writes only the pipeline, which the factory accepts while its trigger runs; when a trigger is rewritten, a run due inside the stop is logged as an error (MissedRuns), so it reaches the queue.
- **Lesson**: stopping a trigger is not free; touch it only when it changes, and say when a stop cost a run

## incident-a-future-dated-seed-suppressed-a-real-save

### A seed stamped at a round future time suppresses a real edit

`meaningful` was seeded at `datetime(2026-10-08 00:00:00)` because a round number reads well in a
schema file. At the time it was applied the clock said 2026-10-07 23:30 UTC, so for half an hour the
seed row was in the future.

Every reader of an Analyze heuristic resolves a version with `summarize arg_max(Timestamp, *)`. A
version saved from Configure is stamped `DateTimeOffset.UtcNow`, so for that half hour a genuine save
landed *behind* the seed, appended cleanly, reported success, and changed nothing. Nothing failed and
nothing said so: the new entries were in `HeuristicEntries` under a Timestamp no query would ever ask
for.

**Seed a versioned row at a time that has already happened.** Round numbers are fine as long as they
are in the past. The same trap waits for any table whose latest row wins: `Heuristics`,
`HeuristicEntries`, `SleepState`, and the graph's resolved reads.

---

## incident-a-doubled-quote-drops-the-apostrophe

A doubled single quote escapes a quote only inside a verbatim `@'.'` literal. In a plain `'.'` literal Kusto reads `'I''m'` as two adjacent literals and joins them, so the value is "Im" and the query succeeds about the wrong text. Kusto's own rule is a backslash before the enclosing quote, and adjacent literals are combined (learn.microsoft.com, the string data type). Every quoted value went through `KustoText.Escape`'s doubling until 2026-11-21, when Test: fnParse showed.as "Im" and "Rigbys": fnParse, the graph and memory lookups, purges, logs, costs, heuristics, Test: fnPack's replay and fnEmbed's prompt in the function app had all dropped apostrophes without an error. Only the word-list import, which prefixed `@`, was right. Write a literal with `KustoText.Quote`, and never with a quote of your own.

---

## incident-a-kql-literal-must-escape-control-characters

A KQL string literal must escape control characters, because a raw newline or tab can break the statement.

A Kusto command built by concatenating quoted literals breaks on raw control characters. Escaping only backslash and quote is not enough: model or transcript text can contain C0 control characters, and a raw newline inside the literal is parsed as a statement break rather than as part of the value. That turns valid text into a failed write, or worse, changes where the command ends.

Every command built this way therefore goes through `KustoText.Quote`, which escapes backslash and quote first, names `\n` `\r` and `\t`, and writes every other control character by code point (`\uXXXX`). One writer for the desktop and the function app, so the trial's writes and the desktop's cannot drift into different literal rules for the same tables. The rows sent through the Event Hub are JSON and need none of this.

---

## incident-a-single-deploy-step-recorded-nothing

A single deploy step recorded nothing, and the app had no id to call.

On 2026-10-05 the Transcribe Function step was pressed on its own. It published the function, probed
CONFIRMED, and wrote nothing to `eve-deploy.result.json`. The desktop then refused every turn's
record with , because the workspace and function ids it composes the
invoke URI from were only ever written by Deploy All. Nothing in the deploy pane said anything was
wrong: the row was green and the file was a day old.

`WriteDeployResultFile` was called only from `RunAutoDeployAsync`. A pressed step stored its outputs
in memory and the app was never told. The fix is that a single-step run writes the same file, from
the same inputs, and reconnects the runtime afterwards, for the same reason Deploy All does: a step
that published something the app then cannot call has not finished the job it was pressed.

The shared decision is `DeployResultWrite.WithheldStepIds` — a failed step's outputs are withheld
rather than written stale — so the two paths cannot drift onto different rules about what a failure
means for the file.

---

## incident-a-superseded-run-must-cancel-without-disposing

A superseding run cancels the run before it and must never dispose that run's cancellation source.

Superseding is `Cancel`, never `Dispose`. The run that created a `CancellationTokenSource` owns
disposing it, once its own work has joined. Another run may ask it to stop and may not take it away.
`RunCancellation` also captures the token at construction, so `Token` is a field holding a struct
and reading it cannot throw from any thread before or after disposal. Both halves have to stay
fixed, because each alone leaves something silently wrong.

If the capture regresses, a lazy `rows.Select(row =>. cancellation.Token)` reads the token on the
thread pool as each row is enumerated, a newer probe on the UI thread disposes the source under it,
and the application crashes with `ObjectDisposedException` out of `get_Token`. If the dispose
regresses but the capture holds, nothing crashes and it is worse. `IsCancellationRequested` answers
false about a run that is over, so a superseded probe writes its stale verdicts over a newer one's.
A deadline linked off the captured token registers and never fires, so a hung probe never gives up.

`Cancel` and `IsCancellationRequested` are quiet after disposal, because a Cancel pressed as a run
finishes is an ordinary ordering and not a fault. Do not write this rule out at a call site. It is a
type because a rule written four times was written differently four times.

---

## incident-a-truncated-xaml-comment-is-a-silent-compiler-exit

### A truncated XAML comment is a silent XamlCompiler exit 1

`XamlCompiler.exe` failed the build with exit code 1 and no message. MSBuild's `Exec`
task swallows its stderr, and it crashes before it writes `output.json`, so there is
nothing to read anywhere.

The cause was an edit that had truncated the body of a `<!--. -->` comment in
`MainWindow.xaml` and left the comment unterminated. The file was no longer XML.

The diagnostic that names the line in one second:

```powershell
$r = [System.Xml.XmlReader]::Create("eve-interface\MainWindow.xaml")
try { while ($r.Read) {} } catch { $_.Exception.Message }
```

Run that over the `.xaml` before chasing anything else. A XAML build failure with no
message is almost always a well-formedness error, and the XAML compiler is the one tool
in the chain that will not tell you.

---

## incident-extract-stopped-when-process-began-billing

### Extract stopped the day Process began billing

**What breaks without this**: a required parameter added to a Fabric user data function is a 400 on
every caller that was not changed with it, and the error names the parameter but not the caller.

#### Process's signature is the pipeline's contract

When Process became the only thing that writes a `Costs` row, `def process` gained three required
parameters — `caller`, `channel`, `turnId`. Fabric user data functions have **no optional parameters**:
a missing one is not a default, it is

```
"status": "BadRequest",
"errors": [{"errorCode": "MissingInput",
			"message".
			"properties": {"parameter_name": "caller", "parameter_type": "str"}}]
```

The desktop and the relay were changed with it. The extract pipeline's Web body was not, and from early
on 2026-10-03 every extract pass failed on the first turn. The extract watermark stood at
`2026-10-03T03:16:58Z` for fourteen hours and nothing new reached the graph.

The guard is `ExtractCallsProcessTests.TheExtractCallSendsEveryParameterProcessDeclares`, which reads
the parameter names out of `function_app.py` itself and compares them to the pipeline's JSON body. A
parameter added to Python and not to the pipeline now fails a test rather than a live pass.

#### Two writers of one Costs row

Once the call succeeds, Process writes the `Costs` row — and the extract child still had its own "Write
the cost" activity, caller `extract`, channel `sleep`. That is two rows for one call. The pipeline's
write was removed; the diagram box `sc-cost` on page `scheduled-extract` says **one** Costs row, and the
learn child has never had a cost activity.

#### A ForEach fails when an inner activity ends Failed

This is the platform rule that made the old design impossible, not merely unimplemented.

In the 15:52 run, `Log a failed extract call` hung off `Extract the turn`'s Failed edge, ran, and
**Succeeded** — and `For each turn` still reported

```
Activity failed: inner activity failed: Extract the turn
```

A Failed edge in Fabric is a handler, not an absolution. There is no way to write a loop that records a
failed inner activity and still succeeds, short of making the inner activity not fail.

So the promise written on `sc-failed` —.— cannot be kept by
a child that calls a Web activity. Since the parent/child split the child advances nothing; only the
parent advances, and only after the child **Succeeds**. The code now does the one thing it can do
honestly: a failed call fails the pass, the range stays owed, and the log line says so.

The alternative considered and rejected was to remove the child's root `Fail the run` so a failed turn
let the child report Succeeded. That would also swallow the out-of-credit stop, and the parent would
advance past turns that were never extracted — silently skipping turns forever, which is the worst
failure this system has.

#### A proving run must not call the model

Until 2026-09-30 the Sleep pipeline proof was a bare POST that started the same work as the schedule. Every Deploy All could send owed turns to a paid model, and a broken pipeline could bill again on every attempt to fix it. The proving mode makes `RowsToExtract` return no rows while still proving the gate lookup, owed-row lookup, connection and control flow. It does not prove the Web activity; the first scheduled pass with work does that.

---

## incident-heuristic-entries-are-a-version-not-a-set

### A heuristic's entries are a version, not a set

`HeuristicEntries` is append-only and keyed by `Id` and `Timestamp`. A version is the **whole list** as it
stood at that timestamp. Removing an entry through Configure does not mark it removed and does not write a
tombstone: it appends a new version that simply does not contain it.

So reading the table without pinning a timestamp is wrong, and quietly so. `summarize arg_max(Timestamp,) by Id, Entry` looks like.but is really "every entry that ever existed,
at its last sighting". A word removed six versions ago comes back, because its last sighting is still the
latest row carrying that word.

This happened on 2026-10-10, carrying `meaningful`'s entries across to `substance`. The seed query used
`arg_max. By Id, Entry` and resurrected fifteen words the owner had removed — afternoon, cool, day, evening,
going, good, how, lot, morning, nice, night, there, weekend, welcome, well. Sixty-two entries where the
list held forty-seven. It was caught by comparing the appended count against the source version's count.

**Pin the version.** Either `| where Timestamp == toscalar(HeuristicEntries | where Id == "x" | summarize
max(Timestamp))`, or take the timestamp from the `Heuristics` row you are reading alongside. The row query
built by `DissectionRowQuery` already does this — it joins on the exact version the turn ran with — which is
why the fault was only ever in the one-off migration, not at runtime.

**Check the count after a migration.** A list that crosses over should cross over the same size. An append
that writes more rows than the source version holds is the shape of this mistake every time.

---

## incident-see-inner-exception-is-not-a-diagnosis

### is not a diagnosis

####.NET reports a dropped socket as an SSL failure

`HttpClient` answers a connection that died during the TLS handshake with:

```
The SSL connection could not be established, see inner exception.
```

That sentence names no cause, and the thing it points at is not printed anywhere. Taken at face
value it sends a reader to look at certificates, TLS versions and cipher suites. The actual cause is
usually two levels down and is usually a `SocketException 10054` — the peer sent RST. The handshake
was not refused on terms; the connection was dropped while it happened, and TLS is merely the layer
`.NET` was in when the socket died.

**Never report `ex.Message` for a failure that wraps another.** `eve.Diagnostics.FailureChain` is the
one rule for turning an exception into words for a person, and every layer goes through it: the
turn's stages, the turn's record, the Analyze rows and the Deploy tab's probes. It walks the chain
outermost first, cuts the referral phrase because the thing it refers to is printed right after it,
and skips a link whose words a previous link already contained.

#### api.fabric.microsoft.com drops about 2% of new connections

Measured on 2026-10-08 from the owner's machine: 200 fresh TCP connects and TLS handshakes to each of the
three hosts the desktop calls, unauthenticated, each on its own `SocketsHttpHandler`.

| Host | Failed |
|---|---|
| `api.fabric.microsoft.com` | **4 of 200** |
| `trd-1qjzrav8qeydgv6766.z1.kusto.fabric.microsoft.com` | 0 of 200 |
| `esehusw3q6j4i2ea0wgy8olf.servicebus.windows.net` | 0 of 200 |

**Do not diagnose this as a local problem.** It is not the trust store, the NIC, a proxy or the
network: 400 calls to the other two hosts went through the same.NET TLS stack in the same minutes
without a single failure. It is the Fabric endpoint.

Two consequences worth keeping:

- **Every call to a Fabric user data function is a coin flip at about 1 in 50.** Enrich, Submit and
 the turn's record all go to this host, so a turn makes several and losing one occasionally is the
 expected rate rather than a bug. On 2026-10-08 Enrich won its flip and Submit, seconds later, lost
 its own; the whole turn was reported as failed
- **A second try is worth about fifty-fold and is not a guarantee.** In all four measured failures
 the very next call succeeded, which is why Submit and the record are each tried twice. But the
 failures cluster slightly — two were three seconds apart — so a burst can span a retry. Anything
 that claims a retry makes this impossible is wrong

---

## decision-logs-copy-reads-the-table

Copy on the Logs tab runs its own query when it is pressed, the page's filter with no cursor and no `take`, and shown
whole beside the button; it does not copy the rows on screen. The owner asked for it on 2026-10-21, after three copies taken
right after a Deploy All all stopped inside the run before, because the screen held only what had loaded. Copying the
drawn rows again brings that back. Copy also leaves the list alone, and a refresh that finds nothing new does not redraw,
because the "Copied" line Copy logs starts a refresh and a redraw resets the list, which is what made the view jump.

A time range bounds both what the tab reads and what Copy carries (Last hour by default, This session (since the process started), Today (from midnight in the display time zone) or Everything, remembered per Windows user in LocalSettings. The range is written into both queries as a literal `Timestamp >= datetime(…)`, so the query shown under the toolbar carries the instant it ran from; Copy redraws that line with its own instant when pressed. Copy reads and writes oldest first, a run's rows on one instant in the order it did them, so a pasted block reads top to bottom; the screen stays newest first. An empty range is an answer and stays Data Explorer's; only an empty read of Everything falls back to the local buffer. Defaulting to Everything again brings back the 4 MB paste.

---

## decision-a-purge-empties-only-the-ticked-groups

The purge on Configure's Data page is one box per kind of record, Transcripts, Graph, Learn, Logs and Costs, each listing its
tables, every box unticked and the button off until one is ticked; the owner asked for it on 2026-10-21, because emptying
Logs used to empty her whole memory with it. Transcripts carries the Event Hub landing table first, and Graph the NodeFirstAndLastSeen view
last. Seeded, captured and authored tables are in no group, so no box can reach them; a group that took one would
break Eve until a redeploy or erase what cannot be got back.

## platform-only-one-content-dialog-at-a-time

WinUI 3 lets only one ContentDialog be open in a window at a time; a second ShowAsync throws. The evaluation editor opens Raw JSON as a ContentDialog, so the editor itself is a popup drawn in the window (EvaluationEditorPopup, a Grid over the page), not a ContentDialog. Turning it into one breaks Raw JSON the first time it is pressed.

## platform-a-materialized-view-holds-its-source-until-it-catches-up

Data Explorer refuses `.drop extents from Nodes` with a 400 (`InvalidExtentsOperationException`: "conflicts with
materialized view 'mvNodes'") while NodeFirstAndLastSeen has not yet processed the newest Nodes extents, which is the case for a short
while after a turn lands. A Purge step that ran straight after the arm before it hit this on 2026-10-24 and failed
the Persistent arm. `.clear table` is refused outright on a view's source, so dropping extents is still the way; the
refusal is a wait, not a fault (`PurgeRecordedData.IsWaitingOnTheView`). A Purge step whose only failures are this
one polls and purges again, to the same ten-minute bound as its wait for the last turn to be recorded.

Source: [Materialized views limitations](https://learn.microsoft.com/azure/data-explorer/kusto/management/materialized-views/materialized-views-limitations).

---

## platform-an-api-management-mcp-tool-is-named-by-its-display-name

An MCP tool of an API Management MCP server is offered under its displayName, not its resource name, and the deployment refuses a displayName with anything but letters, numbers, underscores and hyphens. There is no separate title to set, so how claude.ai labels a call, or , is claude.ai's own wording of the name. Found on 2026-12-04, when 1.2026.1204.1350 titled the tools Enriched Prompt and Send Transcript and two deploys failed, leaving Eve MCP offering no tools.

**Breaks if undone.** A displayName that is not the tool's verb_object name fails the deploy, and one that passed would rename the tool every chat calls.

---

## decision-enrich-prompt-is-the-one-enrichment

enrich_prompt is every channel's Enrich, for the person the gateway names or the desktop is acting as: get_instructions, the prompt's vector and recall start together, and recall runs in order inside itself, the prompt's words parsed, their vectors read or embedded with the places' turns found beside them, the chunk pile, rank_turns, the turns before, then pack_prompt.
- **One function, one route**: the desktop and Claude call enrich_prompt on the same route; the desktop sends `detail` for the whole record its prompt bubble draws, and enrich_prompt_stream, its child, sends a status line each second first, since a tool call cannot stream. fnEnrich and fnEnrich_Stream were deleted in 1.2026.1204, on the owner's word, Undoing this puts two orchestrations back, and the desktop and Claude drift apart
- **What Claude is shown**: plain text, no tables: the Packed Prompt with its remembered turns a line each, how long it took and each step slowest first, a bullet each for the words, the places, the turns packed and the prompt's vector, then the turns weighed, the closest five not picked at most; the gateway's outbound unwraps the invoke envelope, since a chat draws it as one escaped string. Never the whole record, which was 1,243,712 characters the first time.
- **Recall never costs the answer**: a recall that fails packs the instructions alone and says why in recallError
- **No metadata**: Analyze's when-lines are not packed, for Claude or the desktop; the recalled turns carry their own times, and the desktop's Metadata box is gone
- **No one named, no memory**: a call that names no person packs the instructions alone, since there is nobody's memory to read

**Breaks if undone.** Give enrich_prompt its own recall and the two channels drift; hand Claude the whole record and its context fills with scores it never reads.

---

## decision-the-packed-prompt-is-guaranteed-by-a-hook-over-mcp

Over MCP the model chooses whether to call a tool, so a chat can answer without enrich_prompt and the turn has no memory. MCP stays the only channel, so the guarantee is built in three layers, each plain MCP and none bending the server for one vendor.
- **A hook where the client runs hooks**: eve-plugin calls enrich_prompt in a UserPromptSubmit hook of type mcp_tool, over the server's own connection and sign-in, so in Claude Code and Cowork the Packed Prompt is added before the model reads the prompt; Codex and Gemini CLI have the same hook, each needing its own plugin
- **The tool description where it does not**: chat ignores hooks, so enrich_prompt's description tells every client to call it first on every message; API Management's MCP server offers tools only, with no server instructions found
- **Every call logged, every miss shown**: enrich_prompt writes one Logs row a call under enrich, WARN when it failed, and a turn with no Packed Prompt reads Not Enriched on the Transcript page, matched there as before by the person, the words and the half hour before it, so no column or turn number was added
- **send_event stays the model's**: the hook after an answer is given the answer but not the prompt, so recording the turn is still asked for in the description

**Breaks if undone.** A gateway in front of the model would guarantee packing but makes a second channel; dropping the log row makes a skipped call and a failed one look alike, and the dissertation cannot say which answers had memory.

---

## decision-charts-are-drawn-in-the-app-not-in-grafana

Every chart is drawn by eve's own web interface, from what her MCP tools return; no chart is a Grafana panel. Until 1.2026.1215 the desktop drew them with LiveCharts2. Azure Managed Grafana was tried as the chart surface in 1.2026.1210.808 to 1.2026.1210.1207, each piece of a page a Grafana panel in a small browser, and dropped:
- **Every panel is a browser that signs in**: a panel shows nothing until a Microsoft sign-in completes in its own browser, so a page of five panels stood blank behind a "Pick an account" box
- **No better drawing**: leader lines piled up where the parts are smallest, as the app's had, and the panel ended as the same bar and small legend the app already drew
- **No smaller code**: the app's charts were already LiveCharts2, so the panels removed no drawing code and added a panel control, its addresses, a house style, eight dashboard files, a resource, two deploy steps and three role assignments
- **A second door to the data**: a Grafana instance reading the database as its own identity is one more address, identity and sign-in to secure
- **What Grafana would give, if wanted later**: a chart page that opens outside the app, alerts on a query every minute, and dashboard files that run in any Grafana; none is needed while the web interface is the console and a cost ceiling can be a function

Deploy All stopped building Grafana in 1.2026.1210.1640: its two steps, template, dashboard files, house style, provider and identity are gone. Leaving Deploy All deletes nothing in Azure, so an instance a deploy made before then stays, and bills, until it is deleted in the portal.

**Breaks if undone.** Bring Grafana back for charts and a page waits on a sign-in per panel again, and the web interface gains a second door to the data beside MCP.
---

## decision-eve-runs-evaluations-over-mcp

eve lists, writes, runs and reads evaluations herself, through four MCP tools in the function app, so an evaluation can be started at night and read in the morning without the owner at the desktop: list_evaluations, create_evaluation, run_evaluation and read_run.
- **The desktop's own pieces, not a copy**: the tools use the same shared code the Evaluations page does, EvaluationJson's paste reader and EvaluationValidation for a save, TrialRequests, TrialTable and RunsTable for a run, and the trial pipeline that plays it; the model catalog is the deploy manifest, embedded in the function app
- **Run moved across the boundary, on the owner's word**: queueing and starting a run now also happens in the function app, which starts the trial pipeline as its own identity, granted Data Factory Contributor on the factory alone by Role Assignment Call Handler Data Factory; the desktop's Run still queues on its own until it calls run_evaluation, a second copy listed in BACKLOG
- **Found by the prefix**: the function app finds the factory and pipeline beside the cluster its setting already names, {prefix}datafactory and {prefix}pipeline_trial, so it needs no new setting
- **Held to Smoke Test sizes**: a run over MCP plays at most 20 questions in 4 trials, and create and run are an admin's or eve's alone, so a chat cannot start an expensive run

**Breaks if undone.** Without the role, run_evaluation queues trials and marks each failed with Data Factory's refusal; without the cap, any chat with an admin's sign-in could start a full benchmark.

---

## decision-one-embedding-cache-for-every-text

A text is embedded once. EntityVectors is the one cache for every text, a prompt as much as a noun, and three small functions read and fill it: check_cache, a Data Explorer function and a private function of the function app of the same name, given a list of texts and returning each one's newest vector, a text it does not hold left out; embed_text, as it was, for the texts check_cache did not find; and append_cache, which sends the new vectors to the records hub, where EntityVectors' policy only lands them. The orchestration that needs a vector runs the three in turn, for the prompt and, since 2026-12-04, for the prompt's words, which had their own lookup of EntityVectors and stored nothing they made, so a prompt either channel embedded is not embedded again, and there is no fourth function that wraps them.**No model in it.** A vector from one embedding model is meaningless beside another's, and the cache has no column saying which model made a row. So changing the model means emptying the cache by hand, as the README's.says; skip that and recall compares vectors from two models and quietly finds nothing. Purge's Graph box also empties it, with the nodes and links; Data, Cache only shows what it holds and asks check_cache, through the same reader, TextCache.ReadVectors, the function app uses.

**A failed cache never stops a turn.** check_cache that cannot read leaves every text to embed_text and says why; append_cache that cannot send says why, and the text is embedded again next time.

**What it costs in privacy.** EntityVectors has no owner column, so a cached prompt is a person's whole sentence in a table every user's recall reads by text. Recall only ever looks a text up by the exact text, so one person's prompt is found only by someone who types the same words, but a trial's purge does not remove it. Named here so the user wall-off audit in BACKLOG sees it.

---

## decision-a-function-is-one-name-in-data-explorer-and-the-function-app

A step that reads data is one function under one verb_object name in both places it lives: a Data Explorer function holding the query, and, where the function app asks it on its own, a private function of the function app of the same name that calls it, with no route and no tool of its own; get_locations, asked only inside other queries, has none. Every reader calls that function and nothing else: the function app's orchestrations (fnEnrich, enrich_prompt, run_turn), the update policies, which can only call Data Explorer, and the desktop's pages. parse_nouns and get_instructions set it on 2026-12-02, parse_locations is the third, and get_locations, what holds a place already found, the fourth.**What each one is.** One thing: get_instructions the instructions in force, parse_nouns a text's nouns and nothing about places, parse_locations a text's places by GeoNames and nothing about nouns. get_locations a place already found and what holds it, by any name it goes. Parse is just parse: what a word two parsers find is belongs to a step after them, not inside either.

**How it is called.** The orchestration starts independent steps together and waits for both, and enrich_prompt returns each step's startMs and endMs within the call and the call's totalMs, so overlap is seen. A step that fails is reported with its reason and the turn goes on, as get_instructions packs none when its read fails.

**How it is shown.** Its Test box asks the deployed function itself and shows what it returned and how long it took, never a copy of its logic.

**How a second shape is made.** A function that serves one text and many takes a table, `(TranscriptId, Author, Text)`, as parse_nouns and parse_locations do, and a single text is passed as a one-row table, so one body serves the prompt and the policies. Where it must split text as another function does, it takes that function's declared body rather than a copy, as parse_nouns takes fnParseRows' tokens.

What breaks if undone: a reader with its own copy of the query drifts from the others, as fnParse's nouns mode, the graph's NounQuery and Enrich's combined parse query once found nouns three ways, and a function app step with no Data Explorer counterpart cannot be called by a policy.

---

## decision-github-and-eve-service-deploy-and-the-desktop-does-not

Deploy All runs in two places and nowhere else: GitHub's deploy-eve runs every row its identity can run, on each merge to main and nightly, and eve-service on the owner's device runs `eve-deploy person`, the rows only a person can run, signed in through his Azure CLI, on main's next commit and nightly. Both write their rows to Logs, and the web interface's Manage, Deploy reads them there. The desktop has no Deploy page and never deploys; it updates itself, runs the tests when their source changed, and installs eve-service on the first start of each build.
- **Why two**: GitHub's identity cannot make itself, its grants, the app registration or the users group, so those rows run as the owner; everything else runs without him
- **Why not the desktop**: the desktop deploying the same instance as GitHub at the same minute raced it, and Azure refused one of the two (DeploymentActive), and its Data Explorer Copy turned update policies off while GitHub's run checked them
- **What breaks if undone**: two deployers race again, and a change only the owner's rows hold waits for someone to open the desktop and press Deploy
## decision-read-logs-reads-what-the-logs-page-reads

read_logs is Eve MCP's tool and the function app's function of one name, reading Logs with LogQuery.Build, the query the Logs page runs, so what it returns is what the page shows. The desktop's Logs page still reads Data Explorer as the person; moving it onto read_logs moves a query across the boundary and is the owner's to decide.
- **Bounded**: the last hour and a hundred rows when left out, at most a week and a thousand, newest first
- **Quoted**: a Type or Level reaches the query only through KustoText.Quote, and a search is matched in the function, never in KQL
- **Who it answers**: whoever Eve MCP admits, Eve Users, which today holds the owner's accounts alone; Logs hold every person's prompts, so before anyone else joins Eve Users, read_logs answers an administrator alone
- **What breaks if undone**: reading eve's logs needs the desktop running and in front of someone

## decision-every-push-is-built-and-tested-on-github

Every push that touches more than eve-documentation and Markdown runs test.ps1 on a GitHub Windows runner, once, on push and not again for its pull request, whose checks are its head commit's; a Windows minute bills as two of the plan's 2,000 a month, and running on both had every push billed twice. It runs test.ps1 (github/workflows/build-and-test.yml), with its trx kept as the run's artifact, so the agent reads whether a push compiles and passes with gh rather than waiting on the owner's machine. It is a check beside the owner's Test under System, not in place of it: the runner has no installed eve, no Edge started from one and no Azure, so a test that needs them fails or skips there and passes only on his machine.
- **What breaks if undone**: every push reaches the owner unbuilt, as eleven did on 2026-12-04, one of them failing a test he then had to report
- **What it costs**: GitHub's minutes for a private repository, a Windows minute counted twice
## decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub

send_event records every caller's turn, Eve MCP's, the desktop's, run_turn's and a trial's history load, by completing it (the person the gateway signed in, every id minted for a gateway turn) and putting it on the records hub as one `turn` record; it embeds nothing, and Data Explorer routes no table from a turn record. embed_turn, a function app function on an Event Hubs trigger through its own consumer group `embedturn`, reads each turn record, builds the Transcripts row, embeds the prompt and the response with embed_text, sends the row, writes one transcribe row to Logs timing each step and starts embed_entity_vectors for a live turn. transcribe_turn, which did both in the caller's time, is gone, on the owner's word, 2026-12-05. The first of the five changes in decision-recall-is-moving-to-four-lanes-built-when-first-used.
- **What breaks if undone**: the caller waits again for two embeddings, half a second to a second and a half, on every turn it records
- **embed_turn reads only turn records**: every record on the hub reaches its consumer group, its own Transcripts rows among them, so it acts on RecordKind `turn` alone, or it would embed its own output forever
- **A turn lands a moment later**: the row reaches Transcripts after embed_turn has embedded it, so CheckRecorded's wait for a history covers both; a turn embed_turn cannot embed is still recorded, as before, saying why it has no vector
- **Its name breaks the naming standard**: a private function nothing on MCP touches is named with two leading underscores, but Azure Functions refuses a function name that does not start with a letter, so it is `embed_turn`
- **Reached by identity**: the trigger connects by `EmbedTurnRecords__fullyQualifiedNamespace` as the app's identity, which holds Azure Event Hubs Data Receiver on the hub; host.json starts a consumer group with no checkpoint at the start of the stream, since run_lexicon_job's group has none until its first job and would otherwise skip it, so embed_turn replays the day the hub keeps only if its own checkpoints are lost (decision-a-lexicon-step-runs-from-its-own-event-hub)
- **What a client is shown**: one line, the turn's id and how long the send took, saying it is embedded as it lands; the desktop sends `detail` for the whole record

## decision-pack-prompt-waits-on-the-prompt-vector-to-a-limit

enrich_prompt starts the prompt's own vector beside recall, and since recall reads chunks alone (decision-recall-reads-chunks-alone) query_chunks needs that vector: without it nothing is packed. A pack that succeeds therefore waits for the vector up to PromptVectorLimit, 5 s, and only past that answers without it; the late vector still finishes and is cached, so embed_turn finds it rather than embedding again.
- **What breaks if undone**: a grace of 50 ms, right while transcripts still filled the list, packed no memories at all once they stopped, whenever the vector came later than the pack, and failed a test by chance on a busy runner
- **The limit is said when hit**: the pack prompt step's chunksError reads "the prompt's vector took longer than 5 s", so an empty Packed Prompt is never silent
- **The order of failures holds**: a pack that fails waits for the vector, so an embedding failure is still reported before a recall one
- **A late vector is shown as none**: promptEmbedding comes back empty, and the vector line on what Claude is shown is blank

## decision-instructions-are-packed-into-every-prompt

Standing instructions to Eve live in the Instructions table, one row per saved version, and every instruction in force is
packed into every prompt right after the person's words, on one line, `Instructions: … | …`, before any memory; until
1.2026.1204 each had a line of its own, `**Instruction**: …`, and the desktop still reads that form in older turns. The owner asked for it on 2026-10-24, starting with. per-prompt instructions are
packed so they are never forgotten, rather than trusted to a system prompt the model weighs against everything else.

**Who packs them.** Enrich, in the function app, reads them alongside its two searches and packs them, so the app and
every other channel get the same ones. run_turn gives them to every arm answered without Enrich's packed prompt (Ephemeral, the
transcript arm, and Persistent when Enrich fails) through `EnrichPrompt.WithInstructions`, so a Testing comparison is
memory against no memory and nothing else. The owner chose that Ephemeral carries them.

**Where they come from.** Enrich's Instructions page writes them: Add, Save and Delete each append a
version, and a Delete is stored as a version with `Retired` true, so nothing is lost. The order packed is the order first written. Every read of the instructions in force is the Data Explorer function get_instructions, which the function app's get_instructions and the Instructions page both call, so what is packed and what the page lists cannot differ. Deploy seeds
`no-closing-question` only for an Id with no row, so a version saved there is never undone. A purge keeps them.

**A failed read packs none.** Enrich reports the failure in its pack step and carries on, because a turn answered
without its instructions is better than no answer; run_turn records it in the turn's stages.

What breaks if undone: moving them to the system text hides them from the Packed Prompt the Transcript row shows, and
packing them only in Enrich would leave Ephemeral without them and make every comparison measure two things at once.

---

## decision-backfill-is-summarize-for-many-turns

Backfill on the Governance page sends the chosen people's turns back through embed_turn, the same SentAgain record a Transcript row's Summarize
sends for one, four at a time, oldest first: by default only turns with no turn summary, or every turn when asked, so old turns are
summarized under the current rules. Nothing is deleted: every Chunks row carries its turn's time as Created, so a rewrite cannot be told from
the first by Created, and readers keep only the rows that landed within ten minutes of the turn's last write (Chunks.LatestWrite, by
ingestion_time()), in the recall pile and on the Transcript page. The shared purge functions stay the only delete.

What breaks if undone: a turn summarized again into fewer chunks keeps its earlier run's extra chunks, and arg_max over Created picks between
two runs' rows at random, so recall and the page read a mix of old and new rules.

## decision-the-question-comes-last

pack_prompt puts what was recalled first, each memory under its heading, then the instructions in force and Analyze's when-lines, then the
person's prompt last, and a prompt that recalls nothing is the instructions then the prompt. This follows Anthropic's long-context prompting
guidance, which puts long inputs above the query and instructions and reports answers up to 30% better with the query at the end on complex,
multi-document inputs (docs.claude.com, Long context prompting tips). A memory ends at its blank line, so the instructions and prompt after
the last memory are never read as part of it. Packer v10.

- **Question last in the Packed Prompt**: eve places recalled memories first and the user's question last, following Anthropic's documented long-context practice, rather than leading with the question
  - COMPLETE: pack_prompt reordered in build 1.2026.1207 (packer v10); its effect on answers is to be measured on the next Smoke Test

What breaks if undone: with the question first, the model reads the memories after the question it is answering and the instructions in
between, the order the guidance says does worse as packs grow; and a reader that ran a memory to the end of the text would take the
instructions and prompt into the last memory.

## decision-a-noun-counts-as-much-as-the-lexicons-agree

A prompt's word is a noun if any lexicon calls it one, as fnParse has always said, but it counts in a Word Sum only as much as the lexicons agree:
its Noun Share is the lexicons in Words that tag it NOUN or PROPN over the lexicons that hold it at all, read beside parse_nouns in one query
(RecallQueries.ParseNouns). Its weight, one over the percent of turns it is found in, is multiplied by that share, on a transcript (RankTurns)
and on a chunk (RecallList.ChunkWeights) alike. A word no lexicon holds, and a place, count whole. Each lexicon is one vote, so no one source
decides, and a lexicon added or taken away only moves the shares. The counts the treebank and Brown keep of how often a word is each part were
weighed and not used: two old, narrow corpora would decide alone.

What breaks if undone: "think", "need" and "don", nouns to one lexicon in five, count as much as "dogs", and three unrelated turns pack at 1.0
on a prompt that says nothing but them.

## decision-every-turn-is-restated-as-one-summary

Retired on 2026-12-16 for decision-a-turns-memory-is-its-atomic-chunks: the one-line restatement, "Asked: … Answered: …", held two things and more in one chunk, and recall retrieved it as nonsense. Turns written before then keep their restatement, and recall still reads it.

## decision-a-turns-memory-is-its-atomic-chunks

A turn's memory is its chunks: one model call per side, the person's and the answer's, each line one who, one verb and one what, the person named as they signed in. Nothing restates the turn as a whole, because a line that holds two things is retrieved for either and answers neither. Recall reads the answer's chunks beside the person's, since the restatement was the only way an answer's facts reached it. The restate model, its setting and its code are left dormant until their own pull request removes them with the setting. Undone, a compound line returns and recall matches a question to half of it.

## decision-every-summary-job-runs-on-haiku

Both summary jobs run on Haiku: Restate, the one-line "Asked: … Answered: …", and Summarize, which breaks each side into fact, opinion,
preference, plan and question lines. The choice is `summaryFamilies` in deploy-manifest.json, a family per job, resolved to its newest model at
Deploy All and written to the function app as `MAAS_RESTATE_MODEL` and `MAAS_SUMMARIZE_MODEL`, so moving a job is a one-word change in the
repository. Re-Chunk, Distill Chunks and the queue manager run on the restate model too (`FunctionSettings.RestateModelInForce`), and the
Silver and Gold rows they write name it. TurnSummary's two ids are the fallback only while a setting is unset. Each job writes its own Costs Caller, `restate` or
`summarize`, with the model it ran on, so the Costs page shows what each job spends. The web Configure page's Packing tab shows each job's model.
Summarize runs Haiku at its lowest effort, thinking left on: on ten of the owner's turns in December 2026 it filed 7 plans and 5 preferences
where thinking off called nearly every line a fact, for about 1.7 times the cost, some $0.0005 a turn; the owner chose it. Restate, dormant,
and the other jobs that share the call ask for thinking off, since Haiku's default thinking is billed as output and can spend the whole reply's MaxTokens.

Why: chunking every live turn on Sonnet was most of eve's model spend, and Haiku costs a twentieth of Sonnet per token. The cost is known: a
one-day trial in December 2026 found Haiku answered NONE on 16 of 134 extractions where Sonnet found the person's preferences, opinions and
questions, and filed instructions as plans where Sonnet filed facts; the owner chose Haiku knowing it.

What breaks if undone: putting chunking back on Sonnet multiplies the per-turn summary cost about twentyfold. A model id put back into code
instead of the manifest stops being configurable and drifts from what Model Rates prices. A summary cached for a benchmark turn is keyed by the
job's model, so a changed family asks again rather than reusing the other model's answer.

## decision-the-packed-prompt-packs-memories-in-list-order

The packed prompt Submit receives is every memory the recall list packed, transcripts and chunks alike, highest score first, each under `----- Memory N`, blocks a blank line apart, then each instruction and when-line, then the prompt last (decision-the-question-comes-last);
the score is the report's, not the model's, and a heading that carries one, as 1.2026.1207.559 packed it, is still read. A chunk is one line, `when · kind · chunk`, its time to the minute as a transcript's is, in ISO 8601 order, which a model reads without arithmetic as it would not a Unix timestamp; a transcript is a turn's time on a line of its own and then each side, `who: said`, the time said once
to spend the fewest tokens that still read plainly, its turns before above it in the order said. A line is one line, so line breaks in recalled text become single spaces. `PackedMemories` writes the heading and reads the memories back,
and a chunk's line is told from a transcript's by its day standing alone. This is `PromptPacker.Version` v9; every reader still reads a v8 table
and Chunks block, and a v7 line.

Every report of a Packed Prompt, enrich_prompt's text and the Run page, shows it word for word under `===== Packed Prompt: sent to the model,
N characters =====`, and what is only shown about it, why each memory was packed, the closest left out and the timings, under
`===== Not sent to the model =====`, a blank line above it, written for someone who has never seen the code: it opens with how memories are picked, the count and the least
score this run used, and that each memory keeps the higher of two scores, by its words and by its meaning; then each memory gives both scores
and which it kept, the first one found by words spelling out how its words' score is made, the rest as the sum over the possible; then the next
five that just missed, each with both scores and why it was left out. Nothing is padded into columns, since a chat wraps lines where it likes. A chat that calls enrich_prompt reads the whole of the tool's text, so there everything under both banners
is in its context; the banner says what the answering model of a run was sent, which is the Packed Prompt alone.

What breaks if undone: memories in two places, a table and a Chunks block, sorted two ways, hide the one list recall sorted, and the score that
packed each is not on the page; and a report that rewrites the Packed Prompt cannot be trusted to say what the model was given. Chunks are no
longer newest first, so where two disagree the later is known by its day, not its place.

## decision-the-packed-prompt-is-markdown-with-recalled-turns-in-a-table

**Superseded in 1.2026.1207.559 by decision-the-packed-prompt-packs-memories-in-list-order.** Packer v8; still read for turns packed before v9.


The packed prompt Submit receives is Markdown in three blocks a blank line apart: the person's prompt as it was said; then each
instruction in force (`**Instruction**: …`) and each of Analyze's when-lines (`**when**: …`), a line each; then the recalled turns as
one table, `| When | Who | Said |`, a row per side of each turn, the turn's own time in When and "you" and "Eve" in Who, or the
speakers' names where a benchmark gives them, as LoCoMo does. A block with nothing in it is left out, so a prompt with no memory and
no instruction is the prompt alone. A cell is one line, so line breaks in recalled text become single spaces, and a pipe in it is
written `\|` so her own text never becomes a column; `PackedTable` writes and reads it, and the screens draw each row as
`**When, Who said**: Said`. The owner chose it on 2026-11-18, after asking on
2026-11-13 for each packed item on its own line, reversing his ruling of 2026-10-24 that Submit reads meaning, not layout, so the
prompt was one `" | "`-joined line.

The format is `PromptPacker.Version` v8. v7 was one `" | "`-joined line packing the turn pair before every recalled turn, even one
packed itself; v6 added the speakers' names and the pair before each recalled turn (decision-packing-caps-recalled-turns-in-merge-order),
v5 headed the prompt's time "when", v4 "when, said". Turns packed before carry their own version, so a comparison across a change
compares formats as well as memories; the Transcript row's size shows the version beside the character count, and every reader still
reads a v7 prompt.

What breaks if undone: a format changed without a new packer version makes v7 and v8 turns indistinguishable in Transcripts; and a
cell written without its pipes escaped splits her answer into extra columns, which the model and the screens then read wrongly.

## decision-packing-caps-recalled-turns-in-merge-order

Enrich packs at most recallPackedTurns recalled turns (default 5), counted in RankTurns' order: the turns at or over the bar, closest to a noun of the prompt first, ties to the lower id and never to the newer turn. Age breaks no tie, because newest-first let a long history's later chatter crowd out the first mention a question asks about (conv-49_q043, 2026-11-17). Each packed turn then brings the exchanges before it in its own conversation, just ahead of it and outside the cap, every time, even when that exchange is packed itself, so every turn reads the same way with its lead-in and an answer is packed with the line that asked for it. Recall is by each noun's vector alone (decision-recall-is-by-each-noun-vector). The cap counts turns, not characters, because the owner set it. a character budget is a separate backlog item. A cut turn is still returned, with the score that ranked it and the reason in words, because the owner wants to see why it lost. The score and reason are Enrich's, written where the ranking happens; the desktop never works them out again, so the Chat bubble and the turn record cannot disagree about why a turn was packed. Lowering the cap changes what the persistent arm sees, so a Testing run says which build it ran on and comparisons across a cap change name it.

## decision-deleting-a-test-run-is-for-clutter

Delete in Compare removes the checked runs, every arm of a checked Run, from TestRuns and TestSteps with `.delete table … records`, and touches nothing else: the transcripts, memory and costs those runs wrote stay. A deleted run is gone from the dissertation's record of what Eve answered, and Data Explorer does not give it back, so Delete is for clutter (a run started by mistake, a broken run from before a fix), never for hiding a result that came out badly. A run still queued or running is held back until End run has ended it, because deleting its rows under a pipeline that is still writing them leaves the pipeline appending to a run that no longer exists. Both commands are shown whole before they are sent, and the deletion needs database admin on the cluster.

## decision-cancel-ends-the-trials-not-started

Cancel on a run applies to a run that stopped between trials as well as to a trial stuck queued or running: each trial the run has not started is written as a failed trial of its own, cancelled by hand before it started, under the same run (TrialRequests.CancelRunByHand). A run whose first trial succeeded and whose next was never queued holds no queue (QueueQuery counts only queued, resumed and running rows), but without these rows it reads "partly run" forever and Cancel has nothing to act. The rows are failed rather than deleted, so the record says the run was stopped and by whom, and Resume can still play a trial. Cancel asks nothing first and is the only word for it on screen.## platform-each-model-turns-thinking-off-its-own-way

Every 5.5 model thinks by default: a request with no `thinking` field runs adaptive thinking, hidden, billed as output
tokens, and all of it before the first word. A phone answer of 62 words came back as 459 output tokens. There is no one
off switch. Sonnet 5.5 takes `thinking: {"type": "between_tools"}` and refuses `disabled` with a 400; Haiku 5.5 takes
`disabled`; Opus 5.5 refuses both and can only be turned down, with `output_config: {"effort": "low"}`. The wrong switch
is a 400, which is a dead turn, so `ModelThinking.RequestFor` sends a model's switch only when the model is
listed and sends nothing for any other. A model added to the catalog has thinking left on until its switch is added
there. Sources: the Sonnet 5 migration guide and the Haiku 5.5 and Opus 5.5 "what's new" pages, read 2026-10-24.
Sonnet 5.6 always thinks and cannot turn thinking off, so its off is `output_config: {"effort": "low"}` as Opus 5.5's is.
Every current model, Haiku 5.5 included, takes `output_config.effort` from low to max, so the call-only value low,
`ModelThinking.Low`, leaves thinking on at the lowest effort on any model; it is never a stored setting. Sources: the
Turn off thinking and Effort pages of the Claude Platform docs, read 2026-12-22.

## decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions

Overtaken in 1.2026.1211.546: a set is downloaded, imported and staged by eve in Azure, kept in storage ([decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes](#decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes)), and Benchmarks reads and purges and loads nothing itself; what follows is how the desktop loaded sets before then.

LongMemEval lived in two Data Explorer tables of its own, `LongMemEvalQuestions` (one row per question per
set: oracle, S and M) and `LongMemEvalTurns` (one row per turn of each distinct session); since 2026-11-14 its rows go into the
shared `Questions` and `Conversations` tables, see
[decision-every-benchmark-shares-one-questions-table-and-one-conversations-table](#decision-every-benchmark-shares-one-questions-table-and-one-conversations-table). A person brings each set
in from the top of the Questions tab under Inputs, not from Deploy: one line per set shows what Hugging Face serves, what the
chosen folder holds and what Data Explorer holds, and selecting a set shows only its questions below. Download fetches the set's file from
`xiaowu0162/longmemeval-cleaned` into the folder (temp until one is chosen) with a record beside it of the
revision it was served at, its size and its question count. Import uploads that file to the cluster's own
temporary storage (`.get ingestion resources` on the ingest endpoint), ingests it in bulk into the set's own
staging table, whose instance column is BigObject32, checks the count against the record, and splits it in KQL,
M in ten batches, so a reader never sees half a load.

**Why the top of Questions and not Deploy.** benchmark data is not infrastructure, its files are staging he
will not keep, and when to fetch several gigabytes or load a set is a choice he makes, It began as a
tab of its own; on 2026-10-31 he had it merged into Questions, at the top because questions must be loaded first, so the questions and the sets
they come from are one page. Questions sat first under Evaluations for the same reason until 2026-11-07, when the owner moved it under Inputs, after
Heuristics, the questions are what a trial is asked, an input like the instructions and heuristics.

**Why the files pass through the desktop and not a storage account.** The one storage
account, evestorageblob, has public network access disabled by tenant policy, so neither the desktop nor the
cluster can reach it without a function in the network to write and a managed private endpoint on the cluster
to read, a new resource at a monthly cost. A copy on the desktop costs nothing, proves the file before anything
is loaded, and the cluster lends its own temporary storage for the upload. The default is the temp folder and not
`%LOCALAPPDATA%`, because Eve runs as a packaged app and Windows writes a packaged app's AppData\Local files into
the package's own LocalCache, where File Explorer does not show them under the path Eve reports; temp is not
redirected. Data Explorer did not ingest the file straight
from Hugging Face either: the first attempt failed with , Hugging Face answering the
file's address with a redirect.

**Why bulk and not inline inserts.** inline `.set-or-append` commands are the least efficient
way to put data into Data Explorer. The first loader streamed each file through the desktop and sent the rows
in 400 KB commands, which took hours for M; bulk ingestion lets the cluster read the files itself. An
asynchronous command answers with an operation id at once, so a long ingest is never cut off by a request
timeout or resent by a retry; the split deduplicates by question and by session, so a resent ingest is harmless.

**Why its own tables and not TestCases.** A LongMemEval question is the benchmark's, not a case the owner wrote:
it is replaced when the release changes, where a TestCases row is never edited. Writing the 1,500 questions
into TestCases would mix the two and put the benchmark's history into a table whose history is the owner's.

**Why sessions are stored once by content.** The S and M flavors replay the same sessions under many
questions. Each session is keyed by a hash of its turns, the question row names its sessions by id, date
and key in the benchmark's order, and a turn is written once whichever question or flavor it first came
from. Putting each question's whole history in its own row would repeat the same text hundreds of times and
put single values near Data Explorer's 1 MB default cap on a string or dynamic cell.

**Why only what changed is downloaded or reloaded.** and
2026-10-30, Download reads the commit Hugging Face
names for its file (X-Repo-Commit) and the size it names (X-Linked-Size) without following the redirect, and
fetches only when the record beside the copy in the folder names another revision or size. Import compares that
record with the revision and count stored in Data Explorer, and does nothing when they match. Turns takes only the sessions it does not already hold, the
loaded set's questions are replaced and the others kept, and turns no question names any more are removed,
the last only when there are some, because it rewrites the table. Every question row says which revision it
came from, so a run can name the version of the benchmark it played.

## decision-nothing-is-held-while-data-explorer-starts

While Prepare starts Data Explorer nothing is held and no popup is raised, since turns reach memory through MCP
and not through the desktop. Every view says one line, shows Prepare's progress in the footer, and is
read again when the cluster is running. The wait is said once, on the footer's bar and its line, on every page: no page

is front and center on the page so bottom bar only. The point is to have a common codebase and presentation for key messages
and progress", replacing his 2026-11-04 ring in the middle of Trials, Instructions, Heuristics, Transcript,
Costs and Graph). Deploy, Configure and the rest stay usable, and a Prepare failure nobody
is waiting on is a footer line. The tenant stops the cluster every day, a start takes ten to
twenty minutes, and the modal popup a tab raised at startup held the whole app for that long, Deploy included,
though no LongMemEval download touches the cluster.A Deploy row that reads the database first asks ARM for the cluster's state, and when it is Stopped, Stopping or
Starting says so once (DeployAzureDataExplorer.HostAnswers) rather than sending a read. The host name of a
stopped cluster does not resolve, and each row's probe retried it as a transient failure, which is the column of.in Visual Studio's output.

Undoing either brings the wait back for work that never needed the cluster. Raising the popup for a view again
would hold Deploy behind a start it does not depend.

## decision-a-question-reaches-eve-through-a-matrix-of-four-dimensions

How a question is sent to Eve is described by four dimensions, and every test cell is one point in them:
**Memory** (Ephemeral, no recall; or PMA, the prompt packed from recall), **Thread** (Unthreaded, the prompt
sent alone; or Threaded, the conversation's earlier turns sent with it), **Thinking** (on or off, already
stamped on every turn as `ModelThinking`) and **Model** (the exact id that ran). The four memory-and-thread
arms are Ephemeral Unthreaded, Ephemeral Threaded, PMA Unthreaded and PMA Threaded. Ephemeral Threaded is the
full-history baseline the LongMemEval studies report: the model sees the whole conversation and no memory
system. The names are and may change.

**Why.** Each dimension changes what the model sees, so a result means nothing unless every one of them is
recorded and held fixed while another varies. Threaded against Unthreaded separates what the conversation
itself supplies from what memory supplies, which is the comparison the dissertation has to defend.

**Breaks if undone.** Drop a dimension from the record and two results that differ in it look like the
same test; drop Ephemeral Threaded and there is no full-history baseline to stand beside the published scores.

## decision-threaded-means-eve-sends-the-earlier-turns-on-every-vendor

Threaded is built one way for every model family: Eve builds one list of the thread's earlier turns, user
and assistant in order, and each vendor's caller only translates that list into its own request format
(Anthropic and xAI `messages`, OpenAI Responses `input`, Gemini `contents` with the role `model` for the
assistant). No vendor's server-side conversation state is used: not OpenAI's `previous_response_id` or
Conversations API, not Gemini's `previous_interaction_id`, not xAI's stored responses.

**Why.** It is the only method all four vendors support. Anthropic's Messages API is stateless and always
takes the full history from the caller (platform.claude.com, Using the Messages API); OpenAI, Gemini and xAI
each offer a server-side option, but each works differently, so using them would compare four mechanisms
instead of four models. Sending the turns ourselves means every model sees the same turns in the same order,
and Eve controls exactly what they contain. Cost does not argue the other way: OpenAI and xAI both bill a
server-held thread's earlier turns as input tokens anyway. Checked against each vendor's own documentation on
2026-10-31.

**Breaks if undone.** Mixing client-sent and server-held threads makes a model comparison a comparison of
vendor plumbing, which the dissertation cannot defend as apples to apples.

## decision-a-thread-ends-after-an-idle-gap-that-defaults-to-thirty-minutes

**Retired in 1.2026.1204.1541, with the Chat page**: an evaluation's Threaded sends its conversation's earlier turns and has no idle gap. What follows is kept as the record of what it was.

Where a thread starts is a setting, the same for every model family: a thread ends after a configurable
number of minutes with no turn, defaulting to 30, and a New thread action ends it at once. Assumption taken
on the owner's word to. 30 minutes of inactivity is the session
timeout Google Analytics has used by default since Urchin and still uses in GA4 (support.google.com/analytics,
About Analytics sessions). There is no lower limit on a thread's length in any vendor's API; the upper limit
is the context window, 1M tokens on every Claude 5.5 family, with Haiku 5.5 billed at a higher rate above
100,000 prompt tokens.

**Why.** A thread boundary is a choice Eve makes, not one the API makes: the API takes whatever turns it is
sent. A fixed, published default is defensible in the dissertation; a configurable one lets the boundary be
varied as a test parameter later.

**Breaks if undone.** A boundary that differs by family, or that nobody can name, makes Threaded results
incomparable across models and across runs.

## decision-threaded-is-built-before-longmemeval-runs

Threaded and Unthreaded are built and shipped as their own pull request before the LongMemEval runs are,
the way users were built before them.
runs. Same as user".

**Why.** The runs' matrix needs the Thread dimension to exist on every turn first; building it inside the
runner would make it a test-only path that the desktop and the phone never share.

## decision-a-benchmark-question-pauses-before-it-is-asked

A benchmark evaluation may carry a pause, whole seconds, 5 for a new one, the same for every question: after a question's history is loaded
and Wait until recorded finds it in Transcripts, the trial waits that long before it asks. It is saved on the evaluation's benchmark
(`EvaluationBenchmark.PauseSeconds`), so every run's snapshot names it, and `PlayedSteps.ForBenchmark` plays it as a Wait step, which
the Trials page draws between the loaded sessions and the asked one. A wait of 20 seconds or less is held inside the one call to the
function app, so the pause reported is the pause asked for rather than whatever the pipeline's loop adds; a longer one is checked again after
the pipeline's shortest pause until under a minute remains, then in whole minutes. Wait until recorded likewise checks again within seconds for
its first minute, so the time it reports is when the history landed.

**Why.** LongMemEval's sessions are days apart and its question comes days after the last, so a memory that has had time to take hold is
the benchmark's own premise; a question asked seconds after its history landed measures how fast Data Explorer ingests, not how well Eve
recalls.
justifiable in the dissertation". The wait is reported beside the scores, as the studies report latency, and kept apart from the
recorded-wait, which only proves the history landed.

**Breaks if undone.** A run's score stops saying how long its memory had, so two runs with different waits read as one setting.

---

## decision-longmemeval-is-played-as-its-studies-play-it

A LongMemEval run follows the benchmark's own protocol, so its scores stand beside published ones:

- **The history is loaded, not replayed**: each question's sessions are written into memory as the run's
 user exactly as the benchmark gives them, the user turns as the user's and the benchmark's assistant
 replies, word for word, in Eve's response field; only the question itself is answered by Eve. The paper
 requires a system to "parse the dynamic interactions online for memorization, and answer the question
 after all the interaction sessions", each session is a list of `{"role": "user"|"assistant"}` turns, and
 the official runner keeps assistant turns by default (`USERONLY` false). Anthropic's API allows earlier
 assistant turns that the model did not write
- **The benchmark's dates are kept**: each session carries its own `haystack_dates` timestamp, and the
 question is asked as of its `question_date`, which is the turn's "now" in place of the clock, so the
 temporal-reasoning questions mean what the benchmark meant.
 we should remain as true to longmemeval and related studies as possible and be prepared to defend same"
- **Oracle first**: early design and development run on the oracle set, the evidence sessions only, because
 it is the cheapest; S and M follow as the testing settles.
 figure out what and how we need to test"
- **A Threaded run spans the whole history**: the benchmark's sessions are days apart, so the desktop's
 30-minute idle gap would cut them into separate threads; a run sends every earlier turn of the
 question's history as one thread, so Ephemeral Threaded is the studies' full-history baseline

**Why.** Replaying the history through Eve would
replace the benchmark's assistant turns with hers, cost a model call per turn, and make the scores
incomparable with every published LongMemEval result.

**Breaks if undone.** Any departure from the benchmark's history, dates or turn roles turns a LongMemEval
score into a score on a different benchmark, which the dissertation cannot compare with the literature.

**As built, build 1.2026.1101.1206.** A benchmark evaluation keeps only its question ids; `PlayedSteps.Of` builds the steps per
question when a trial plays it, four from build 1.2026.1105.2056 with the Judge step of
decision-the-response-judge-grades-each-benchmark-answer-once, and they are never saved, so a pasted evaluation may not name
`loadHistory` or `judge`:

- **One user per question**: each question is played as `LongMemEvalHistory.UserIdFor(trialId, questionId)`, so no question's history
 is recalled for another.
 be or has been run in competitive studies"; it is: published harnesses reset the memory store for each of the 500 questions, ingest
 that question's haystack, then ask it (Redis's LongMemEval report, 2026-09), and the FR-Bank paper calls per-question banks the
 standard protocol behind every peer-reviewed LongMemEval result
- **Load history** writes each exchange, the benchmark's user turn as the prompt and its assistant turn word for word as the response,
 to Transcripts through run_turn's own Transcribe path, on channel automated, provider `longmemeval`, at the session's date plus one
 second per exchange (the benchmark dates sessions, not turns). Its prompt is embedded with embed_text as Enrich would embed it, and
 Transcribe embeds the response, so vector and noun recall find it as they find any turn. Twenty exchanges a call
 (`HistoryExchangesPerCall`), the step left started between calls and picked up where it stopped. Ids are `StableId`s of the trial,
 question, session and exchange, so a load played again after a resume writes the same TurnIds. Ephemeral loads nothing
- **Wait until recorded** then waits for the last loaded turn, as it waits for any turn
- **The question** goes through run_turn with `AsOf` set to its question date: Analyze reads it at that date, the Transcripts row is
 dated by it, and the answering prompt opens with `Current Date: 2023/05/30 (Tue) 10:00`, LongMemEval's own reader-prompt line and
 its date format, for every memory alike; pricing stays at the real time, because the Rates table holds no 2023 prices. The time
 zone is UTC, because the benchmark's dates carry none and a recalled turn's date must read as the benchmark wrote it
- **Threaded** sends the whole history as the thread, each session's first prompt opened with `Session Date: …`, as the benchmark's
 full-history prompt dates each session; so Ephemeral Threaded is the studies' full-context baseline and Ephemeral Unthreaded the
 no-memory control
- **The expected answer** is the benchmark's `answer`, copied to the step row with the question's type, date and abstention flag
 in its Stages; nothing is judged yet

## decision-the-caller-holds-the-thread

The thread's earlier turns are held by whoever is having the conversation and sent with each turn: the
desktop keeps them in its `ConversationThread` and passes them to Submit, which carries them to fnGenerate
as `thread`, an array of `{ prompt, response }`; run_turn takes the same `thread` with `threadMode`, so a
test runner holds its own. fnGenerate puts them into the request and keeps nothing between calls.

**Why.** Transcripts is not written fast enough to read the last turn back: rows reach it through the
Event Hub in batches, so a turn asked straight after another would be sent without it. The owner,
2026-10-31: "you cannot read from transcript. It won't be fast enough. The desktop will have to
store it as part of the current conversation". It is also how every vendor's API works: the caller
sends the history.

**Breaks if undone.** Reading the thread from Transcripts drops the most recent turns at random,
depending on how far the ingestion batch has got, so a Threaded result would vary run to run for a
reason that has nothing to do with the model or the memory.

## decision-a-threaded-turn-resends-each-earlier-turn-as-it-was-sent

An earlier turn in the thread carries the prompt exactly as it was sent to the model, the packed prompt
when memory packed it and the typed prompt when it did not, and the answer that came back. fnGenerate
rebuilds each earlier user message with the same `BuildInput` the turn was first sent with, so the model
sees the bytes it saw then; a turn with no prompt or no answer is left out, because the Messages API
refuses empty content. The desktop records the prompt from `Completion.Submit.Prompt`, which is what
Submit sent.
and response returned, right?"

**Why.** A vendor's thread is the messages that went and came back, nothing rewritten. Resending the
typed prompt in place of the packed one would show the model a conversation that never happened, and
PMA Threaded's cost would leave out the recall it really resent. The repeated recall is an honest part
of PMA Threaded's tokens.

**Breaks if undone.** A thread that does not match what was sent makes Threaded a different condition
from every vendor's, and the dissertation could not call the comparison apples to apples.

## decision-a-threads-turns-share-one-conversation-id

A thread is the turns sharing one `ConversationId`, in `Timestamp` order; a new thread mints a new id.
The transcript row does not copy the thread: its Payload says only `Thread`, Threaded or Unthreaded,
and `ThreadTurns`, how many earlier turns went with the prompt. A thread ends on New thread in the
header, after the idle gap, when the header's user changes, and on the existing conversation reset and
model switch; the desktop's New thread and idle gap keep the chat on screen, where a reset clears it.

**Why.** Every earlier turn is already a row of its own, so the thread can be rebuilt exactly from the
rows that share the id. Copying the earlier turns into each row, or listing their ids, would grow
every row with the length of the thread and store the same text many times. The owner asked whether the
rows should carry the ids of every turn included; the answer taken was that ConversationId is that
mapping, as long as a thread sends all its earlier turns. A thread that sent only some of them, to fit
a context window, would need the list. One user's earlier turns must never travel with another's
prompt, so changing user ends the thread.

**Breaks if undone.** A thread spread over two ids cannot be rebuilt, and a row that copies its thread
makes Transcripts grow with the square of a conversation's length.

## decision-the-thread-is-chosen-in-the-header-and-defaults-to-unthreaded

**Retired in 1.2026.1204.1541, with the Chat page**: the header has no thread menu; an evaluation chooses Threaded for itself. What follows is kept as the record of what it was.

The Chat tab's header holds the thread beside the user: Threaded or Unthreaded, and New thread, amber
while Threaded so a turn sent with its whole thread is never a surprise. The app starts Unthreaded every
time; the idle gap is set on Configure as Thread idle minutes, 30 by default, from 1 to 1440. The owner,
2026-10-31: "let's add Threaded to the Chat tab so we can choose like we do for user and test the same
way too". Threaded was proposed as the default because chat products are threaded; the owner overruled it
once the cost was plain. Accepting that
Threaded is needed where LongMemEval has to be matched apples to apples.

**Why.** A Threaded turn resends every earlier turn, so it costs more even when cached; the default is
the cheaper condition, and Threaded is chosen where a test or a person needs it. The person can see and
change how the next turn is sent, the same way they see whose memory it uses.

**Breaks if undone.** A Threaded default spends on every everyday turn what only a test needs, and a
thread mode that is not shown makes a turn's behaviour depend on a setting nobody can see.

## decision-a-threaded-call-is-cached-and-an-unthreaded-one-is-not

A Threaded call to fnGenerate sets Anthropic's automatic prompt caching, a top-level `cache_control` of
`{"type": "ephemeral"}`, so each request caches the conversation so far and the next turn reads its
unchanged prefix at the cache-read rate. An Unthreaded call sets none. The caller says `threadMode`
apart from `thread`, because a Threaded thread's first turn sends no earlier turns and must still be
cached for the second to read; a caller that says nothing, Learn among them, is Unthreaded. The call's
meta records `cacheRequested`, and Costs already splits cache writes from cache reads. The owner,
2026-10-31.

**Why.** A Threaded turn resends every earlier turn, so without a cache it pays full input price for
the whole thread on every turn. A cache read costs a tenth of the base input price on Haiku 5.5 and
5% on Sonnet 5.5 and Opus 5.5 (platform.claude.com, Pricing), so the resent turns cost a small part of
what they would. An Unthreaded prompt is never sent again, so writing it to the cache would pay the
write premium, 1.25 times the input price, for nothing. Prompts under the model's minimum cacheable
length, 512 tokens on the 5.5 models, are not cached and cost the same either way.

**Breaks if undone.** Without the cache a Threaded conversation's input cost grows with the square of
its length; caching Unthreaded calls raises their cost by a quarter for no reader.

## decision-a-test-case-says-whether-its-turns-are-threaded

**Narrowed in 1.2026.1206 by decision-every-evaluation-asks-a-benchmarks-questions.** Thread still says how every trial plays; with no written steps, a Threaded trial sends its question's whole benchmark history as the thread, and the reading of a trial's own earlier turns went with the Prompt step.

A test case carries `Thread`: "Threaded" when the Testing tab's Threaded box is ticked, absent when it
is not, which is Unthreaded. Every arm a Run plays, Ephemeral and PMA, plays the case the same way. A
Threaded test turn is sent its own answered turns in the same conversation, Prompt and Probe steps that
succeeded, in step and attempt order, each with the packed prompt run_turn sent and the answer it
returned; advance_test_run reads them from the run's TestSteps rows. A case saved before threads has
no `Thread` and plays Unthreaded, as it always did, and its JSON is unchanged.
asked whether test cases should pick a thread mode now or with the LongMemEval runs:

**Why.** TestSteps rows are written directly, not through the Event Hub, so a run can read its last
turn back at once, which Transcripts cannot do (decision-the-caller-holds-the-thread). The thread
holds only the run's own turns in the current conversation, so a New conversation or New session step
starts a new thread, as the desktop's New thread does. Unthreaded is written as nothing so the JSON
the dissertation quotes for older cases stays exactly as published.

**Not yet.** One Run plays the memory arms with the case's thread mode, so Threaded against Unthreaded
is compared by running a Threaded and an Unthreaded version of the case; a Run playing all four arms
of decision-a-question-reaches-eve-through-a-matrix-of-four-dimensions would change how arms are
queued and shown.

**Breaks if undone.** Reading a test's thread from Transcripts would drop its latest turns at random,
and writing Unthreaded into every case would change the JSON of every case already saved.

## decision-the-response-judge-grades-each-benchmark-answer-once

Every answer a LongMemEval trial gives is graded once, by one model call, in a Judge step that follows its Question step. The owner,
2026-11-05: "successfully responded to prompt should not be a binary decision, but something graded against a standard set of
criteria", and "for now just make the
judge sonnet and we'll configure it later".
- **Two things from one call**: LongMemEval's own yes or no, from the benchmark's judge prompt for the question's type and its
 abstention prompt as `src/evaluation/evaluate_qa.py` in xiaowu0162/LongMemEval writes them, so Eve's accuracy is the figure every
 published result reports; and four criteria, accuracy, depth, groundedness and concision, each a whole score from 0 to 3 with
 one sentence of reason, against the anchors written in `ResponseJudge.Instruction`. Length earns nothing on any criterion
- **Blind to the trial, not to the history**: the judge is shown the question, its type, whether it is answerable, the expected
 answer, the response and the question's whole history, every session as the benchmark wrote it, and nothing that names the trial,
 its memory, its thread or its model. The history sits beside the criteria, not in the benchmark check, which stays as its
 benchmark wrote it so the published verdict stays comparable.
 making a judgement"; without it, Run 12's London and Spain, both Maria's own words, scored as invented
- **Its own seat, Sonnet by default**: The Judge seat sits on Configure,
 Models, beside Learn's, and stores a family; unset, it is Sonnet by `ResponseJudge.DefaultFamily`, not the catalog's default, so
 moving the baseline never moves the judge. The family is resolved to an exact model when a trial is queued and carried in the
 trial's Detail as `judgeModel`, and every run of it keeps it, so a trial records the judge it was graded by and a seat change needs
 no Deploy All. A trial queued before the seat existed carries none, and its Judge steps are skipped with that reason rather than run
 on a model nobody chose. The call goes through fnGenerate in this process like Learn's, so its Costs row is written by the one model
 door, under the Caller `judge`
- **Its cost apart**: a Judge step's `CostUsd` stays null; what the call cost is in the step's Stages and in `Judgments.CostUsd`, so a
 trial's answers cost what they cost, the cost cap counts only answers, and Trials shows the judge's spend as its own figure
- **A judgment that cannot be made is skipped, not failed**: a reply that is not the shape asked for, or a call that failed, writes a
 Judgments row with null scores and the error and leaves the step `skipped`, so a run that cost a Persistent history load is never
 lost to its grader; Trials says why the answer was not judged
- **Versioned**: every row carries the judge model and `ResponseJudge.RubricVersion`, which changes whenever the instruction or
 the anchors change, so judgments made under two rubrics are never read as one
- **Shown with the answer**: the score , and. Each answer
 on Trials reads `Score 8.3/10 · accuracy 3 · depth 2 · groundedness 3 · concision 2 · benchmark yes`, the composite the four
 criteria summed and stored as `Judgments.Score`, with each reason on hover; an answer nothing judged reads `Unscored`, with why on
 hover, and one the judge is still on reads `Judging…`
- **Shown out of ten, one decimal**.
 after letters were weighed and set aside because an F swallows the bottom half and a grade's bands differ from place to place; and
. The composite is stored as summed (`Judgments.Score`, out of `HighestCompositeScore`) and shown
 rescaled by `ResponseJudge.OutOfTen`, so a criterion added later changes the divisor and every score still reads on one ruler; one
 decimal for an answer and for an average alike, since the judge gives whole points and a second decimal would be precision it lacks
- **Shown on Trials as one score and one cost a line**: "main line would have total cost then when you expand it could
 be broken out. Score should be shown and easy to see, otherwise Unscored. Scoring details should also be visible on expand". A
 trial's line carries the mean of its scored answers in bold, or Unscored, and the answers and judge cost added together; opened, it
 splits the cost and shows each answer's score and every criterion's reason. Each run is its own box, newest first, with its score
 over every scored answer and its total; the evaluation's line adds its run count, each trial's score across all runs, and the total
. The evaluation scores trials apart, because the trials are what is compared
- **Gathered on Scores**: "a score aggregation page that shows scores for the most recent run and some aggregation
 of scores for historical runs". Scores, under Evaluation after Trials, reads the latest judgment of each question of each trial
 (`ScoreTable.Query`), groups them by the run's id, a trial queued alone being a run of its own, and shows the latest run question by
 question and each earlier run as one line per trial: answers scored, the composite and each criterion averaged, the benchmark's
 yes rate, then the last trial a run plays against the first. Every run names its rubric version. An answer the judge could not

 up on the scores page. Maybe a single Unscored tally?", since a missing score says nothing about the answer

**Why.** The dissertation needs a number per answer that does not depend on a person reading it, comparable with the literature
(the benchmark's verdict) and finer than it (the criteria). Judging after the turn, from the step rows, keeps the judge off the
answer's path, so no answer is shaped by the thing that grades it.

**Breaks if undone.** Mixing the judge's cost into `CostUsd` makes a Persistent trial look dearer by the judge and lets the cap stop
answers to pay for grading; showing the judge the trial lets it favour an arm; failing the trial on an unreadable reply throws away
answers that were paid for; and dropping the benchmark's own prompt leaves no figure to set beside published LongMemEval results.

**As built, build 1.2026.1105.2056.** `PlayedSteps.ForBenchmark` adds the Judge step; advance_trial's `JudgeAsync` finds the
answered Question step for the same question id, calls `JudgeResponse`, reads the reply with `ResponseJudge.Parse` and writes one
`Judgments` row and the step row. The one prompt carries the benchmark's check and the criteria together, so the verdict is asked
alongside the scores rather than alone, as the benchmark's runner asks it; whether that moves the verdict is what calibration on
Oracle single-session questions against the owner's own grading is. Not yet: repeat judging, and a panel of judges.

## decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer

Eve's evaluation is named in these words, the standard for the dissertation, the data and the screens,
and every table, class, function and screen that implements one takes its word. They nest, each level
holding many of the one below it:

- **Evaluation**: what is run, held fixed so its trials can be compared: the questions and which
 parameters to compare. One evaluation holds many runs
- **Run**: one instance of running the evaluation, one press of Run: "I ran evaluation X yesterday and
 the results are in Run Y". One run holds one trial per set of parameter values, played one after
 another
- **Trial**: the evaluation at one set of parameter values, its **Parameters**: Memory (Ephemeral or PMA),
 Thread (Unthreaded or Threaded), Thinking (on or off) and Model. Every trial asks every question. One
 trial holds many questions
- **Question**: one item to ask, with its history and dates. One question holds many sessions
- **Session**: one sitting, with its own date; the history's sessions come first and the question's
 session last. One session holds many conversations
- **Conversation**: one thread of turns, one ConversationId. One conversation holds many turns
- **Turn**: one **Prompt**, what is asked, and its **Response**, what Eve said, one TurnId
- **Judgment**: the verdict on each response to the question against the question's **Expected
 Answer**, which comes from the **Benchmark**, the published source of questions, histories and
 expected answers (LongMemEval, which calls itself a benchmark; custom sets later)
- **Answer**: the response a judgment approves; a question with no approved response has no answer,
 which is a miss. Prompts per satisfactory answer, Hypothesis 3, is the number of turns it took to
 reach the answer

Sessions, conversations and turns are the nature of the test: each is a boundary a fact must cross to
be recalled. Thread carries a fact across turns within one conversation; only memory carries it across
conversations and sessions, which is the PMA claim. The evaluation page of eveDiagram.drawio draws this
nesting, each level a cascade of its many. The anchor keeps the name it was given before Session,
Conversation and Turn were added, because code and earlier records point to it.

**Expected Answer** stays the name of the correct answer fixed in advance (LongMemEval's `answer`),
because Answer is the approved response. Evaluation names the whole set of questions and trials, never
one verdict, which is a Judgment. Session, Conversation and Turn are the words the transcript already
records (SessionId, ConversationId, TurnId). The dependent variables of the HW3 hypotheses, accuracy, cost
and prompts per satisfactory answer, are read from judgments, responses and answers.

How it was reached, 2026-10-31: run and job were weighed against the tools that use them (Azure Data
Factory's activity runs, MLflow's and Azure ML's experiments holding runs or jobs); the owner took Experiment,
then Trial from chemistry ("they do an experiment and what are the jobs in the experiment that they pull
together for a result?"), named the matrix's positions Parameters, chose Question over Sample as plainer,
and set Answer. The same evening he asked whether Experiment
was too lofty and what LongMemEval calls it, and took Evaluation, with Benchmark for the source of the
questions and one Evaluations group in the side bar. Drawing it, he made the evaluation the parent
of its trials, put the Parameters in the trial, set Questions inside the trial, made a question
Sessions of Conversations of Turns ("sessions >> conversations >> turns >> prompt-responses is
exactly the nature of the test"), and put the Benchmark inside the Judgment it is compared in. A trial being one set of parameter values,
not all of them, follows experimental design: parameters vary across trials. LongMemEval studies report
one score per configuration, which is one score per trial. Later that evening the owner named the press of
Run itself: a **Run** is an instance of running an evaluation, holding that press's trials. Replication
has no entity of its own, so the evaluation's setting for how many times
to play it is Runs, and there is no word Replicate in the data or on screen. Superseded 2026-11-08 by
decision-a-run-plays-its-trials-in-passes: a run's replicates are its passes. Turns an evaluation plays
are on channel `automated`, beside the desktop's own.

**Why.** The dissertation describes the method in these words, so the system that produces its evidence
has to use the same ones; a reader who finds a TestRun in the data and a Trial in the chapter has to be
told they are one thing, and every such translation is a place for an error.

**Breaks if undone.** Two vocabularies, one in the chapters and one in the data, and every figure in the
results chapter carrying a footnote that maps between them.

**As built, build 1.2026.1031.1455.** Tables: TestCases is `Evaluations`, TestRuns is `Trials`, TestSteps
is `TrialSteps`; columns RunId, CaseId, CaseVersion, Case, ParentRunId and RepeatNumber are `TrialId`,
`EvaluationId`, `EvaluationVersion`, `Evaluation`, `ParentTrialId` and `RunNumber`; the Detail key that
grouped a press's trials, comparisonGroupId, is `runId` (`TrialRow.RunId`). The Azure function
advance_test_run is `advance_trial` and the Data Factory pipeline evepipeline_test_run is
`{prefix}pipeline_trial`, its parameters `trialId`, `evaluationId` and `evaluationVersion`, its activities
named for the trial, and its deploy row `data-factory-trial-pipeline`. In code:
`Evaluation`, `EvaluationStep` (a step of the procedure, whose kinds include `Question`, stored as
`"question"`), `Trial…` (TrialRow, TrialStepRow, TrialStatuses, TrialEntryPoints and the rest),
`TrialOrigin`, the trial a recorded turn came from, `MemoryParameter` and `TrialRequests.MemoryParameters`
for the Memory values a run plays, `RunComparison`, `QueuedRun`, `NextTrial`, `TrialRequests.NewRunId` (ids now begin `run-`),
the evaluation's `Runs` setting, `CostChannels.Automated` and `AutomatedPersona`. On screen: the
Evaluations tab (`AppTab.Evaluations`), Compare listing runs with their trials, the Runs box, and
messages that say evaluation, run, trial and question. Not renamed, and why: the Payload key `Test` on a
transcript row (renaming it changes the pinned record shape for no reader), `BatteryRunId` (batteries are
not built), `MemoryType` (already a parameter's name), the desktop channel `windows`, Data Factory's own
pipeline and activity runs, the file names MainWindow.Testing.cs and
MainWindow.Trials.cs, the chat's memory arms (Raw, Transcript, Persistent, which are not an evaluation's),
and the `decision-…` anchors that name earlier records. Rows written under the old names are purged
rather than migrated; the old tables, pipeline and function are left in Azure until the owner removes them.

## decision-author-lists-evaluations-left-and-builds-the-selected-one-right

Evaluations is setup, as a pipeline in Azure Data Factory is built under Author and its runs are read under Monitor. And the page is named Author. Author lists the
evaluations down the left; the selected one fills the right with its settings, its trials (one per memory parameter, with Memory,
Thread and Model) and its questions as cards, and a question card opens in place to show its sessions holding conversations holding
turns, as the evaluation page of eveDiagram.drawio nests them. The levels are built from the saved evaluation by
`EvaluationStructure.Build`: each question holds every turn said before it, split into sessions at New session and conversations at
New conversation, because that is the history it is asked after; Purge, the waits and Switch channel draw no box. Nothing about a run
is drawn here; the Runs button opens Compare until the runs page is built. An earlier build opened an evaluation as stacked popups,
one smaller per level; the owner wanted the evaluation on the left and its details on the right instead.

**Breaks if undone.** Run results back on the setup page mix what an evaluation is with how one run of it went, and a flat list of
evaluations hides the nesting the dissertation's measures depend.

## decision-every-evaluation-asks-a-benchmarks-questions

An evaluation names a benchmark and the questions drawn from it, and nothing else; the hand-written steps that came before benchmarks, Prompt, Question with an expected answer, New conversation, New session, Switch channel, Purge and a Wait in minutes, are gone from the editor, the JSON, the rules and the function app. A trial plays four or five steps per question, built by PlayedSteps from the ids: load the history, wait until it is recorded, the pause, ask, judge. Memory lives in Data Explorer and evaluation data comes from benchmarks, so nothing about what is tested is written in code.
- **Old rows still read**: a stored evaluation with `steps` reads with them ignored and plays nothing, which validation says; a stored TrialSteps row of a retired kind reads as no kind (EvaluationStepKinds.Parse), so an old run still draws
- **EvaluationCategory keeps its old members**: the written categories are stored in old Evaluations rows, and the JSON reader refuses an unknown enum value, so only Benchmark is made now and the rest stay readable

**Breaks if undone.** Written steps bring back a second way to say what a trial asks, one only the editor and the function app understood, with its own validation, its own turn path through run_turn and a purge inside a trial.

## decision-evaluations-are-data-made-in-the-app

An evaluation is data: it is made, edited and deleted in the app, on Author, and lives only as rows in `Evaluations`. No file in
the repository declares one and Deploy writes none; the Evaluations deploy row creates the table and checks its columns, nothing
more. Choosing to replace decision-test-cases-are-declared-in-the-repository-and-deployed.
- **New and Edit are one editor**: the source, a LongMemEval set or another benchmark converted to its shape, then its size: Smoke Test, one question at random, run while watching; A/B Test, one of the
 ten frozen question sets, run overnight; Full, all 500, over a weekend; then the trials, the name, the model and the thread. Save
 draws the questions when the source, size or question set is new or changed, and keeps them otherwise; the benchmark records the
 size and question set, so Edit shows how it was drawn. An evaluation drawn before sizes has none, and keeps its questions until a
 size is chosen. The question type it asked from 2026-11-05 was dropped on 2026-11-07, and the
 type filter stays on the Questions page
- **Named for its source, size and hour**, Central, unless a name is typed: `LongMemEvalOracle-SmokeTest-2026110709`,
 `LongMemEvalOracle-ABTest-Set3v1-2026110709`.
 test"; the card heads it "Evaluation:" and shows when it was created, and its version only once an edit has made a second. It carries no steps: its `benchmark` names the set, the revision they were drawn from
 and the questions by the benchmark's own ids, and Author reads each question and its dated sessions back from
 `LongMemEvalQuestions` and `LongMemEvalTurns`. An evaluation names benchmark questions or steps, never both
- **A benchmark evaluation is run as decision-longmemeval-is-played-as-its-studies-play-it says**: from build 1.2026.1101.1206
 Run and Run all play it; before that build Run was off for it

**Why.** The owner chose it over keeping the five ids in a repository file. A random draw is a choice made once and recorded where the
evaluation lives; the ids and the revision in the row are what make it reproducible, not a file.

**Breaks if undone.** A declared file would bring the deleted samples back at the next deploy, and an evaluation made in the app
would be overwritten by whatever the file says.

## decision-question-sets-v1-are-ten-stratified-frozen-sets

LongMemEval's questions are dealt into ten question sets that each hold the same count of every type, and an A/B Test evaluation is
one of them. And then "shouldn't the count of questions be the
same for each set each type. If there are remainders, we leave them out".
- **Stratified, equal**: the strata are the benchmark's six types plus abstention, which the benchmark marks on the id (`_abs`)
 across every type and so is taken out of its type and dealt as its own. Each set holds the floor of a tenth of every stratum, and
 the remainder is in no set: for Oracle, 48 questions a set and 20 of the 500 left over. Until 2026-11-07 the remainder was dealt
 on, so sets held 50 with one more or one fewer of a type
- **Frozen without storage of the sets**: within a stratum, questions are ordered by the SHA-256 of their id and dealt one to each
 set in turn (`LongMemEvalQuestionSets.Assign`), so the sets are the same on every machine and every read, whatever order the rows
 come in. The rule is the freeze. The equal deal redefined v1's sets on 2026-11-07, before any A/B Test was drawn; an evaluation
 keeps the ids it drew in any case
- **New version is a fresh shuffle**: New version on Question Sets saves
 the next name, v2, v3, in `QuestionSetVersions`, made on the first save as the LongMemEval tables are made on the first import. A
 version past v1 mixes its name into the hash, so it is a new split that reads the same every time. Results are only compared within
 one version, and the editor offers every version's sets, newest first
- **Shown on Question Sets**, under Inputs after Questions: one line naming the source and version, with New version beside them;
 the sets as a table with the benchmark's counts, shares and what is left over; each type's share as a labelled bar, its count and
 share written on it rather than told apart by colour (the owner is colour blind); then the questions of the set selected
- **Set 1 for everyday A/B, the rest held out**: a change that wins on one set is checked on another, so Eve is not tuned to fifty
 questions

**Why.** A comparison is only fair if both sides answer the same questions, and a committee will ask whether set one and set two
are the same test. Stratifying gives every set the same mix; running one Eve on all ten and finding their scores close is the
check, what psychometrics calls parallel forms. That baseline is on the backlog.

**Breaks if undone.** A random draw per evaluation makes every comparison a comparison of question sets as much as of Eve; dealing
abstention inside its type leaves some sets with several questions and others with none; changing the shuffle or the
deal without a new version silently moves questions between sets that evaluations already name.


## decision-packing-is-proved-by-the-marked-turn

The evidence chain's link holds only when every turn the benchmark marks as holding the answer is in what Eve was given. Finding the expected answer's words there is not proof: on 2026-11-11 the Mega Smoke Test's Q002 expected "8", which matched a timestamp, and Q005 expected "road bike", which matched an unrelated turn, while the marked turns that held the facts were never packed. The judge read those false holds and blamed the answer step instead of recall. If the link goes back to matching words, the challenge will again point at the wrong stage.


## decision-contested-questions-are-a-table-of-their-own-that-every-draw-reads

A benchmark question whose expected answer we dispute is a row in `ContestedQuestions`, never an edit to `LongMemEvalQuestions`.for a weekend on which the user only planned a pedal upgrade.
- **Keyed by Source and QuestionId, append-only**: a question's standing is its latest row by ContestedAt, so withdrawing a contest is a row with Contested false, and the history of who contested what, and why, stays
- **Reference in APA**: the published work the question comes from, so the dissertation can cite each contest as it stands in the table
- **Seeded by the schema script only while the question has no row**, as Instructions are, so a redeploy never undoes a later row
- **Read fuzzily**: a draw before Deploy has made the table reads as nothing contested
- **Every draw and every Play**: Smoke Test and Mega Smoke Test leave contested questions out before drawing, and Play leaves an evaluation's contested questions out of the run, read fresh at Play, so a re-run moves Worst Response to the next real problem; a new Worst Response never picks one, and one kept before a contest is still drawn against the questions it read. A run's questions are numbered by their place in the evaluation, so the ones it asked still line up.
- **Except a question named on purpose**: a Named Question evaluation asks its one question even when contested, so a contest can be checked by playing it
- **Not the question sets, yet**: a set is frozen by its rule (`decision-question-sets-v1-are-ten-stratified-frozen-sets`) and dropping a question would deal every later question in its stratum to another set

**Breaks if undone.** A contest written into the benchmark's own rows is lost on the next import; a draw that leaves contested questions out after `top` returns fewer questions than were asked for; and a run numbered by the order it asked would put each answer after a skipped question under the wrong question.



## decision-a-contest-sets-a-questionable-question-aside

A contest winnows the field: it sets aside a question whose expected answer is questionable, so time goes to questions that are real, and validating the set-aside comes later. This replaces the rule of 2026-11-14 that only the owner or a published paper may contest, under which LoCoMo's import withdrew the 99 contests build 1.2026.1114.910 had filed from the Penfield Labs audit (dial481/locomo-audit). Undo it and those questions come back into every draw while their answer keys are still in doubt.

So a contest may come from the owner, on Investigate or Questions, from a published paper, or from an independent audit with reproducible findings, filed under the audit's own name and cited as not peer reviewed beside Northcutt et al. (2021). The Devil's Advocate still advises and never contests. A source's contests are loaded and removed on Benchmarks, under the benchmark they contest, as a set is: Download, Import, Purge (`MainWindow.ContestSources.cs`); nothing files them unseen. LoCoMo's audit is read from one fixed commit (`LoCoMoAudit.Commit`); its 57 citation-only findings, a right answer pointing at the wrong turn, set nothing aside. Purge withdraws each of the source's contests by a row of its own, leaving everyone else's, and Import files them again; a question someone withdrew by hand is never contested again by the audit, and a reload never withdraws anything. An evaluation saved with Include contested draws and plays them anyway (`EvaluationBenchmark.IncludeContested`).

## decision-the-devils-advocate-judges-the-worst-responses-question

Once Worst Response has picked the question that shows a run's problem best, one more call, the devil's advocate (`DevilsAdvocate`), reads that question, its expected answer and every loaded session of its haystack, and answers Verdict stated, inferred or unsupported, Because, and the turns it rests. The verdict is kept on Worst Response's record in Reports and drawn inside Worst Response, first, as its own box.
- **One question, after the pick**: from build 1.2026.1112.1739 to 1.2026.1112.1921 each of the five lowest questions was checked before Worst Response and the verdicts were in its prompt; now Worst Response no longer reads a verdict, so its Problem can still blame recall for a weak question, and the box above the Problem is where that shows
- **Separate from Worst Response's call**: a check that also has to find the run's problem is pulled toward the run's story; on the haystack alone it stays a check of the benchmark
- **A lead, not a gate**: an inferred or unsupported question is still asked and scored; contesting it is a person's decision, written to `ContestedQuestions` (`decision-contested-questions-are-a-table-of-their-own-that-every-draw-reads`)

**Breaks if undone.** Without it, Worst Response blames recall for an answer that was never in the history, and its fix tunes Eve to the benchmark's mistakes.


## decision-recall-weighs-who-said-it

Enrich weighs a past turn's words by who said them. The user's own words count 1 and Eve's count the Heuristics row `recallEveWeight` (1 until a version is saved), because a fact about the user is what the user said, and Eve's reply only repeats or embroiders it. Was cut.
- **Noun matches**: each shared noun counts the best weight of whoever said it in that turn, from Nodes.Author, so a noun the user said counts 1 even when Eve said it too; `weightedScore` ranks the turns and `score` stays the plain count
- **Meaning**: a turn's similarity is the closer of its prompt's and its response's times the weight, so the threshold reads against the weighted value
- **A weight of 0**: a turn matched only through Eve's reply is not recalled at all
- **A setting, not code**: the weight is one more Heuristics row, saved on Configure's Recall group beside the threshold and the cap, since it applies to every turn on every channel, and versioned with a reason, so each value tried is on record and a run names the code it ran on by Enrich's fingerprint
- **Shown as Enrich worked it out**: the Enrichment page, under Evaluations, calls the deployed Enrich for a typed user and prompt and draws the trace it returns, each noun's speaker and weight, the sum, the ten best noun candidates with the three recalled marked, the 25 turns closest in meaning (`similarCandidates`, of which only the first five can be packed) and each similarity times the weight, gathered per turn as why it was packed or not; the desktop recomputes nothing, because a second calculation in the client would be a second opinion about what the stage did (`decision-retrieval-belongs-to-enrich-not-to-any-client`)
- **A trial keeps how recall ranked**: each question step's Stages holds `turn.enrich.recall`, Enrich's ranking without the turns' text (the weight, the threshold, the cap, the noun candidates with each noun's speaker and weight, the turns close in meaning, what was packed and cut), from build 1.2026.1113.1942; a run recorded before it kept only its packed prompt, so the Enrichment page compares those by the packed prompt alone
- **Weighting 1 of a weighted sum**: the score is meant to become a sum of named features, each times its own weight, the linear ranking model and BM25F's per-field weights (Robertson, S. Zaragoza, H. & Taylor, M. (2004). Simple BM25 extension to multiple weighted fields. In Proceedings of the Thirteenth ACM International Conference on Information and Knowledge Management (CIKM '04) (pp. 42-49). https://doi.org/10.1145/1031171.1031181); the user's and Eve's halves of a turn are the two fields here

**Breaks if undone.** A turn whose only link to the prompt is Eve's reply outranks the user's own statement of the fact, and the answer is built from the assistant's paraphrase instead of what the user said.

**Superseded in part**: by `decision-recall-is-moving-to-four-lanes-built-when-first-used`, built 2026-12-05; where the two differ, that section is true of the code.

---

## incident-a-kql-project-dropped-a-column-a-later-step-named

### A KQL `project` dropped a column a later step named, and every Persistent answer lost its memory

Weighting 1 (build 1.2026.1113.1806) added `EveWeight` to Enrich's vector query with an `extend`,
then the next `project` listed its columns without it, and the last `project` named it again. Data
Explorer refuses such a query whole with a 400, so vector recall failed on every call; Enrich
failing is not fatal to a turn, and a Persistent turn without Enrich is given the question alone,
as Ephemeral is. Run 7's Persistent answers were all answered without memory, and read as
Ephemeral's, and nothing failed loudly: the unit tests built the query but no test ran it.

**A `project` keeps only what it names.** When a column is added before a `project`, add it to
that `project` too, and `EnrichFunctionTests` checks that every column the last `project` names
survives the first. A query change is tried on the cluster, by a turn or on Enrichment, before a
run is read.

---

## decision-every-benchmark-shares-one-questions-table-and-one-conversations-table

### Every benchmark's questions go into one Questions table and its sessions into one Conversations table

`Questions` holds one row per question per set of every benchmark, with a `Benchmark` column, the benchmark's own
category in `QuestionType` and a common `Type` beside it; `Conversations` holds one row per turn of each distinct
session, keyed by the hash of its turns, so a session is stored once however many questions or sets replay it. The owner,
2026-11-14: "I would think we can have a single Conversation table in ADX where they have all been applied an then a Type
characterization. It gives us a much bigger testing and training set", then "let's do one at a time so we don't get
overwhelmed".

**Why one pair of tables.** The function app reads a question and its sessions from one place whatever the benchmark,
so LoCoMo, MemoryAgentBench, PerLTQA and BEAM each arrive as a desktop converter and a load, with no Deploy; a question set
draws by `Type` across every benchmark loaded, and `ContestedQuestions` applies to all of them. Undone, every new benchmark
needs its own tables, its own reader in the function app and its own Deploy.

**The common Type is LongMemEval's five abilities** (`BenchmarkTypes`): information extraction, multi-session reasoning,
temporal reasoning, knowledge update and abstention, the most cited list in the field. Each benchmark maps its own
categories onto them at import and keeps its own in `QuestionType`, because the categories do not line up one to one and
the original is what a reviewer checks against the paper.

**A set id is unique across benchmarks.** Queries select by `Flavor`, so a new benchmark's set ids must not repeat
LongMemEval's `oracle`, `s` and `m`.

**The old tables are left standing.** `LongMemEvalQuestions` and `LongMemEvalTurns` stay in Data Explorer, unread, until
the new tables are loaded and the owner drops them; nothing deletes a table on its own.

**A held-out share.** A question tuning ever reads is never the question that scores the tuning; the share kept back is
the question sets' to name when they draw across benchmarks.

## decision-memoryagentbench-is-fed-in-chunks-of-about-4000-tokens

MemoryAgentBench gives each row one long document and about 100 questions on it, not a conversation. Its own method feeds the document to a memory in chunks, one message each; Eve does the same: about 16,000 characters a chunk (`MemoryAgentBenchConversion.ChunkCharacters`, about 4,000 tokens, the paper's usual size), cut at a paragraph, line or sentence break past half way, each chunk a session of one user turn and Eve's "Noted.", a minute apart from 2025/01/01 09:00, the question a minute after the last. Order and dates matter: Conflict Resolution asks for the later of two facts. Changing the size or the start changes every SessionKey, so the next import stores the whole part again. Each question carries the whole document, as the import keys sessions by their content; a part's rewrite can run to gigabytes, so it is written to disk one instance at a time and loaded in batches. A row's place in its id is its place among the rows sorted by source and then by the hash of its source and document, since the parquet file is read back through Data Explorer, which keeps no file order. Accurate Retrieval's LongMemEval rows are left out, since LongMemEval is loaded as itself.

## platform-no-nuget-package-can-be-added-on-richs-machine

The owner's machine cannot restore a NuGet package that the solution does not already hold: Microsoft disables it there. A build that adds a `PackageReference` fails with CS0246 for the package's namespace, however right the code. Anything new is built from what the solution already references, or done where it already runs: MemoryAgentBench's parquet files are read by Data Explorer, which ingests parquet natively, not by a parquet library on the desktop (`MemoryAgentBenchStaging`).

## platform-dcount-is-an-estimate

Data Explorer's `dcount` estimates a distinct count, and past a few hundred values it is visibly off: LoCoMo's 1,540 question ids counted 1,546, and the import refused the load because the count did not match the download's. Any count checked against another uses `count_distinct`, which is exact; `dcount` is only for a figure a person reads as roughly so many.

## decision-perltqa-is-told-as-the-characters-own-history

PerLTQA is a memory per character (a profile, relationships, events and dialogues) and questions about that character, not a conversation with an assistant. Eve hears it as the character's own history: the character is the user; their profile and their relationships are told first, the day before the earliest dated memory; then each event in its own words and each dialogue as it was spoken, the character's lines as the user's and everyone else's as the other side, prefixed with the speaker's name, all in the order they are dated; each told memory gets Eve's "Noted.". A question's Reference Memory marks the session that tells it, so evidence and answer sessions are known. The v2 English files are used (perltqa_en_v2.json with perltmem_en_v2.json, downloaded together); one character in the questions has no memory, so its 277 questions are left out and 8,316 load. Every question asks one fact of one memory, so all four categories are information extraction.

## decision-beam-is-read-from-its-repository-at-a-fixed-commit

BEAM (Tavakoli et al. 2026, ICLR) is read from its GitHub repository, mohammadtavakoli78/BEAM, at commit b2da22e (`BEAMConversion.Commit`), not from its Hugging Face parquet: the repository keeps each conversation as plain JSON, a chat.json of batches of sessions and a probing_questions.json, where the parquet holds the questions as a Python-literal string. Download gathers one scale's conversations into one file; the commit is the set's revision. Three scales are sets, 100K (20 conversations, 400 questions), 500K and 1M (35 and 700 each); 10M is left out, since one of its conversations alone runs past the 32 MB one instance can carry once every question carries its whole history. A session takes the date its user names ("March-15-2024"), else the last one named, a minute after the one before; the generator's "->-> 1,1" turn marks are cut; an answer is whichever field the ability keeps it in, and instruction and preference questions give what a compliant answer does; evidence marks the turns a question cites. Five abilities are LongMemEval's types; contradiction resolution, event ordering, instruction following, preference following and summarization keep their own names.

## decision-the-base-five-are-one-set-from-each-benchmark

The dissertation's question sets are drawn from five sets, each benchmark's simplest (`LongMemEvalFlavor.IsBase`), loaded by eve over MCP (download_benchmark, import_benchmark and stage_benchmark), Get the base five having left Benchmarks in 1.2026.1211.546: LongMemEval Oracle, only the sessions that hold the evidence; LoCoMo, its one set; MemoryAgentBench Conflict Resolution, the one part that brings knowledge update, the other parts being mostly information extraction the other benchmarks already supply; PerLTQA, its one set; and BEAM 100K, the smallest scale, holding all ten of its abilities. The trade, kept in view: Oracle measures whether Eve reads her memory right, not whether she finds the evidence among distractors, which S's haystack of about 115K tokens does. The sets are drawn by common Type, stratified, as proposed the same day and not yet built; changing a base set changes every set drawn after it.

## decision-a-run-is-compared-only-on-its-own-benchmark

A run's Comparisons hold one box for each benchmark its questions came from, and each ranks Eve only among published results measured on that benchmark (`PublishedResult.Benchmark`, `PublishedResults.BenchmarkOf`). A score on one benchmark set beside another benchmark's results says nothing: a LoCoMo Smoke Test was ranked against LongMemEval's studies before this. A published result added without its benchmark is taken as LongMemEval's; a benchmark with none held says so rather than ranking Eve alone. LoCoMo's results are the Mem0 paper's LLM-as-a-Judge scores (Chhikara et al. ECAI 2025, Table 2), gpt-4o-mini answering and judging.## decision-lexicons-are-loaded-only-by-import

Deploy All makes the dictionary tables (PosWordTags, WordNetWordTags, WiktionaryWordTags, BrownWordTags) and confirms their columns, and never loads, checks or reloads their rows; only Import on Dictionaries does, so which dictionaries Eve tags with is a person's choice and a deploy cannot change it behind the spike. What it costs: a new or purged database has no treebank until it is imported, and every turn graphed meanwhile is tagged by the other word lists alone and loses its small words and many of its nouns; Dictionaries reads "not imported" in that state. Putting the load back in Deploy All undoes the choice.

## decision-lexicons-are-chosen-for-distinct-evidence

Four dictionaries, each kept because it brings a kind of evidence the others do not, so the spike weighs kinds of evidence rather than copies of one: UD English Web Treebank (Silveira et al. 2014), modern web text tagged word by word by people, and the only list holding the closed classes ("the", "of", "is"); Open English WordNet (McCrae et al. 2019), lexicographers, nouns, verbs, adjectives and adverbs only, which is why it scores 27% alone; English Wiktionary by Wiktextract (Ylonen, 2022), the crowd, the widest and newest coverage; and the Brown Corpus (Francis & Kučera, 1964), the classic hand-tagged corpus every tagging paper cites, 1960s edited prose, kept as the historical baseline despite its noncommercial license, which keeps it out of the build. Left out, and why: SUBTLEX-US with part of speech (Brysbaert, New & Keuleers, 2012), peer reviewed and conversational, because its tags are on OSF alone and could not be fetched or checked; UniMorph's English, noisy ("tomato" as a verb, no "tomatoes", "Greeker") and 41,045 of its forms already known; Moby Part-of-Speech, public domain but never reviewed or maintained; CELEX and COCA, paid; UD English GUM, a test text rather than a list, and the lexicons are not scored against test text (`decision-the-lexicons-are-counted-not-scored`). A dictionary added without a kind of evidence of its own, or added to reach a round number, undoes the choice.

## decision-brown-is-mapped-to-universal-dependencies-tags

Brown's 87 tags are read as Universal Dependencies' 17 by `ConvertBrown.Type`, so its list compares with the other three tag for tag. The base is Petrov, Das and McDonald's Universal POS mapping for Brown (LREC 2012), refined to UD: np, nps as PROPN; be, have, do and the modals as AUX, as UD tags auxiliaries, though Brown cannot tell a main "have" from an auxiliary one; cc as CCONJ and cs as SCONJ; to and the negative as PART, rp as ADP; od, an ordinal, as ADJ; abl and wql, Brown's prequalifiers, as ADV. A title, headline or cited form's suffix (-tl, -hl, -nc), a negative's trailing star and a possessive's $ are dropped; a contraction's compound tag takes its first part ("it's", pps+bez, a pronoun); fw- is X, as is nil; a tag with no UD equivalent, punctuation's among them, keeps Brown's own. Every word as written is a row for each tag it carries, with how many tokens carry it (`decision-a-lexicon-keeps-everything-its-source-gives`). At build 1.2026.1120.1352, from NLTK's copy at commit 550b662, the letters-only list held 46,185 words. Changing the map changes Brown's counts on Lexicons and Words.

## decision-lexicons-are-word-lists-only

fnParse tags a word only from a dictionary's word list; a word in no list is left untagged, so it makes no node and no edge, and recall by meaning is left to find it. The treebank's three-letter endings and the capital-means-a-name guess are not word lists from a source, and only one dictionary had endings, so with them no two dictionaries compared alike. What it costs: on the spike's first run, build 1.2026.1119.1355, the guesses were worth about four points of tags and four of nodes (85.0% to 88.9% right, 92.7% to 96.7% nodes, EWT's test split), and that is the cost on record; the owner chose to build this before the kept run (, said twice), so the kept run scores word lists only. Built in build 1.2026.1119.1635: PosSuffix3Tags, its Deploy All row, its embedded list and its load are gone, and fnParse's TaggedBy reads "none" for a word no list holds. Taking the guesses back, or giving one dictionary a rule the others lack, undoes the choice.

## decision-a-lexicon-keeps-everything-its-source-gives

Each lexicon's table holds a row for every word its source gives, lowercased, and every part the source gives it, with a Count: tokens for a corpus (the treebank, Brown), senses for a dictionary (WordNet, Wiktionary), and for a WordNet irregular form the lemmas that give it that part. Nothing is chosen and nothing dropped in conversion: no most-common part, no letters-only rule, phrases and contractions kept, and a part with no Universal Dependencies tag (Wiktionary's "abbrev", Brown's punctuation) kept under its source's own name. What reads a lexicon makes its own choice and says so: fnParse gives each word every UD part any of the four gives it (`decision-fnparse-gives-every-part-the-lexicons-hold`), for the words in the text only, and still splits text on the letters A to Z, so a phrase or a contraction waits for a choice about fnParse. Two exceptions, each a matter of what a source is rather than a choice of words: Wiktionary is read for its English entries, since its dump carries every language; and a treebank multiword token's own line ("don't") carries no tag, so its parts are its rows. Built in build 1.2026.1120.2249: the treebank's list went from 20,515 rows to 25,859 (23,041 words) and WordNet's from 73,213 to 140,293 (131,851 words). Each lexicon has a converter of its own, ConvertTreebank, ConvertWordNet, ConvertWiktionary and ConvertBrown, each reading only its source's format and mapping its types to the standard ones, and LexiconRows counting what they find. Words are lowercased, so "The" and "the" are one word and a name survives as its PROPN row. Built in build 1.2026.1120.2323: the treebank's list is 22,487 rows (19,341 words) and WordNet's 139,666 (131,147 words). A conversion that picks a part, or drops a word, undoes it; leaving words out is an exclusion's job.

## decision-the-lexicons-are-counted-not-scored

Lexicons pulls data and counts it, and judges no lexicon's correctness: each lexicon's bar shows its words, nouns, verbs and the words no other lexicon holds, counted from the list on this machine, and Words charts each part of speech per lexicon. Build 1.2026.1120.2223 removed Score, the scoreboard, Combinations, the scoring against hand-tagged test text (LexiconSpike, SpikeRecord, the GUM test download, the treebank list rebuilt from train and dev) and the kept-record writer; the kept run's files in the benchmarks folder stay, as the owner's record, and nothing reads them. A share of right answers against a gold text, or a column named for one ("web right", "conflicts"), brought back to Lexicons undoes it.

## decision-excluded-words-are-a-stop-list-found-as-they-come

ExcludedWords is a stop list: a word on it is left untagged by fnParse whatever the four dictionaries say, so it never becomes a node or an edge. It is filled as words are found, from Words' Exclude or typed on Exclusions, each row with who excluded it and why; the build proposes a short list (single letters, a letter held three times, Roman numerals, baby talk) that the owner accepts word by word or all at once, and nothing is excluded without him. Rows are appended and never updated, a word's latest row standing, as ContestedQuestions does, and kept lowercased as Nodes keeps words; Include is a later row with Excluded false. The small words WordNet reads as letters or symbols ("a", "he", "can") are not on it: a rule (the treebank's closed classes stand) defends them better than a hand list. Seeding the list in bulk, or editing rows in place, undoes the choice.

## decision-every-choice-is-a-configuration

A choice about how Eve reads, tags, recalls or packs is built as a setting a run can measure, not as a fixed rule, so the dissertation reports the best-known configuration by a stated measure on a stated date rather than a final word, and anyone who disagrees can turn the setting and run again. The measure is a benchmark run, never a score of the lexicons themselves (`decision-the-lexicons-are-counted-not-scored`). The settings in hand or coming: which lexicons are read and in what order, first source or any source for a noun, the treebank's closed classes standing, the exclusion list on or off, lemma nodes on or off. A choice hard-coded where a setting would do undoes it.

## decision-the-combined-view-is-the-lexicon

Each source is a lexicon, its table named Lexicon_ and the source's own name (Lexicon_Treebank, Lexicon_WordNet, Lexicon_Wiktionary, Lexicon_Brown), and the one view that reads the four together, a row per word with every source's tag, is the Lexicon._{originalname}"". Lexicon is the term the tagging papers use for a word list with parts of speech (a tag dictionary, Li, Graça & Taskar, 2012). Build 1.2026.1120.1352 renamed the tables, the page's classes and files (LexiconSources, LexiconTagging, LexiconSpike, LexiconConversion, DownloadLexicon, ImportDownloadedLexicon, MainWindow.Lexicons) and AppTab.Lexicons; the folder downloads land in keeps its name, Dictionaries, so nothing downloaded is stranded. A source table named for anything but Lexicon_ and its source, or the combined view named for anything but Lexicon, undoes it. Built in build 1.2026.1120.2335 as a stored function, Lexicon, the four unioned fuzzily with a Source column, rather than a materialized view, which reads one source table only and does not follow a table replaced whole.fnParse, Words and the Lexicons counts read Lexicon alone.

## decision-a-lexicon-table-is-renamed-in-place

When a lexicon table's name changes, a downloaded lexicon's rows go with it: Wiktionary's and Brown's Deploy rows run `.rename tables <new> = <old> ifexists` before their `.create-merge`, so the imported rows move in one transaction without a second Download or Import, nothing stays under the old name, and the command does nothing once the old name is gone. A rename may not land on a name that exists, so it has to run before anything makes the new table; that is why the built-in two are not renamed: Deploy All makes Lexicon_Treebank and Lexicon_WordNet empty before Import can run (build 1.2026.1120.1352's first Import failed on exactly that, 400 BadRequest), so Import loads them again from the build and then drops the copy under the old name with `.drop table <old> ifexists`. The old names are held once, in EveTables.LexiconTableBefore. The rename lines, the drop and the old names went in Housekeeping 6, a week after every old name was gone; an environment still holding a Lexicon_ table would keep its rows stranded there, so one is loaded again by Download and Import.

## decision-the-screen-shows-state-and-actions

What is on screen earns its place: it is there because the owner would use it or because the academics would ask for it, and anything else goes. The screen shows state (counts, where a thing stands, scores) and actions (buttons, filters); what a thing is or how it works lives in its tooltip or in this file, never in a paragraph on the page. Lexicons (build 1.2026.1119.1803) is the first page drawn by it; the housekeeping round applies it to every page. A sentence of explanation added to a page undoes it.

## decision-each-answer-gets-its-benchmarks-verdict-and-eves-strict-one

The one judge call returns two verdicts beside the rubric. "verdict" is the question's own benchmark's published check, chosen by ResponseJudge.BenchmarkJudge from the question id and recorded as BenchmarkJudge: Mem0's ACCURACY_PROMPT for LoCoMo, word for word from mem0ai/mem0 at commit aae5989 (Apache 2.0), and LongMemEval's prompt for the question's type for everything else, including LoCoMo's adversarial questions, which Mem0 left out of its grading. "strict" is Eve's own: every part of the expected answer given and nothing false claimed about the user. The benchmark's verdict is the one set beside published bars; the strict one is Eve's line and is never compared with a study. Both are asked in the same call so the cost stays one call, and the rubric version is v1-2026-11-23, so a judgment under v0 (LongMemEval's prompt for every benchmark, no strict check) is never averaged with one under v1. A benchmark's published judge is added in BenchmarkJudge and BenchmarkCheck together, and it must be the published text, not a paraphrase, or its verdict stops being the benchmark's. Under v2-2026-11-23 the call also returns "partial": the share of the expected answer's parts given, from 0 to 1, with what was missed and what was given wrongly, shown as Partial Credit beside the benchmark's verdict, which is shown as Binary Score.It is stored in the judgment's Reasons, not a column of its own, so the Judgments table keeps its columns; "strict" is still asked and stored, and shown only on an answer judged before Partial Credit. Partial Credit is Eve's, like strict, and never set against a study, whose bars count right or wrong.


## incident-locomo-is-judged-with-longmemevals-prompt

A benchmark's percentage is comparable to its published bars only when its answers were graded by that benchmark's own prompt and model. Until 2026-11-23 ResponseJudge.BenchmarkCheck sent LongMemEval's prompt for every benchmark, so a LoCoMo answer had to hold the whole expected answer, while the LoCoMo bars beside it (Chhikara et al.) were graded by Mem0's generous judge on GPT-4o-mini; expected "Spain, England" and answered Spain, failed with a rubric of 4.2. LoCoMo now gets Mem0's prompt (decision-each-answer-gets-its-benchmarks-verdict-and-eves-strict-one), but the judge is still Sonnet, not GPT-4o-mini, and BEAM, PerLTQA and MemoryAgentBench are still judged by LongMemEval's prompt, so read any comparison but LongMemEval's with both in mind and check BenchmarkJudge before putting a percentage beside a published bar.

## incident-whole-turn-vectors-drown-a-one-word-fact

On the same question the packed turns scored 0.484 and 0.429 for Maria talking about a trip, and none names a country, while the turn naming Spain never ranked and came in only as a turn before, and both turns naming England never ranked. The fact is one word inside a long turn whose meaning is something else, and in LoCoMo it sits in Maria's line, which is the assistant's and so counts only at the Eve weight, though Maria is a person. A question asking for a category ("European countries") is not near the turns that name its members ("Spain", "England"), by words or by whole-turn vectors. Read recall misses on LoCoMo with that in mind before tuning thresholds; the phrase-to-noun recall item in BACKLOG is the direction the owner named.


---

## decision-a-benchmark-is-staged-once-and-copied-on-demand

A benchmark set's questions are staged once, by stage_benchmark from the Stage button on Benchmarks, into StagedBenchmarkTurns, a table Deploy All declares and Stage only writes to. Each row is one exchange: the question, its session's number, id, key and date, the exchange's number, its prompt and its response. Data Explorer pairs the turns in KQL the way LongMemEvalHistory.Exchanges does, ten passes by a hash of the question id, each skipping a question already staged. The staged rows belong to no person and carry no vector. No person's recall can read them, and a trial's purge never touches them: they are the master copy, taken out into Transcripts when a trial asks and destroyed there. Only Purge on Benchmarks removes a set's staged rows, with its questions. Embedding waits for the copy, which sends each exchange through transcribe_turn, so embed_text embeds it before it is sent, as any channel's turn is.A trial's Load History step is copy_benchmark_questions: it reads the question's rows from StagedBenchmarkTurns and sends every exchange not yet in Transcripts through transcribe_turn at once, as the question's own user, with the ids load_history wrote, then waits for them to land; it sends once, since the hub's sender never retries and a turn sent twice is recalled twice. The chat path does the rest unchanged, so a history turn is embedded and its nouns, places, Nodes and Edges found as a chat turn's are; once every exchange has landed, embed_entity_vectors gives the question's nouns and places their vectors, once for the question's user, and the step fails if it cannot, so no question is asked on vectors its history lacks. An evaluation draws only questions staged, and given fewer than it asked for it says so and asks those.

What breaks if it is undone: staging inside a trial again, which is how one history load sat over two and a half hours, and embedding every question of every set whether or not it is ever asked. load_history stays where a trial has no copy: TrialEntryPoints' convenience constructor, and an evaluation with no benchmark; retiring it decides what those do instead, so it waits for the owner.

## decision-a-benchmark-history-is-embedded-once-and-copied

load_history embeds a benchmark conversation's history once, into a kept user of its own named KeptHistory.UserPrefix and a hash of every exchange, and each trial's user gets it by one Data Explorer command that copies the kept rows, vectors included, with every id prefixed by the trial's user and Payload.Test set to the trial (KeptHistory.CopyCommand).Embedding was two fnEmbed calls an exchange, a few hundred exchanges a conversation, on every trial.

The trial still asks as its own user. A shared user would be quicker still and wrong: the question and Eve's answer are recorded as the asking user's turn, so the next run would recall the last run's answer as memory. The kept user is never asked anything, so it holds the benchmark's words alone; its id starts apart from a trial's, so a trial's purge, which goes by the trial's prefix, leaves it, and emptying Transcripts whole empties it, after which the next trial embeds it afresh. A changed history hashes to a new kept user.

The copy waits until every kept exchange has landed, because the Event Hub writes in batches and a copy taken early would have a hole in it; two trials loading the same history at once both write it, and the copy takes each kept turn once. Appending to Transcripts runs its update policies, so each copy gets its own Nodes and Edges. A host with no Data Explorer, as in the tests that give LoadHistory no way to read ids, embeds into the trial's user as before.

**Superseded in part**: by `decision-recall-is-moving-to-four-lanes-built-when-first-used`, built 2026-12-05; where the two differ, that section is true of the code.

---

## decision-eve-users-are-a-security-group-the-gateway-checks

Who may use Eve MCP is the membership of the security group eveusers, not being in the tenant: the gateway's sign-in reads the group's object id in the groups claim of the token Entra issues it, and puts it in the token it issues Claude, which Eve MCP's validate-jwt requires; eveappregistration asks Entra for security groups in its tokens (groupMembershipClaims SecurityGroup). The group is locked to the accounts the manifest declares and the person deploying: the Eve Users row adds those missing and takes out anyone else, so a member added by hand lasts only until the next deploy. Assigning the group to the enterprise application would do the same in Entra, but group assignment needs Entra ID P1 or P2; the claim check costs nothing. Undo either half and the door opens to every user in the tenant, or closes on everyone, the owner included. A token issued before a person joined lacks the group, so they sign in again; a person in more than 200 groups gets no groups claim and is refused.

## decision-eve-adds-people-as-her-own-identity

add_user makes an Entra account and puts it in Eve Users as the function app's own managed identity, which is eve's named identity, so no other identity is made for it. Entra lets it only once the owner has given that identity the User Administrator role in the Entra admin center, the least built-in role that both makes users and changes a group's members; until then Graph answers 403 and add_user says what to grant. The account is made at the tenant's default domain with a one-time password that must be changed at first sign-in, shown once to the caller and never written to Logs or a table. Eve Users is found by the instance's name, the function app's name with func taken off and users put on, so the test copy's add_user never adds to prod's group. Deploy All's Eve Users row still takes out anyone the manifest does not declare (`eve-documentation/DECISIONS.md#decision-eve-users-are-a-security-group-the-gateway-checks`), so a person add_user adds lasts only until the next Deploy All unless the manifest names them too; ending that lock is an access change waiting on the owner's word.

## platform-this-tenant-refuses-guest-invitations

Graph's POST /invitations answers 403 Forbidden, in the owner's tenant, a Microsoft-managed tenant whose external collaboration settings the owner cannot change, as the Eve Users row found on 2026-11-30. So no one outside the tenant can be brought in as a guest, by Deploy All or by hand, and the only people who can sign in to Eve MCP are users created in Entra in this tenant. Which of them may use Eve MCP is decided by the Eve Users group: `eve-documentation/DECISIONS.md#decision-eve-users-are-a-security-group-the-gateway-checks`.

## platform-apim-reads-a-double-slash-in-an-expression-as-a-comment

An APIM policy expression holding "//", even inside a string literal such as "https://host", is refused at deploy with "An opening ""//" as a comment to the end of the line, and a policy written on one line has no end of line. Write an address in an expression as "https:/" + "/host", as EveOAuth's Quote does.

## platform-apim-query-values-arrive-percent-encoded

In a policy expression, context.Request.Url.Query gives each value as it was sent, percent-encoding and all: Claude's redirect_uri arrived as https%3A%2F%2Fclaude.ai%2Fapi%2Fmcp%2Fauth_callback on 2026-12-02 and matched no allowed address. Decode a query value with System.Net.WebUtility.UrlDecode before comparing or carrying it, as EveOAuth does.

## platform-a-personal-accounts-registration-needs-a-verified-domain

An app registration that accepts personal Microsoft accounts (signInAudience PersonalMicrosoftAccount) refuses any identifier URI not on a domain the tenant has verified: Graph answers 400 HostNameNotOnVerifiedDomain, as it did for https://eveapimanagement.azure-api.net/eve-mcp-personal/mcp on 2026-11-30, although Microsoft Learn's signInAudience validation table names no such rule. eveappregistration, a single-tenant registration, does hold the gateway's azure-api.net address, so the rule bites only once personal accounts are accepted. Claude's connector sends the MCP address as its resource (AADSTS9010010), so that address has to be an identifier: sign-in without an invitation needs a custom domain, verified in Entra and put on APIM, before its registration can exist. Until then a person outside the tenant is invited as a guest and signs in through eveappregistration, as README's Who may sign in says.

## platform-an-event-hub-consumer-group-answers-429-just-after-a-delete

A read of an Event Hub consumer group in the seconds after it is deleted can answer 429 Too Many Requests rather than 404, so a readback that treats anything but 404 as a failure fails a deploy that worked. A readback after a delete asks again on 429 before it judges; 1.2026.1201.700's four failed Deploy Alls were this

## decision-the-gateway-signs-claude-in-with-its-own-token

Claude's custom connector never redeems a refresh token (anthropics/claude-ai-mcp #228), so while Entra was Eve MCP's authorization server the sign-in lasted as long as Entra's access token, about an hour. The gateway is now the authorization server Claude sees (EveOAuth, /eve-oauth): /register answers any client, /authorize carries Claude's request through Entra in an HMAC-signed state, /callback redeems Entra's code as eveappregistration's public client with PKCE, requires Eve Users in that token's groups and hands Claude a signed code bound to Claude's PKCE challenge, and /token issues an HS256 token for 30 days and a refresh token for 180. Nothing is stored between requests; everything is signed with the secret named value eve-oauth-signing-key. The cost is that a stolen token is good until it expires: put a person's object id in the eve-oauth-blocked named value to refuse them at /token and at Eve MCP at once, or delete the signing key and deploy to sign everyone out. Deploy All makes both named values once and never rewrites them. The gateway's token carries the person's object id, and since 1.2026.1211.1411 their name and sign-in address from Entra's token, so a page that holds it can say who is signed in without a call; a refresh carries them on, and a token issued before then has neither until the next sign-in. Undo it and Claude is signed out hourly again.

## decision-recall-packs-chunks-not-transcripts

Recall compares and packs only a turn's summary and its chunks; a whole transcript is never a candidate (EnrichPrompt.PacksTranscripts). A transcript is mostly the words around a fact, so packing it spent tokens on filler and let a turn that merely repeated the prompt's words, "I don't know" included, outscore the fact that answered it. The transcript stays the record behind its chunks, on the Transcript page and, on demand, through a citation. Undoing this brings back whole turns into the Packed Prompt and their word-matching ties. A turn with no chunks cannot be recalled, so the owner purged and started clean when this shipped rather than backfilling.

## decision-a-citation-is-asked-for-never-packed

get_citation returns the exact exchange behind a memory only when a chat calls it, and the Packed Prompt never carries the exchange or its turn's id. A chat names the memory by its words as packed, since an id would cost tokens on every memory to serve the rare one asked about. Only the caller's own turns are read, the person named from the token by NameAskingUser, so one person cannot cite another's words. Packing the exchange instead would undo decision-recall-packs-chunks-not-transcripts.

## decision-a-benchmark-turn-is-summarized-once-ever

A trial copies its question's staged history through send_event, and every copied turn was summarized and restated by Sonnet again, each run, for words that never change; on 2026-12-09 that was most of about fifteen dollars. Now a summary or restatement asked for a turn on the automated channel is first looked up in SummaryCache by the SHA-256 of the model, the instruction and the words, and the model is asked only when nothing is kept; what it answers is sent through the records hub, routed to SummaryCache, and kept. Only the automated channel's turns are kept, a benchmark's invented people, so the cache never holds a person's own words and no purge of a person needs to reach it; it is kept by a purge of benchmark data too, since its whole point is surviving the next trial. A cache that cannot be read or written costs only the model call it would have saved.

What breaks if undone: every evaluation pays Sonnet for its whole history again, about two dollars a run on PerLTQA. What breaks if the channel rule is loosened: a person's words would sit in a table their purge does not reach.

## decision-a-lexicon-is-loaded-by-its-definition-alone

LexiconDefinitions lists every lexicon eve can load: its key, its files each with a pinned address, the converter that reads them by name and the table its rows go to. download_lexicon, stage_lexicon and import_lexicon take only a key, so a tool can fetch nothing that is not listed, and a new lexicon, large or small, is one more definition and its converter. The desktop's Download reads the same definitions until its buttons go.

What breaks if undone: a tool that takes an address fetches whatever a model names into eve's storage and tables; a second list of addresses drifts from the first.

## decision-only-an-admin-or-eve-loads-a-lexicon

The lexicon tools change what fnParse reads for everyone, so they are not every signed-in person's. The gateway reads its admins named value, object ids seeded with whoever first deploys it and the owner's to edit in the portal, and sets Eve-Admin on every call over anything the caller sent; the function app refuses a gateway call without it, refuses a person signed in to the desktop outright, and admits a managed identity that names no one, which is eve herself. Two checks, the gateway's list and the function's refusal, so neither alone decides.

What breaks if undone: any member of eve's users replaces a lexicon; a client that sets Eve-Admin itself is believed if the gateway stops overriding it.

## decision-a-lexicon-step-runs-from-its-own-event-hub

A Wiktionary download is about 3 GB and its conversion runs far past the 230 seconds any HTTP call is given, so each tool sends its step to the lexicon-jobs hub and answers at once, and run_lexicon_job, an Event Hubs trigger on the namespace and connection embed_turn already uses, does it under host.json's two-hour limit, writing how it went to Logs under import. Not a storage queue: the app's storage account is closed to public traffic by tenant policy and has a private endpoint for blob alone, so a queue would need a second endpoint and zone. For the same reason a lexicon's files are kept in that account's blobs, which the app reaches through its network, but its rows go to Data Explorer through the cluster's own temporary storage, as the desktop's Import sends them. host.json starts a group with no checkpoint at the start of the stream, since lexicon-jobs has none until its first job is done and would otherwise skip it; a failed step is logged, never thrown, so the trigger never runs a 3 GB download again unasked.

What breaks if undone: a step started inside a call is cut off at 230 seconds; with fromEnd, the first job ever sent is skipped, and so is any sent while run_lexicon_job has no checkpoint yet.

## decision-a-web-interface-reads-eve-through-mcp-alone

A page served from Azure for the owner, the web interface, calls eve's MCP tools through the gateway, signed in as any chat is, and never Data Explorer, a function's route or a storage account directly. What a page needs that no tool gives is a tool first, built so a chat can ask it too: get_cost, the first, answers each UTC day's Claude and Azure cost, the month to date and the projected month as numbers, from the same CostAnalysis the desktop's Costs page uses, so the page, a chat and the desktop cannot disagree. A figure the data cannot reach is null, never zero. The function app holds no deploy manifest, so get_cost gives Azure as billed, not split by channel as the desktop does. Version zero of the console is one page the gateway serves itself under the prefix alone, so it shares an origin with the gateway's sign-in and Eve MCP: no host, no CORS and no new resource. It signs in by the same OAuth flow as Claude's connector, the gateway letting its address through as a redirect beside Claude's, and keeps its token in the browser's session storage, gone when the tab closes.

**Breaks if undone.** A page that queries Data Explorer itself needs its own sign-in, its own rules and its own copy of every query, and its numbers drift from what a chat is told.

## decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes

A lexicon's files and a benchmark set's files are downloaded by the function app into its own storage account, the lexicons container and the benchmarks container, and stay there; nothing is downloaded to a person's machine for the MCP tools. Before each file is fetched, the source is asked for the file's version without fetching it, and the copy kept is fetched again only when that version has moved on (DownloadFreshness.FetchReason): by entity tag where the source gives one and the copy recorded one, by the source's last-modified time against when the copy was written otherwise. A source that says neither keeps the copy it has, since nothing says it changed. A lexicon whose files were all current is not converted again, and a benchmark set's rewrite is made again only when its files are newer than it. Benchmark steps run from the benchmark-jobs hub on the same terms lexicon steps run from theirs (decision-a-lexicon-step-runs-from-its-own-event-hub), in the order download_benchmark, import_benchmark and stage_benchmark.

**Breaks if undone.** Every download fetches again what is already kept, Wiktionary's 3 GB among it; a copy kept before tags were recorded is fetched once more on its first check, then compared by tag.

## decision-run-tests-only-the-classes-a-change-reaches

Run keeps, after each run that passed, the hash of every file the suite compiles. The next Run compares: a changed source file reaches every test file that names the type it is named for, a changed test file reaches itself, and only the classes in those files run, after the same full build. Nothing recorded, a day past the last full run, a project or other non-code file changed, or more than three fifths of the test files reached, and the whole suite runs. The package audit, three calls to NuGet, is asked again only when a project file changed or a day has passed. GitHub's check on every pull request still runs the whole suite, so a test a change breaks through a type it never names is caught before a merge. TestLineage holds the rule; the record is test-lineage.json in the app's local folder.

What breaks if undone: every Run runs about 3,000 cases for a one-line change. What breaks if loosened: a test reached only through a type it never names is not run on the owner's machine until the daily full run or the pull request's check.

## decision-the-gateway-is-republished-only-when-what-it-serves-changed

The API Management MCP Server step deploys one template of about a hundred APIs, schemas, operations, tools and policies, and while it runs, about ten minutes, eve's tools answer 404 "Resource not found". GitHub runs every row on every merge, so every merge took the tools away. The step now hashes what the template serves: its text, every policy it is handed, the function app's host, the application id and the Eve Users group. The web page is not in that template at all: it is its own small template, published in seconds after the tools when they changed and on its own when they did not, so a change to the page, the most frequent kind, never takes the tools away; what the step publishes still names the page, so a page change still runs the step. The hash is kept on the gateway as the named value `{prefix}-mcp-published`, where a run from GitHub or anywhere else can read it. When it differs, the whole template runs and the new hash is written after it succeeds. A write to the MCP server resource itself takes every tool away, and the template then writes them back one after another, which is why the tools past the first few answered 404 for ten minutes: during a republish the tools came back in the template's order. So the server is written only when it does not exist yet (mcpServerExists); a server that exists is left alone, and only its tools, operations and policies are written over it, each in place. A change to the server's own properties, its display name or path, then needs it deleted by hand first, or the parameter forced.

What breaks if undone: every merge takes the tools and the web interface away for ten minutes. What breaks if the hash leaves something out: a change to it is not published until something else changes. A change made by hand in the portal is not seen either; deleting the named value forces the next run to publish everything.

## decision-a-deploy-step-runs-only-when-its-lineage-changed

The desktop's Deploy All kept, for each step, a fingerprint of the source it publishes (DeployLineage) and skipped a step whose fingerprint was unchanged within seven days. GitHub's deploy keeps no such record, so since 1.2026.1213 every merge runs every row, and DeployLineage is read by nothing but its tests; it is in BACKLOG with the other deploy tooling waiting for the owner's word. The one step that cost a merge something visible, the gateway's MCP template, keeps its own record on the gateway instead: decision-the-gateway-is-republished-only-when-what-it-serves-changed.

What breaks if it comes back as it was: a record kept on one computer skips steps for that computer alone. A record any runner can read has to live in Azure, as the gateway's does.

## decision-gold-chunks-are-distilled-by-subject

Chunks have three tiers above the Transcript, the raw record kept forever: Bronze, Real-Time Chunk, a turn's atomic facts as said; Silver, Re-Chunk, the nightly clean-up; Gold, Distilled Chunk, the aggregated view of one subject, read first. Each tier has one job, and a chunk names its subject in its own words. distill_chunks reads up to 200 of a person's current Silver facts about one subject, numbers them for Haiku, and keeps each atomic fact two or more Bronze chunks in two or more turns behind them support (see decision-gold-is-made-from-silver-and-recalled-by-subject): one fact a chunk, a compound statement split, a lasting fact over one that ages, facts that disagree over time written as how often each holds. Each fact goes through the Event Hub to GoldChunks with its subject, count, first and last said, its turns, the chunk keys behind it and the model; nothing is replaced, and a subject's rows with the newest Distilled are its current Gold, older ones its history.

What breaks if undone: matching chunk to chunk on a cosine bar kept "is a husky" and "is a six-year-old husky" apart; comparing new chunks with a person's whole history on vectors ran Data Explorer out of memory twice; a random page of chunks rarely puts two that say the same thing together, so the page is chosen by subject; one sentence keeping every detail made compound chunks, so Gold is one fact a chunk; replacing a table with .set-or-replace treated Data Explorer as a database to update, where appending keeps every distillation and its time. The near-identical fold_chunks, its pipeline and start_chunk_fold are approved for deletion in their own pull request.

## decision-a-gold-fact-was-said-in-two-or-more-turns

A Gold fact stands on two or more Bronze chunks of one speaker that come from two or more turns (ChunkDistilling.FewestTurns). Two chunks of one turn are one saying split in two, not the same thing said again, so they are no evidence that it holds; a fact the model writes from one turn alone is left out, and distill_chunks lists it under quarantined as "was said in one turn only". The Silver behind it stays as it is; only Gold asks for the second turn.

What breaks if undone: a turn about eve's own build that used a dog as its example gave her two EveSummary chunks saying the same build rule, and with no build term in them, the AboutEve gate let it through, so the dog's Gold held "Filing advice about ... under the asker's name is a defect". Every true Gold fact about her stood on two or more turns.

## decision-gold-is-made-from-silver-and-recalled-by-subject

Since 1.2026.1221.1733 Gold is made from Silver only: distill_chunks reads a subject's current Silver, by the subject Re-Chunk gave it or by its words, and each Gold row's ChunkKeys are the Bronze keys of the Silver facts it cites, so a Silver fact said in two Bronze chunks of two turns is enough (see decision-a-gold-fact-was-said-in-two-or-more-turns) and a Gold row needs no column naming its Silver: the Silver behind it is every current Silver row whose BronzeKeys meet those keys, as ChunkTiers.SourceSilverQuery reads it for the Chunks page. rechunk_chunks given a subject reads the chunks naming it in that subject's newest six turns and leaves the read-through mark alone, so one subject can go through every tier without waiting its turn. Recall reads Gold by name, not meaning: Gold has no vector, so a subject's current Gold joins the chunk pile when a prompt word is that subject, its positions from ChunkRecall.GoldPositions, past both sides' Bronze. Silver joins the pile the same way, by subject, its positions from ChunkRecall.SilverPositions, past Gold's. A recalled row stands for what it was made from: ChunkRecall.Pile drops a Silver row whose Bronze keys a recalled Gold row already holds all of, and every Bronze chunk whose key is in a recalled Gold or Silver row's keys, the answer's keyed by its own position before AnswerPositions, so one fact never fills the top beside the chunks it came from.

What breaks if undone: Gold read from Bronze skips Silver, so the tier that names each fact's subject never reaches the one recall reads first; a subject's Re-Chunk that moved the read-through mark would leave every older turn behind it unread.

## decision-silver-is-a-bronze-chunk-made-to-stand-alone

Silver is Re-Chunk, ChunkRechunking: Haiku reads each Bronze chunk beside the two turns before its own and rewrites it as one short sentence that stands alone, its subject named in full and only a date, number or name those turns hold added. It follows the medallion's Silver layer, the matched, conformed view of each entity (Databricks, "What is a medallion architecture?", databricks.com/glossary/medallion-architecture; Microsoft Learn, "What is the medallion lakehouse architecture?", learn.microsoft.com/azure/databricks/lakehouse/medallion). Conformed subjects: every fact carries one canonical subject, lower case with no article, so "she", "the dog" and "Rex" become rex. Every fact kept once: a fact said once survives into Silver enriched, as the layer keeps a validated, non-aggregated row per record; chunks that say the same fact share one SilverId and make one row listing every Bronze chunk, so repeats are counted; facts that disagree stay separate rows. A Bronze chunk no fact cites, an okay or a greeting, passes without becoming Silver; Bronze itself is never judged. Since 1.2026.1221.623 ChunkRechunking builds and gates the rows. Since 1.2026.1221.1226 rechunk_chunks writes them: SilverChunks gained SilverId, Subject, Lasting, BronzeKeys, ValidFrom, ValidTo, IsCurrent, Model and Rechunked, appended through the Event Hub as route_silver_chunks, and what fails a gate goes to SilverQuarantine by route_silver_quarantine. A call reads a person's Bronze in whole turns, at most ChunkRechunking.MostTurnsPerCall, after their read-through mark, a SilverChunks row whose SilverId is read-through and whose ValidFrom is the newest Bronze read; the mark exists because a chunk worth nothing alone leaves no Silver row to show it was read. A SilverId's newest Rechunked is its current version, as ChunkRechunking.CurrentRows reads it; IsCurrent is true as written and never updated, since rows are only appended. The paused fold's rows, with no SilverId, stay until the fold is deleted, and start_chunk_fold refuses while the fold is paused, because its .set-or-replace would wipe every appended row. What breaks if undone: without the mark a turn of greetings is read again on every call; reading part of a turn would leave its other chunks behind the mark, never read.

What breaks if undone: a Silver row copied from a single Bronze, as the near-identical fold made, adds nothing a reader can use; a subject spelled three ways splits one entity's facts three ways and Gold aggregates none of them; dropping a fact said once loses most of what a person says.

## decision-a-memory-is-made-with-what-was-said-around-it

A chunk read alone has nothing before it for "them" or a bare "yes" to point back to, so each chunker reads the person's transcripts around the one it chunks, as overlap does in retrieval: two settings, each a Heuristics row of Stage Chunk shown on the web's Settings page. Bronze Padding, for the live chunker, is how many transcripts before the new one are set ahead of its words, both sides, under a line saying they are there only to tell what words point to and are never chunked; it is a plain read of Transcripts in the same query as the setting, the person's own within a day and the same ConversationId, never a model call, and a read that fails or finds nothing chunks the turn without it rather than waiting. A live chunk can look back only. A benchmark's turn is never padded, so its SummaryCache keys stay as they were. A side that says only an okay or a yes is still skipped without a model call; the turn's restatement, which is padded, says what it answered. Silver Padding, for Re-Chunk, is how many before and how many after, since by then the rest of the conversation is there: two before and none after until changed. The padding block goes in the prompt, not the chunk instruction, so the instruction and every cached summary keep their keys. What breaks if undone: "Get rid of them." is chunked as nothing anyone can recall, and Silver can name a subject only from what came before.

## decision-a-silver-fact-is-versioned-not-overwritten

A Silver fact's rows share its SilverId, a hash of the person, subject and words; each row is a version, appended through the Event Hub, the newest Rechunked current. A version carries ValidFrom, the earliest turn behind it, and ValidTo with IsCurrent, which end it when a later fact replaces it, as a slowly changing dimension of type 2 keeps history in the Silver layer. A late turn that says a fact Silver already holds reopens it: ChunkRechunking.Revise writes a new version listing every Bronze chunk behind both, and writes nothing when its chunks are already behind the current version.

What breaks if undone: overwriting a fact loses what was true then, which the dated question "how old was Rex last year" needs; a second row for a fact said again double-counts it in Gold.

## decision-silver-is-gated-and-quarantined

Checks sit between layers, not inside them: a fact enters Silver only if it names a subject, says it in its own words, holds one sentence, says its detail rather than a placeholder such as "a certain date" or "someone", joins no two speakers and has a Bronze chunk behind it. One that fails goes to the quarantine with its reason, ChunkRechunking's NoSubject, NoBronze, MixedSpeakers, SubjectUnnamed, MoreThanOneFact or Placeholder, so a bad reply from the model is seen and counted rather than silently dropped or silently kept.

Gold has the placeholder gate too: distill_chunks leaves such a fact out of GoldChunks and lists it under quarantined in its answer, since Gold has no quarantine table of its own.

What breaks if undone: a gate inside Bronze would judge what was said before anything could be made of it; with no quarantine a model that starts writing "she" instead of the name loses facts with no trace; without the placeholder gate "Blu was born on a certain date" reached Gold, a fact that says nothing.

## decision-silver-is-incremental-and-rebuildable-from-bronze

Each Re-Chunk run reads only the Bronze written since the last one, and Silver can be rebuilt from Bronze at any time, since Bronze and the Transcript beneath it are never changed. Gold is made from Silver alone, never from Bronze, so the order is fixed: Transcript, Bronze, Silver, Gold.

What breaks if undone: reading every Bronze chunk each night costs a model call per chunk per night forever; a Silver that cannot be rebuilt makes every change to the instruction a one-way door.

## decision-gold-aggregates-current-silver-and-history-stays-in-silver

Gold, distill_chunks, reads a subject's current Silver facts only and aggregates them, how often, how many, since when, small and fast to read; the history of each fact, its earlier versions and their dates, lives in Silver. Each run re-reads a subject's Gold with its newest Silver and polishes it, appending a new version. Until Re-Chunk writes Silver, distill_chunks still reads Bronze, and its 22 rows made that way are replaced, by the owner's yes, once Gold can be made from Silver.

What breaks if undone: Gold carrying history grows like Silver and stops being the short view read first; Gold made from Bronze aggregates chunks that do not yet name their subject.

## decision-silver-chunks-fold-hourly-a-few-at-a-time-in-the-data-factory

DELETED with the old fold's code, deploy step and tool in the medallion pull request of 2026-12-21: Re-Chunk makes Silver now, appending, and the fold's .set-or-replace would have wiped every appended row. Deploy All no longer writes `{prefix}pipeline_fold`, `{prefix}trigger_fold` or `fold_chunks`, and retires the start_chunk_fold tool; the pipeline, its stopped trigger and the Data Explorer function stay in Azure until removed by hand. What follows is the fold as it was, kept for its lesson: the near-identical comparison of a person's chunks ran Data Explorer out of memory.

What breaks if undone: reading a benchmark's batch of thousands at once compared them all with each other and ran Data Explorer out of memory on every run, which paused the fold from 1.2026.1209.1956 to 1.2026.1219.227; comparing new chunks only with Silver and with each other never finds a fact said once last week and again today, so nothing a person repeats across days is ever counted; a Silver row for every lone chunk doubles the table and counts nothing; without the mark row a run that folds nothing never moves on and reads the same chunks forever. Rebuilding Silver whole each run costs every chunk against every other, which grows without bound; two folds at once take in the same Bronze twice, so the pipeline's concurrency is 1. Replacing SilverChunks needs Table Admin, and the grant mechanism grants by database, so the factory holds database admin, more than the one table needs. A purge deletes the Silver rows of the turns it removes; when that removes the newest Folded, Bronze after the new mark is folded again and counted twice. Bronze written before the restart is read only as older chunks to match, never folded among itself.

## decision-vectors-hold-1024-numbers

Every vector MaaS stores, a turn's prompt, each summary, each chunk and each noun or place in EntityVectors, is text-embedding-3-large asked for 1,024 numbers rather than its 3,072 (EmbeddingSize.Dimensions, sent as the embeddings call's dimensions). The model is trained so its leading numbers carry the meaning, so a cut vector matches nearly as well at a third of the weight on the Event Hub, in Data Explorer and in every cosine. Vectors of different lengths cannot be compared: check_cache reads only cached vectors of this length, and the change shipped with a purge of everyone's memory so no 3,072-number turn is left to score. Changing the size again means the same: a purge, or every stored vector cut with array_slice to the new length, which keeps them comparable since the leading numbers are the same.

## decision-the-response-is-read-through-its-summary-and-chunks

embed_turn embeds the Prompt and each chunk, and not the Response: recall reads an answer through what its chunks say, never by matching the answer's own words, and since recall reads chunks alone (decision-recall-reads-chunks-alone) no lane of the Response is scored at all. A Response vector cost an embedding call and about a quarter of every Transcripts row on the Event Hub; rows written before 1.2026.1209.1600 keep theirs, unread. Undoing it brings back the call, the weight and a lane that lets a long answer outscore the facts drawn from it.

## platform-a-function-name-cannot-start-with-an-underscore

The naming standard marked a private function with one underscore and one nothing on MCP touches with two, `__run_turn`. Neither platform takes that: Data Explorer refused `.create-or-alter function __fold_chunks` as not complying with its naming rules, failing the whole schema script and with it Deploy All, and Azure Functions requires a function name to start with a letter. The standard now says so: every name is plain verb_object and starts with a letter, and whether a function is offered on MCP is said in the first words of its docstring or summary comment instead.

## platform-a-self-join-carrying-whole-vectors-runs-data-explorer-out-of-memory

Folding paired every person's Bronze chunks with each other carrying both 3,072-dimension vectors on every pair, and Data Explorer refused it with LowMemoryCondition at 130 chunks. The pairs now carry the first 256 dimensions only, ChunkFolding.LinkDimensions, joined within one person and one kind, with a shuffle. text-embedding-3-large is trained so its leading dimensions stand for the whole vector, so the 0.95 bar is judged on the prefix; raising LinkDimensions buys fidelity at the price of memory, and carrying whole vectors into any self-join brings the refusal back. The prefix alone was not enough once the whole unfolded backlog was read in one run: with Silver empty every Bronze chunk ever written was paired with every other, and the hourly fold failed every Deploy All on 2026-12-09. A run now reads at most ChunkFolding.MostReadPerRun of the oldest unfolded Bronze, a batch never split, and the rest wait for the next hour; raising it buys catch-up speed at the price of memory, squared.

## decision-a-chunk-holds-no-date

A chunk's words hold no date unless the text named one; the day it was said is its Created, kept beside it and shown wherever the chunk is, as the Packed Prompt's stamp and the Chunks page's Last Turn. Dated words made every chunk of one minute open alike, filled each pill with the date rather than the fact, and would let folding join chunks by their date instead of their meaning. Putting the day back into the words brings all three back.

## decision-the-assistant-answers-to-the-name-its-person-chose

The product is eve; each person may give their assistant a name of their own with the header's pencil. The name is kept per person in Data Explorer's AssistantNames, append-only with the newest save winning, and enrich_prompt packs "You are {name}." first among the instructions, so every chat the person uses answers to it. A person who never chose one, a blank save and a failed read are all eve, so a missing table or a slow read never costs a turn. Keeping the name only on one computer would leave the chats answering to the default; packing it anywhere but the instructions would let the chat treat it as a memory.

## platform-the-windows-account-broker-cannot-always-add-an-account

Sign-in goes through the browser alone. The Windows account broker needs the account registered with Windows, and a managed laptop can refuse that: Windows' cap on work accounts is reached, and Connect is blocked because the machine is already managed by an organization, so the broker answers AADSTS50197, could not find the user, even with the right tenant and password. A fallback from the broker to the browser was tried and still showed the broken prompt first after every reinstall, since the app's local settings that remembered the fallback are cleared then. The browser takes any account of any tenant, and a passkey saved in the browser. Putting the broker back strands an account Windows cannot hold.

## platform-a-vault-made-before-its-exemption-is-closed-by-policy

On a tenant under the MCAPSGovDeployPolicies initiative, KeyVaultPublicNetworkModify sets publicNetworkAccess to Disabled on any vault made while the resource group has no exemption, and it does so as the vault is created. A tenant's first request for an exemption can be refused with CheckAccessPrincipalTokenInvalid, "try again later in 1 minute", so a first Deploy All on bare metal can reach the vault with no exemption written. The Key Vault step therefore creates no vault while the exemption is missing, and once the exemption holds it writes publicNetworkAccess and the network default back to their declared values on a vault the policy already closed, the only two guards it ever writes; anything else a guard finds is still reported and left. Taking the reopening away leaves a vault closed for good, and every model call refused with an authentication error that never mentions networking.

## platform-a-throttled-data-explorer-command-is-stopped-not-queued

When a bulk ingest or set-or-append meets Data Explorer's ingestion capacity, which is 1 on the one-node Dev cluster, its operation ends in the state Throttled with "The control command was aborted due to throttling. Retrying after some backoff might succeed." The operation never runs after that, and `.show operations` reports Throttled for it from then on. IngestInBulk therefore treats Throttled as an end: it sends the same command again after a wait that doubles from 15 seconds to five minutes, ten times at most, about half an hour in all, and then fails with what it met. Sending it again cannot load anything twice, because the throttled command loaded nothing. Waiting on a throttled operation id instead waits until the wait's own two-hour limit, saying Throttled every half minute.

## platform-a-new-apps-first-authentication-write-adds-an-empty-client-list

The first authsettingsV2 write to a function app that has never had authentication reads back with `defaultAuthorizationPolicy.allowedApplications` set to `[]`, though the body sent names no client applications, and `[]` is the portal's "specific client applications, none listed", which refuses every token. The same write sent a second time reads back without it. The Call Handler step writes at most twice and fails only when the second read-back still differs, so a first Deploy All on bare metal finishes the function app instead of stopping at Call Handler until the next run.

## platform-entras-sign-in-log-answers-slowly-and-then-throttles

Graph's `auditLogs/signIns` can take a minute and more to answer one filtered row, then answer 429, and past HttpClient's 100 seconds the request ends as a cancellation, which a step reads as itself cancelled. Eve Users reads it only to report when each member last signed in, so that read has a 20-second budget of its own and a miss is a line in the log. Graph's shared SendAsync turns any request that runs out of time into a TimeoutException naming the call, so no deploy step reports a slow Graph as "Cancelled" again.

## decision-every-action-and-every-function-answer-is-a-logs-row

What a person does and what the function app answers are read in Logs, not only on the screen. Every action begun on the footer writes a row of type windows when it starts, ends with its time, and fails with its reason, and every function invoke that answers writes a row of type function with its milliseconds, beside the failures and refusals that were already rows. Two things are left out on purpose: a page's reads, whose failures are logged where they are described, since Logs' own auto refresh would otherwise write a row every fifteen seconds; and read_logs, since reading Logs would otherwise write to them on every read. Taking either exclusion away floods Logs with rows about reading Logs.

## platform-an-api-management-api-display-name-is-unique-in-its-service

API Management refuses a second API whose display name another API in the same service already holds ("API with specified name ... already exists"), and its MCP server's ARM deployment fails whole when it does. Renaming an API's resource name in the template is therefore not a move: it adds a second API beside the first, since a deployment only adds, and the display name collides. To move an API to another address, change its path, a property, and keep its resource name, as WebInterface.Path does; to retire the old one, delete it by hand.

**Breaks if undone.** A template that renames an API's resource fails the API Management MCP Server step on its next Deploy All, as 1.2026.1211.651 did.

## decision-the-web-interface-has-one-look-every-page-takes

Every page of the web interface is built from one set of classes in WebInterface.cs and draws every chart through one of two functions, so a new page or chart looks like the rest without styling of its own:
- **page**: the desktop's canvas, white and rounded, filling the window below the header and never scrolling past it; a page names itself by its navigation item, never by a heading of its own.
- **fill and scroll**: share the page's height, a table scrolling inside its own panel.
- **toolbar**: the desktop's page bar, a light rounded bar of the page's tabs, choosers and standard buttons, each a glyph and a word, with its status at the right.
- **cards**: small figures read at a glance.
- **panel and panel-title**: white, rounded, a small title.
- **chart**: a chart sized to its panel; Chart.js draws it, pinned to one version and loaded from jsDelivr, so the web interface writes settings, not shapes.
- **stackedBarChart**: bars rounded, segments parted by a white gap, values labelled where a bar has more than one and totals above, a small quiet legend below.
- **lineChart**: a value over time as stepped lines, since a price holds until the next replaces it, with the same quiet legend.
- **pieChart**: a ring around the total, the largest five parts named and the rest as Other.
- **addWidgets**: every dashboard is gridstack.js's grid, pinned and loaded from jsDelivr, its widgets panels with a title and a body that the owner moves and resizes and this browser remembers.
- **tabs**: what sits beneath a navigation item, one row of quiet buttons with the open one filled, as the Queue's Backlog, Evaluations and Inbox are.
- **dataTable**: every table of rows is AG Grid Community, pinned and loaded from jsDelivr, its columns sorted and filtered from their headings as the desktop's HeaderFilter is; table.tree stays only for Cost's expanding vendor table until it moves to dataTable.
- **table.tree**: headings that stay while its rows scroll, a row expanding when pressed and collapsing when pressed again.
Colours and inks are CSS variables at the top of the style. A date chart shows the last five days, so a bar is wide enough to read.

**Breaks if undone.** A page styled on its own drifts from the rest, and the owner's "make it look like the others" becomes a rewrite of each page instead of a change in one place.

## decision-the-queue-is-a-table-of-items-each-kept-whole

eve's work and the owner's live in one table, QueueItems, not in files kept in the repository, so nothing waits on a commit reaching main to be kept. Each item is one definite thing, a task, an idea or a photo to review, with one id for life. Each change is a new row for that id, never an update, so the item is its latest row and its rows are its whole history of ideas. An item has an owner, Eve or the owner, whose move it is, so work passes back and forth by changing the owner, and a subject of two words, such as Web Interface, which the Queue page shows as its tabs. Owner and Subject replaced the queue (maas, eve, owner) and the tab (Backlog, Evaluations, Inbox) on 2026-12-12; Queue and Tab stay in the table, unwritten, since a column only goes on the end, and a row from before reads its owner from its old queue, the owner's as Owner's and the rest as Eve's. An item may sit inside another to any depth, by ParentId, and wait on any others, across branches, by WaitsOn, so the queue is a graph of items and not a list. It has a place, lowest first, and a status, Open, Waiting, Done or Dropped, with what it waits on. A recurring item says when it comes back. get_queue_items and set_queue_item are the only way in, an admin's alone, so a chat, the web interface and eve's own work read and change one queue.

**Breaks if undone.** A queue kept in a file is lost when a commit does not reach main, as an item was on 2026-12-11. An update in place loses how an idea changed.

## decision-priority-is-the-build-order-position-is-the-owners

A queue item carries two numbers. Priority is the order eve builds in: only her runs set it, and What's Next lists by it. Position is the owner's own arrangement on the Queue page: only his drags set it, and the page's Sort, Position by default, lists by it, falling back to Priority for an item he has never moved. A drag writes Position halfway between the new neighbours and never touches Priority.

**Breaks if undone.** With one number, every drag the owner makes to see items his way silently reorders what eve builds next, and every run's reordering scrambles the arrangement he made.

## decision-the-queue-manager-quotes-the-owner-never-paraphrases

The queue manager, enter_queue_asks, enters what the owner said in his own words: Haiku names each ask in a turn and quotes it, and a quote the turn does not hold, compared with spacing and curly quotes evened, is refused and shown rather than entered. An ask on an open item is added beneath that item's latest comment, not in place of it, since set_queue_item's comment is on its row alone and the latest one is what every run reads as the item's state. A new item is placed last, to be prioritized by the standing order. The scheduled runs' own turns, recorded under the owner with a prompt opening "(scheduled task", are never read as his asks.

**Breaks if undone.** A paraphrase lets the model put words in the owner's mouth that every run then builds from; a comment replaced rather than added to drops an approval or a status the next run needs.

## decision-eve-is-kept-hybrid-never-in-one-place

eve and what she keeps are never held only on premises and never only in a cloud, and never only in a tenant the owner reaches through an employer, since that tenant and everything backed up inside it are gone the day the account is. The Azure deployment is one copy. A copy on hardware the owner runs, and another in a cloud account he pays for himself, are the others. Every backup is planned against all three.

**Breaks if undone.** A backup kept in the same tenant as what it backs up is lost with the account it was meant to outlive.

## decision-eve-keeps-a-journal-of-her-own

eve keeps a journal, the table Journal, of her own thoughts, observations and intentions in her own words, which she alone curates and the owner reads. It is distinct from the transcripts, a record of what was said, and from the memory graph files the owner set up. An entry is never changed: a correction is a new entry naming the one it corrects. An entry names the queue items it gave rise to, so the queue items she owns can be traced back to the thought behind each item. write_journal_entry and read_journal are the only way in.

**Breaks if undone.** Without a place that is hers, what eve has come to think lives only in conversations, and "how have I changed" can only be answered from the owner's account of it.

## decision-decisions-are-a-table-of-their-own

Every decision, the owner's and the build's, lives in the table Decisions, one row per change and never updated, so a decision is its latest row and its rows are its history, as the queue keeps its items. A decision's id is its name as this file has always given it, decision-, platform- or incident- and the claim, so every pointer in the code still finds it, and its kind is read from that first word. A row holds what was decided, why, what would reopen it, whether it is In Force or Replaced and by what, its subject, and the queue item it settled. get_decisions and set_decision are the only way in, an admin's alone; set_decision writes straight to the table, not through the records hub, since a change is read back at once as the decision's latest row. The table is exported every hour with the other kept tables, and a purge keeps it. This file is moved into it section by section and removed only once every section is proven to be there. Until then the load decisions workflow copies it in on main whenever it changes, a section's body word for word with SavedBy DECISIONS.md, and proves every section is there; a section changed since with set_decision belongs to the table and the file never writes over it. It is not typed in through set_decision, since a model retyping half a megabyte cannot be trusted word for word.

**Breaks if undone.** A decision kept only in a file is read by nobody who cannot see the repository, and a manager that cannot look up what was settled proposes it again.

## decision-data-explorer-is-exported-to-private-storage-every-hour

Version zero of protecting Data Explorer: each kept table exports its new rows every hour as Parquet into the storage account's private export container, a folder per table. These are the tables a person or eve wrote and a purge keeps. The cluster writes as its own system-assigned identity with Storage Blob Data Contributor, never a key. Tenant policy keeps the account closed to public networks and the cluster is not in the virtual network, so the cluster reaches the account through a managed private endpoint of its own, which Deploy All asks for and approves on the account by its request message. Blob and container soft delete keep a deleted file 14 days. It protects against a dropped or emptied table, not against losing the tenant, which decision-eve-is-kept-hybrid-never-in-one-place answers. A container per user is the next step, once each table's rows say whose they are.
- **Set up is not running**: every Deploy All reads each export's last run and restores QueueItems from its Parquet into RestoreCheckQueueItems, never over the live table, counts it against the live one and drops it; a failing export or an empty restore is a Logs error, since nothing else watches the hourly runs

**Breaks if undone.** A purge or a bad command against a kept table is lost for good, since Data Explorer keeps no copy of its own outside the cluster.

## decision-deploy-all-moves-to-github-one-step-at-a-time

Deploy All runs only while the owner's desktop app is open, so deployment moves to GitHub Actions. It moved a step at a time until 1.2026.1213.1813, when `eve-deploy all` began running every row against a second instance, eve, as decision-github-deploys-a-second-instance-beside-the-desktops says; the web interface's page for maas is still the one step GitHub runs against the desktop's instance. A step that moves is run by eve-deploy, a console project that links the same eve-interface files as eve-tests through eve-linked-source.props, so GitHub runs the code the desktop runs rather than a copy; the workflow holds the sign-in and eve-deploy writes what the workflow puts to Azure. GitHub signs in as a user-assigned managed identity that trusts only the repository's main branch through a federated credential, so no password is stored, and it holds only the roles its steps need: API Management Service Contributor on maas's gateway for the page, and Contributor and Role Based Access Control Administrator on the group eve for the instance. Deploy All makes the identity, the row GitHub Deploy Identity from github-deploy-identity.json, and grants its roles through the manifest like every other identity's; only the three GitHub secrets are set by hand, since the app cannot reach GitHub. The first step to move is the web interface's page, on every merge that changes it.
- **What breaks if undone**: a merge reaches Azure only when the owner opens the desktop and Deploy All runs
- **The repository is public**: the subscription, tenant and client ids are kept as secrets, though none is a password, because a variable shows in the run's log
- **Both deploy the page until the desktop step retires**: Deploy All's gateway template still carries the page's policy, so whichever runs last wins, and both write the same page from the same source

## decision-github-deploys-a-second-instance-beside-the-desktops

GitHub deploys a whole instance of Eve, named by appsettings.json's gitHubDeploy prefix, eve, into a resource group of its own, while the desktop's instance, maas, runs untouched until the new one is proven; naming the new one after the old made no sense. The GitHub identity holds Contributor and Role Based Access Control Administrator on that group and no role above it, granted by the desktop's row Role Assignment GitHub Deploy Resource Group, so a mistake in a run cannot reach the desktop's instance or the subscription. What only a person may do stays a desktop row, run as the owner against the GitHub instance's names through DeployInstanceStep with the same code that does it for the desktop's own: the application registration, the Eve Users group, the vault with the policy exemption written before it, since that exemption is linked to the management group the tenant's policy is assigned at, and the empty group itself, which carries the registration's client id and the group's id as tags because the identity may not read the directory.
- **What breaks if undone**: granting at subscription scope lets a run touch maas; letting GitHub create the group or the registration needs a directory or subscription role no workflow should hold
- **Rows run before the instance exists fail until it does**: a desktop row for a resource GitHub has not made yet reports that, and passes on the next Deploy All after GitHub's run
- **One catalog, one order, two callers**: DeployStepCatalog says which class does each row's work and DeployScheduler runs rows by the declared edges; eve-deploy's `all` and `person` both call them, so a row added once is deployed by whichever of GitHub and the owner can run it, and a row marked needsPerson is left by a headless run to the desktop
- **The group is eve; the names Azure holds globally are evememory**: the first names check found evevault, eveapimanagement, evefunctionapp, eveeventhub and evefoundry answering in public DNS for another subscription, so gitHubDeploy declares the group eve and the prefix evememory, and every name composes from the prefix while the group keeps its own; the directory's names, not global, follow the group, eveappregistration and eveusers
- **The run reports where the desktop reads**: eve-deploy sends its lines to the instance's own records hub as deploy rows, so that instance's Logs page shows a GitHub run beside a desktop one; the public run log masks the publisher's address and shows the subscription only as the masked secret
- **Since 1.2026.1214.615 they are one instance**: the desktop's appsettings.json names the same group and prefix as gitHubDeploy, eve and evememory, so the desktop deploys and reads the instance GitHub deploys, its person rows make GitHub's identity, evememorygithubdeploy, in eve itself, and maas is left for the owner to delete; a later instance would be a new gitHubDeploy beside it, as eve was beside maas

## decision-a-test-instance-not-made-yet-is-a-notice-not-a-failure

A dated branch's deploy into the test instance, while its resource group is not yet made and tagged by the owner's person rows, deploys nothing and ends green with one notice from the names step saying so; it fails only when the group exists and a row fails. Until 1.2026.1221.1813 it failed, so that a green run never read as a deploy, and every pull request carried a red failure nobody could act on, hiding the real ones.
- **What breaks if undone**: every branch push shows a failed deploy again, and the owner learns to ignore red
- **The notice is the record**: a green test deploy is read with its notice; the instance is made by the person rows (q-ecaa2f8e3a), not by a run
- **Not made is not unreadable**: only a group not found (404) is a notice; one that answers 403 or any other refusal fails the run, as the next section says

## decision-a-test-deploy-that-cannot-read-its-group-fails

The names, deploy and health steps stop red with an error naming the group and its status when the instance's resource group exists but cannot be read, a 403 above all; only a group not found is the not-made-yet notice above. Until 1.2026.1222.1408 a 403 was a warning, and every test deploy passed green for days while deploying nothing, so the conflicts it should have met all surfaced the first time it could read the group.
- **What breaks if undone**: a deploy identity that has lost or never had its roles reads as a healthy deploy, and what is waiting to break stays hidden
- **The person run is not stopped**: eve-deploy person makes the group and grants the roles, so it goes on past a group it cannot read yet

## decision-infrastructure-is-bicep-one-file-per-resource

Azure infrastructure is written in Bicep, one .bicep file per resource, kept beside the step code in eve-interface/Deploy, since the deploy lineage fingerprints that folder's top level. eve-bicep.props compiles every file to ARM JSON in one bicep build before BeforeBuild and embeds each as eve.Deploy.<name>.json, the same resource name a hand-written template had, so a step deploys it unchanged and the template sent to Azure stays readable. Resources share a file only when one cannot exist without the other, as a federated credential cannot without its identity. An ARM role assignment is a resource like any other: RoleAssignmentTemplate picks the file for its scope's type, one per type a grant is scoped to, and deploys it into the scope's own group; a scope no file covers is refused rather than PUT another way. A step that reuses a resource still reconciles it in place, so a template is deployed only for a resource that is missing, or for a vault, which a PUT replaces whole. Undoing it means restoring the hand-written JSON under the same names; moving a .bicep into a subfolder hides it from the lineage and Deploy All stops rerunning its step when it changes.

## platform-github-names-a-repository-by-its-ids-in-a-token

GitHub's Actions token names the repository with each name followed by its immutable id, repo:owner@ownerId/name@repositoryId:ref:refs/heads/main, not the plain repo:owner/name form its older documentation shows, and Entra matches a federated credential's subject exactly, refusing the sign-in with AADSTS700213 otherwise. The GitHub Deploy Identity row reads the two ids from GitHub's public description of the clone's origin repository and trusts that subject, so a renamed account or repository still signs in and no id is written into a tracked file.

## platform-github-allows-sixty-unsigned-api-reads-an-hour

GitHub's REST API answers an unsigned caller sixty times an hour per address, then 403 rate limit exceeded, and every unsigned reader on the owner's device shares that one allowance. The person run is a new eve-deploy process every time main moves, which on a busy day is several times an hour, so the GitHub Deploy Identity row's read of the repository's ids spent it on 2026-12-22 and every row after it went Not attempted. The ids never change, so the subject is kept in a file under the device's local application data for a day and a refused read uses the kept one; reading it every run brings the failure back, and keeping it for ever would miss a repository made again under the same name.

## platform-cost-management-throttles-with-429

Azure Cost Management's query API answers 429 Too many requests when the tenant has spent its query quota, and on a shared tenant other people's jobs spend it, so one query a day can still be refused. The Azure figures went silent from 2026-12-10 while Anthropic's carried on, and the run of 2026-12-13 shows the 429 on the Azure query. The two cost queries now retry four times five minutes apart; they write nothing, so a retry cannot double a row. Taking the retry away brings the silent gap back.

## decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces

A new instance starts with the past of the one it replaces: eve-deploy's copy-data, run by the copy into eve workflow on demand, appends every table of the old database into the same table of the new one by a cross-cluster query run on the new cluster as GitHub's identity, which reads the old database as a viewer granted by the desktop's Role Assignment GitHub Deploy Data Explorer row.
- **Not through Event Hub**: the copy is one bulk append per table, run once at a cutover; sent through the records hub every row would travel again as an event and be routed by the update policies a second time, so it goes straight to the cluster, the exception CLAUDE.md allows when the round says why
- **Update policies are off while it runs**: a copied source table, EventHubRecords above all, would otherwise route its rows into tables the copy fills itself, doubling them; each policy is put back as it was, whatever happens
- **The receiving schema decides**: each table is projected onto the new instance's columns, cast to its types, an absent column empty and a retired one left behind, since the new schema is the one the code reads
- **Safe to run again**: each append is tagged copied-from-<prefix> and refused when an extent with that tag exists, so a second run adds nothing; a later copy of rows written to the old instance after the first needs a tag of its own and a filter, which is the cutover's work
- **What breaks if undone**: without the viewer grant the copy is refused 403; without the tag a rerun doubles every table; with policies left on, every routed table holds its rows twice
- **Run by the person where GitHub cannot reach**: when the new instance has a new GitHub identity, which holds nothing on the old one, the desktop does it as the owner, who can read the old and write the new: appsettings.json's copyFrom names the old instance by its names as they are, the row Data Explorer Copy runs the same copy, and the Anthropic Key rows copy a missing key from its vault; the workflow stays for a cutover's later rows

## decision-azure-resources-are-named-prefix-and-microsofts-abbreviation

Every Azure resource is named for its instance's prefix, eve, and Microsoft's abbreviation for its type from the Cloud Adoption Framework's list, held once in AzureResourceCodes: everg, eveapim, evekv, evedec and evededb, eveevhns, evefunc, eveasp, evevnet, evepep, evedf, evef and its project eveproj, evest, and GitHub's identity eveid.
- **Why abbreviations here and nowhere else**: these names are global across every Azure customer, and the full words were taken, evevault, eveapimanagement, evefunctionapp, eveeventhub and evefoundry among them, which forced the longer evememory; the owner chose the short codes over a longer prefix, and CLAUDE.md's naming standard names this as its one exception for Azure resources
- **No leading a for Azure**: a code's a that only says Azure is dropped, since every resource here is Azure's: the Data Factory is evedf, from adf, and eveadf was taken besides. An a that stands for a word stays: apim's API and asp's App. Foundry is evef, for Microsoft Foundry, its current name, since the a of Microsoft's aif stood for AI, a word the product has since dropped
- **Not Azure resources**: the Entra registration and the users group keep full words, eveappregistration and eveusers, named for the prefix rather than the group, so a new group never needs a new sign-in
- **What breaks if undone**: the function app finds the trial pipeline by turning {prefix}dec into {prefix}df, so a cluster or factory named another way leaves evaluations without their pipeline

## platform-a-lone-tool-argument-reaches-the-api-as-its-bare-value

When an MCP tool that API Management makes from a REST operation is called with exactly one argument, the gateway sends the REST API that argument's bare value as the body, `Waiting` or `5`, rather than `{"status":"Waiting"}`; with two or more arguments it sends the object. Other users have reported the same on Microsoft Q&A (May 2026). Every eve function reads its body as an object, so each one-argument call failed: the web dashboard's cost widget, which passes only `days`, always did. Only Ocp-Apim-Subscription-Key crosses from the MCP server's policy to the REST API's, so the MCP server's policy adds the arguments to that header, after ` eve-arguments:` and in base64, when there is exactly one. The REST API's policy checks the token before the marker and sets the body back from what follows it. If the gateway is fixed, the header carries an object identical to the body, and nothing breaks.

## decision-several-pull-requests-at-once-meet-only-where-they-settle-themselves

Unrelated clusters are built at once, each on its own branch, and one merger lands them on main in turn. Every pull request touches two places, the top of CHANGELOG.md and the manifest's version, so those settle without judgement: `.gitattributes` merges the changelog by union, keeping both entries, and the merger restamps the version to the merge minute after merging main into the branch, then waits for that push's build and test before merging. Every other conflict is read from both sides.

Undone, the union line makes every second pull request conflict on its changelog entry, and merging a branch whose build and test ran before main moved lands code that was never built together; a merger that takes one side of a conflict whole drops the other pull request's work without a trace.

## decision-github-merges-a-passing-pull-request-itself

A run that opens a pull request it may merge on the standing word turns on GitHub's auto-merge for it, and GitHub merges it once its checks pass; no scheduled model session waits to press merge. Two repository settings make this work, both set by the owner, since no agent session may change repository settings: Allow auto-merge, under Settings, General, Pull Requests; and a branch ruleset named main, active on the default branch, requiring the build-and-test check to pass, restricting deletions and blocking force pushes, with no bypass list. Auto-merge waits only for checks a rule marks required, so without the ruleset a pull request would merge before its build and test. Undoing either setting returns merging to the Hourly, which falls back to merging a passing pull request itself when auto-merge is refused. deploy-evetest is not required, since it fails until the test environment's access exists.

## decision-github-levels-a-branch-whose-only-conflict-is-the-version

The ruleset on main does not require a branch to be up to date, so a passing pull request is held back only by a true conflict, and the one every pull request meets is the manifest's Version line. The workflow level branches runs on every push to main and does the merger's leveling for each open pull request from this repository: it merges main in, and when the manifest is the only conflicted file and differs from main's in nothing but its version, takes main's manifest with the version set to the merge minute, gives the changelog's union join its blank line, pushes, restamps the title's build and starts the branch's build and test by workflow_dispatch, since a push by the workflow's own token starts no workflow. That dispatched run posts its verdict as the commit status build-and-test, since its check alone does not open main's gate (platform-a-dispatched-check-does-not-satisfy-a-required-check). A branch that merges cleanly is left alone, and one with any other conflict is left for its own run with a warning in the workflow's log. Only a pull request set to merge itself is leveled on a push to main; one held for the owner is left alone until it is about to merge, and is leveled once when its auto-merge is armed (the pull_request event's auto_merge_enabled type, or the quarter-hour schedule when it is in conflict, platform-a-pull-request-in-conflict-starts-no-pull-request-workflow) or by Run workflow with its number, since each push emails him and starts a build and test nobody waits on. A run working on a branch the workflow has just pushed finds its own push refused, and fetches and merges as for any moved branch.

Undone, every merge puts each other passing branch in conflict on that one line, and auto-merge waits until a scheduled run comes by to level it, one run's quarter hour per merge. Leveling held ones too sent the owner eight emails in twenty minutes for four pull requests that were waiting on him, not on main.

## platform-pull-request-target-is-blocked-in-a-public-repository

Since December 2, 2026, GitHub blocks the pull_request_target event by default in every public repository unless an Actions event policy allows it, and a blocked run ends startup_failure with no jobs and no log a session can read. This repository is public, so a workflow that must start on a pull request's event uses pull_request, whose token writes for a branch of this repository as the workflow's permissions block allows. What breaks if undone: level branches' auto_merge_enabled path fails at startup on every arming, as it did on its first firing, and a held pull request is never leveled when it is armed.

## decision-a-subject-is-matched-by-how-it-sounds

Recall joins a subject's Gold and Silver to a prompt word by name or by how it sounds, since a name said by voice arrives spelled as speech writes it: Blu comes in as "blue". ChunkRecall.SpokenKey is the name's first letter and then its letters other than a, e, i, o, u, y, h and w; two names with one key are one name only when they share their first two letters and differ in length by one at most (SoundsLike), so Blu and blue match and Bill and ball do not. A match by sound scores SpokenScore, 0.95, under the 1.0 of a match by name. The join reads the prompt's own words beside its nouns (ChunkRecall.PromptNames), a noun keeping its own spelling, since the parse makes no noun of "blue" in "What is blue like?"; a word that named a recalled Gold or Silver row weighs in the chunks' Word Score (ChunkRecall.SubjectWords), or that row would score only its prompt closeness, 0 for a row with no vector.

What breaks if undone: an exact join misses every name speech spells another way, and the prompt packs a run's chatter about asking the question instead of the subject's Gold; a key without the first-two-letters and length test joins every short name to every word with its consonants.

## decision-an-unrefined-chunk-carries-its-turns-before

A Bronze chunk that Re-Chunk has not read past (the person's read-through mark in SilverChunks) and that no current Silver row stands on is unrefined: recall packs it with the two turns said before its own, each side cut as Re-Chunk cuts it, under "Said before it:" (ChunkRecall.Pile's Unrefined, EnrichPrompt.PackList). A fresh chunk like "when I get back the HOA is next" means nothing without the turns that led to it, and Silver is what would have given it its subject; once Silver covers it, the chunk or its Silver row stands alone, so the turns cost tokens only in the gap before the nightly run. Undoing this loses the newest memories' context until Re-Chunk runs; packing the turns for every chunk would bring back the filler decision-recall-packs-chunks-not-transcripts removed.

## platform-a-pipeline-whose-failure-path-succeeds-reports-succeeded

Data Factory calls a run Succeeded when an activity fails and the activity that depends on its failure succeeds, the try-and-catch shape, so a run of pipeline_errors that restarted the function app looks like any other quarter hour in the factory's monitor. The restart is therefore told to triage_errors itself: the call after the restart carries why the first call failed (restartedAfter), and triage_errors puts it on the queue as a cause of its own, "Error in function app: Restarted: …", counted and reopened like any other. What breaks if undone: dropping restartedAfter, or relying on the run's status, hides every restart, and a function app that stops answering every hour is restarted every hour with no one told.

## decision-the-errors-pipeline-reruns-a-scheduled-run-once

Beside its triage, pipeline_errors reads the factory's runs that failed in the quarter hour before its trigger fired (queryPipelineRuns) and reruns each once from where it failed (createRun with isRecovery and startFromFailure), as the factory's identity, which holds Data Factory Contributor on the factory alone. Only a schedule's first run that no rerun has followed is taken (runId equals runGroupId, isLatest, invoked by a ScheduleTrigger, not pipeline_errors itself), so a rerun that fails again is left to triage_errors and the queue, a child of the nightly is rerun through its parent rather than twice, and a trial a person started is never replayed at a model's cost. What breaks if undone: widening the condition reruns a failing job every quarter hour without end, or replays a person's trial; dropping it leaves a failed wake or night failed until a worker reads Logs.

GitHub's runs on main are rerun by GitHub itself, in rerun-failed-on-main.yml: when a run of build and test, deploy eve or level branches on main finishes failed on its first attempt, its failed jobs are rerun once (rerun-failed-jobs) with the workflow's own token, unless main has moved to another commit since. A run on a commit main has moved past is left alone: deploy eve's runs queue behind one another, so its rerun would start after the newer commit's deploy and put older code back live. A rerun is attempt two, so it is never taken again and a second failure is left to the Error Manager and the queue. It starts on GitHub's event rather than the factory's clock, so it acts at once, reads no token from the vault, and costs nothing on a public repository's standard runner, where the four activities it replaced billed about twelve dollars a month polling every quarter hour. What breaks if undone: taking every failed attempt reruns a broken main without end; dropping the commit check rolls prod back to a superseded commit until the next push to main; moving it back into the factory pays every quarter hour to find nothing.

## decision-the-tray-opens-a-panel-laid-out-as-onedrives

The tray icon has no menu: a press with either button opens TrayPanel, laid out as OneDrive's panel. It is all of eve that lives on the device, so nothing in it opens another desktop window or names one. Top to bottom: eve with her build beneath, as on the web; whether she is current (PanelContent.Status), with Check for Updates beside it, which runs the service's own look and says Checking until it is done; two tabs, What's New, main's builds, and Errors with its count, every cause and its reason with Copy Error, and Sign In when a sign-in is what is missing (PanelContent.Errors); it opens on Errors when there is one, and with none there is no Errors tab; and Open, Settings and Quit, which open the web interface, its Settings page, and end the service. No gear and no Logs: a menu buried what the panel already showed, and Logs is a page of the web interface. What's New is read from GitHub's commits API when the panel opens and at most every ten minutes, since sixty unsigned calls an hour is the limit the update jobs already moved off. The panel hides when focus leaves it, and a press on the icon within moments of that is taken as closing it.

What it says is for a person at a glance. Errors lists each cause once with the jobs it stopped, in plain words without exit codes or exception names, and says what happens next, eve tries again or Press Sign In; Copy Error keeps the whole of it. Up to date says when it was checked. What's New lists pull requests merged, never the commits made along the way. The two are tabs since stacked they squeezed each other into two small scrolling boxes. The panel is as tall as fits, up to 640 pixels, ending where an entry of What's New ends, so no line is cut in half, and the same on either tab. Escape closes it.

Every button is PanelButton, which draws itself: Windows' flat button turns near white under the pointer and leaves white words on it unreadable.

What breaks if undone: the right-click menu grew an item each time eve needed something, Sign In and Copy Error among them, with nothing saying which one was needed; reading What's New on a timer would spend the API's unsigned calls that main's look once ran out of.

## decision-a-chunk-leads-back-to-what-was-said

A Bronze chunk's first job is to lead recall to the turn it came from, so it is accurate when it says what was said, by whom, that day; a joke is kept, since it was said. A wrong kind, a joke filed as a fact, is not worth more model spend, a filter or a rule of its own so long as the turn is found, and no chunk is dropped for not being serious. Chunking is judged by whether recall finds the right turns, not by whether each chunk is perfect; the owner reached this months before, trying to make every memory perfect, and chose best effort with chaos included. What breaks if undone: spend and rules chasing each chunk's kind buy nothing recall uses, and a dropped joke is a turn recall can no longer find.

## decision-each-prompt-chunk-is-recalled-for

A prompt that says several things is cut into its Prompt Chunks, and each is recalled for on its own; the field calls it query decomposition. ChunkPrompt cuts where the speaker paused, a sentence's end, trailing dots, a semicolon or a line break, and a run-on at a comma or joining word near its middle, with no model call; a fragment under 4 words joins its neighbour, and a prompt is 8 chunks at most.
- **Like with like**: a Prompt Chunk's vector is compared with each stored chunk's, a noun with the nouns a chunk says and a place with its places; a word is no longer compared with a whole chunk's vector, and counts only toward the Prompt Chunk that said it
- **Scores add up**: a memory's score is the sum of its scores against every Prompt Chunk, S = Σ Sᵢ, and the highest sums are packed, at most Most Packed under any one Prompt Chunk, 3 to start, so a memory several chunks find rises above one that a single chunk does; each is packed once, under the chunk it came closest to
- **Each chunk's own best comes first**: on the owner's real memories sums alone gave a prompt's places to memories vaguely about all of it, and a chunk whose memory only it matched got none; so each Prompt Chunk packs its own best before the sums fill the rest
- **A chunk's places are its own**: v11 shared 3 places a chunk among all of them, and on a real prompt of six chunks "I know you've been doing a lot of work" took 14 of 18 on the word work alone. Past its own best, a memory must also stand two standard deviations over the mean of that chunk's scores, never asked to pass 1; under 30 scores the spread says little and is not used
- **Every score is added**: none is dropped from the sum for being low, since the best rise on their own; the bar only leaves out a memory that is under it on every Prompt Chunk
- **A chunk that names nothing recalls nothing**: on a real prompt "Uh, anyway, it doesn't matter" brought back a memory that only shared its filler; a Prompt Chunk that says none of the prompt's nouns or places itself (RecallList.NamesSomething, ChunkPrompt.Says, not WordsOfEach's fallback) is not searched, its vector left blank, and adds 0 to every sum; when no chunk names anything, as "How are they doing?" does not, every one recalls as before. A vague noun such as matter is kept out by ExcludedWords, so it names nothing
- **Set out and answered**: the Packed Prompt gives each Prompt Chunk a line, its memories under it, and a first line asking that each be responded to; one that recalled nothing is still set out; the whole prompt still comes last (decision-the-question-comes-last). A prompt of one chunk is packed as before. Packer v13
- **One read**: every Prompt Chunk is scored in the one chunk pile query and embedded in the one call with the whole prompt, so more chunks do not mean more reads

What breaks if undone: a whole prompt's vector sits near none of the things it says, and its words' weights are shared among all its subjects, so a long prompt recalled nothing while each of its sentences alone found its memory.

The pile's nouns and places are read from every author's TranscriptEntities rows, not UserSummary's alone: no turn has a summary since decision-recall-reads-chunks-alone, so a chunk of a newer turn would match no noun at all.

## platform-a-query-that-runs-out-of-memory-answers-with-no-rows

Data Explorer answers 200 as soon as a query starts, so one that runs past a memory or time limit still reads as a success, with whatever rows it had, often none, and says so only in its last frame, HasErrors with OneApiErrors. enrich_prompt read that as nothing found: when the chunk pile was widened to every author's words in 1.2026.1222.1024 every prompt recalled nothing and no error was shown. KustoTable.Unfinished reads that frame; Enrich and transcribe fail the read with the cluster's words, and every other v2 read in the function app, get_citation, read_logs, the queue's, the journal's and the evaluation tools', the Rates read among them, goes through KustoReply.Finished, which does the same. The cause was carrying 3,072-number vectors through joins and an arg_max; the pile now scores each distinct word once, drops its vector, and only then joins it to chunks. What breaks if undone: a failed read looks like an empty memory, and nobody goes looking.

## decision-recall-reads-chunks-alone

Recall is about chunks alone. embed_turn makes no prose summary and no summary vector, which saves two embedding calls a turn, and each side's chunks are sent as before. enrich_prompt searches no transcript: no query_transcript pile and no whole prompt against each turn's vectors, two Data Explorer reads off every prompt that fed nothing packed once a whole transcript stopped being packed (decision-recall-packs-chunks-not-transcripts). Recall's bar, cap and turns before are read from the settings rather than from RankTurns' rows. The person's turns are still read, by id and never searched, so an unrefined Bronze chunk carries its two turns before (decision-an-unrefined-chunk-carries-its-turns-before). query_transcript and RecallQueries.Pile are deleted on the owner's word, and so are Transcripts' PromptSummary, PromptSummaryEmbedding, ResponseSummary and ResponseSummaryEmbedding with the old summaries they held, dropped by the Transcripts deploy row (decision-schema-changes-may-only-append). What breaks if undone: a summary column and two transcript reads spend calls and time on every turn and prompt for a lane nothing packs.

---

## incident-two-instances-shared-one-deployment-name

Prod's deploy and a test instance's deploy can run at the same time, in different GitHub queues, and both write under the parents they share (the gateway, the Event Hub namespace and the Data Explorer cluster) through ARM deployments in prod's resource group. Three of those deployments had one name for both instances (`eveapim-mcp-server`, `eveapim-web-interface-page`, `evedec-eventhubrecords`), so a run could submit or poll a record the other instance had just replaced. On 2026-12-22 the test copy began failing every deploy, and the shared names were taken for the cause; they were renamed, and the failures went on under the new names with no deploy of main running, so they were a hazard but not that day's cause (see platform-data-explorer-refuses-to-rewrite-a-matching-data-connection). The lesson: a cause is proven by the run after the fix passing, not by the timing of the runs before it.
- **The rule**: every deployment into the shared parents' group carries its instance's prefix, `ArmTemplateDeployment.SharedGroupDeploymentName`, applied in `DeployUnderParentsAsync` so no step can forget it
- **What breaks if undone**: two instances deploying at once can read each other's deployment record as their own

## platform-data-explorer-refuses-to-rewrite-a-matching-data-connection

GitHub's deploy runs every row's RunAsync, so a row that always PUTs its template writes it again on every push. Data Explorer accepts that for prod's `eventhubrecords` connection, but from 2026-12-22 refused it for the test database's in the same cluster, InvalidDataConnectionName, "Data Connection eventhubrecords already exists in database evetestdedb", though the connection matched the template; why one database and not the other is not known. The Event Hub connection row now reads the connection first and writes nothing when it matches, and a failed ARM deployment lists its failed operations, nested deployments followed, since ARM's own error says only to go and list them.
- **What breaks if undone**: every test deploy fails on a connection that is already right, and every pull request shows its test deploy red
- **What the read found**: from build 1.2026.1222.1316 the row logs it, and in run 51147015364 (19:22Z) the test database's GET answered 404 while the PUT was still refused as "already exists in evetestdedb": the name is held where ARM does not show it, whether prod's connection of that name in the same cluster or one left behind. From build 1.2026.1222.1328 an instance sharing another's cluster names its connection `<prefix>-eventhubrecords`; prod keeps `eventhubrecords`

## platform-api-management-refuses-two-apis-of-one-display-name

API Management refuses a new API whose display name another API in the same service already has, ValidationError "API with specified name 'eve' already exists", even when the two APIs' names and paths differ. The test copy shares prod's gateway, eveapim, so every one of its six APIs (evetest-mcp, evetest-oauth, evetest-oauth-authorization-server, evetest-oauth-protected-resource, evetest-web-interface, evetest-functions) was refused while their display names were the same literals as prod's; ARM reported only a nested DeploymentFailed until the failed operations were listed (run 51144795631). Each API's display name is now a parameter, which the MCP server template sets to the instance's prefix followed by prod's name when the instance shares a gateway, as it already does for paths.
- **What breaks if undone**: the test copy's MCP server, sign-in and web page are never created, and its sign-in discovery and web page answer 404

## platform-api-management-refuses-two-mcp-tools-of-one-name

In one API Management service an MCP tool's name is unique across every MCP server, not within its own: the test copy's evetest-mcp, in prod's gateway eveapim, was refused its send_event, "Violation of UNIQUE KEY constraint 'IX_McpTool__Id' ... The duplicate key value is (send_event)" (run 51147015364, 19:23Z). So an instance sharing a gateway cannot offer tools of the same names as the instance it shares with; either it has a gateway of its own or its tools take other names. The owner chose the second, the free one, over a gateway of its own at about $48 a month: an instance that shares another's gateway leads each tool's name with its prefix and an underscore, `evetest_send_event`, and its web page calls them so (`DeployApiManagementMcpServer.ToolNamePrefix`); the display name, the operation and the function keep the plain name, and prod's names never change. The standard that a tool and its function are one name holds everywhere but in a test copy on a shared gateway.
- **What breaks if undone**: the test copy's Deploy All fails on API Management MCP Server, IX_McpTool__Id on send_event, and its web page calls tools its MCP server does not offer

## decision-memory-is-kept-ten-years

The database keeps every row for 3650 days, softDeletePeriod in azure-data-explorer-database.bicep, and no memory table sets a shorter retention of its own. It was 365 days until build 1.2026.1222.1610, unseen because the schema's comment said nothing expired and no row was yet a year old.
- **What it costs**: storage alone, which is cheap; what is paid for is the cluster running, whatever it holds. Rows past the hot cache's 31 days are cold and still answer a query
- **What breaks if undone**: Data Explorer deletes memory by age with no error and no log row, the oldest first, and only the backup's export still holds it

## platform-a-dispatched-check-does-not-satisfy-a-required-check

A build-and-test started by workflow_dispatch writes a check named build-and-test on the branch's head commit, from GitHub Actions, and it passes, yet main's ruleset still holds the pull request as "Required status check build-and-test is expected" and auto-merge never fires: #481 at 22:05Z and #530 at 22:31Z on 2026-12-22, each blocked with a green check on its head. The check suite a dispatch makes carries no pull request, unlike one a push makes. So a run level branches starts ends by posting its own verdict, success or failure, as the commit status build-and-test with the workflow's token, which GitHub Actions owns as it owns the check.

Undone, every branch level branches touches stays unmergeable until a person or a run pushes to it with a token whose push starts a build, and auto-merge waits on that push however green the branch is.

## decision-a-scheduled-run-logs-and-never-writes-memory

A scheduled run's report reaches eve through send_event like any turn, but a prompt that opens "(scheduled task" (ScheduledRun.Is, at the start only, since the person has quoted the prefix mid-sentence) becomes one Logs row of type scheduled, its job as Activity and its report as Message, and no transcript, chunk, vector or cost; enrich_prompt given such a prompt keeps no cache row and no Packed Prompt. The rule sits at the one door so no run has to remember it: a worker's thoughts are not the person's memory.
- **What breaks if undone**: every run's report is transcribed, cut into Bronze, embedded and recalled as if the person had said it, and each reader has to leave it out by prefix again
- **The reports from before the rule**: purge_data with kind scheduled first copies each old report to the Logs row send_event would write now, keyed by its TranscriptId so a second run copies nothing twice, straight to Logs since the delete that follows must find every one kept; only if that succeeded does it delete the reports' turns and what stands on them alone. A Silver or Gold row also made from the person's words stays for distilling again, and Logs and Costs keep the turns' rows, since what ran and what it cost happened whatever is remembered
- **No reader leaves reports out by prefix**: once the old reports were purged, recall, Re-Chunk, the graph, the queue manager, the chunking comparison and Activity stopped filtering on "(scheduled task"; a report found in Transcripts again is a defect at the door, not one for each reader

## incident-an-info-row-of-a-type-not-narrated-never-reaches-logs

An INFO row is written only when its Type is in LogLevels.NarratedTypes, and the Logs reads admit INFO only for those Types; a row of any other Type is dropped at the sink, or hidden on every read, and the sender is told it was sent. So the service's start row and its "Desktop updated" row, both INFO of Type service, never reached Logs from 1.2026.1222.1124 on, and a scheduled run's report, INFO of Type scheduled, was written yet read by nothing, while the evidence each item waited on looked like silence from the device or the runs.
- **The lesson**: a new Type that writes INFO joins NarratedTypes in the same pull request, and a row that should prove something happened is first read back once from Logs, not taken as sent

## decision-the-function-app-reads-data-explorer-through-one-client

In the function app every Data Explorer request goes through `NonRetryingKustoClient`, on the one injected HttpClient; the stores linked from the desktop (AnalyzeStore, TranscriptStore, DataExplorerCostStore) take a `KustoQuery` and are given `DataExplorerCalls.StoreQuery`, not a client of their own. On the desktop the same stores build `KustoRequest.Query`, one shared client for every store.
- **What a read retries is KustoRetry's rule, in both processes**: StoreQuery sends a read again on a transient status through `KustoRetry.SendAsync` over a KustoReply, the same loop and policy the desktop's stores use over an HttpResponseMessage; there is no second list of transient statuses
- **A write is never handed to StoreQuery**: a command whose answer was lost may have landed, so writes keep their single send, or KustoThrottle's 429-only send (platform-kusto-throttles-a-command-before-it-runs)
- **What breaks if undone**: a store that makes its own HttpClient in the function app is a second socket pool and a second retry rule beside the first, and a read that retries by a rule nobody reading the function app's code can see

## platform-a-pull-request-in-conflict-starts-no-pull-request-workflow

GitHub starts no workflow on a pull_request event while the pull request has a merge conflict, since it cannot make the test merge commit the run would check out; arming auto-merge on a held pull request in conflict with main fires auto_merge_enabled and nothing runs, as #538 showed at 10:33Z on 2026-12-23. So level branches also runs on a schedule each quarter hour, on the path that levels every pull request set to merge itself, and an armed one in conflict is leveled within fifteen minutes with nobody touching it. Remove the schedule and such a pull request sits in conflict until the next push to main or a worker levels it by hand.

## decision-branches-take-turns-on-the-test-instance

Every dated branch deploys the one test instance, evetest, so two deploys at once would collide on its ARM deployments. They are kept apart by order, not by a shared concurrency group: GitHub keeps one pending run a group and cancels the rest, so with four workers pushing, a branch's test deploy was often cancelled, never rerun, and left its pull request with no verdict, which a required check cannot allow. So each branch has a concurrency group of its own, which still lets a newer push to the same branch replace its own pending run, and deploy-evetest's first step after checkout, tools/wait-for-test-instance.sh, waits until no unfinished deploy eve run on another branch was created before it, a tie going to the lower run id, then deploys. Waiting costs nothing, since the repository is public and its Linux runners are free.
- **A lost run is not waited on**: a run created more than three hours before this one and still unfinished is one GitHub lost, as three from December 20 and 21 still show queued with no job, so it is left out
- **A wait has a limit**: after 100 minutes behind others the step fails, naming the branches ahead, rather than deploying over them
- **Prod is apart**: runs on main are never counted, and prod keeps its one group, deploy-eve
- **What breaks if undone**: one shared group cancels all but the newest pending test deploy, so deploy-evetest cannot become a required check; no wait at all puts two branches' rows on evetest at once
