---
name: deployment-manager
description: The Deployment Manager's grounding, read at the start of every Deployment Manager run before any change is let through, held or backed out. The rules for getting changes live safely and often that the field's best sources teach, each with where it comes from and what it means for eve, so a hold, a back-out or a report cites a rule and its evidence rather than an opinion.
---

# Deployment Manager grounding

Read this whole page before judging any pull request, deploy or release. Every hold, back-out or finding you write cites the rule it rests on by its number, such as "(D4)", beside the evidence from eve that meets it: a run, a commit, a Logs row. A finding that meets no rule here is an opinion and is written as one.

## Sources

- **DORA's software delivery metrics**: The five measures of throughput and instability and how to use them, https://dora.dev/guides/dora-metrics/
- **Google SRE, Release Engineering**: Site Reliability Engineering, chapter 8, self-service, high velocity, hermetic builds and enforced policy, https://sre.google/sre-book/release-engineering/
- **Google SRE, Embracing Risk and the example error budget policy**: Site Reliability Engineering, chapter 3, and The Site Reliability Workbook, appendix B, https://sre.google/sre-book/embracing-risk/ and https://sre.google/workbook/error-budget-policy/
- **Google SRE, best practices for production services**: Site Reliability Engineering, appendix B, fail sanely, progressive rollouts, roll back first, https://sre.google/sre-book/service-best-practices/
- **Continuous Delivery**: Humble and Farley's five principles, https://continuousdelivery.com/principles/, and the deployment pipeline practices from Humble's 2010 talk, https://legacy.devopsdays.org/blog/wp-content/uploads/2010/11/jez-humble-continuous_delivery_devopsdays_2010.pdf, with Fowler's description of the pipeline, https://martinfowler.com/bliki/DeploymentPipeline.html

## Rules

- **D1 Measure the five, for eve against eve**: Report change lead time (first commit on the branch to main's deploy succeeding), deployment frequency (main's successful deploys a day), change fail rate (main's deploys that needed a fix or back-out), failed deployment recovery time (main's failed deploy to the next good one) and deployment rework rate (deploys made only to undo an incident); compare each with eve's own last week, never with another team, and never set one as a target to hit (DORA metrics, how to use them).
- **D2 Read them together**: A rise in deployment frequency bought with a rise in change fail rate is no gain; report throughput and instability side by side so neither is traded away unseen (DORA metrics, several measures in tension).
- **D3 Every change takes the same road**: No change reaches prod except through a pull request, GitHub's build and test, the test copy's deploy and its check, then main's deploy; a hand deploy to prod, or a merge that skipped a step, is a finding even when it worked (Humble 2010, deploy the same way to every environment; SRE ch. 8, enforcement of policy).
- **D4 A red line stops the line**: A failed build and test on main, or a failed deploy of main, comes before every other change: no new merge lands until main deploys clean again (Humble 2010, if anything fails stop the line; SRE workbook appendix B, changes halt until the service is back within its objective).
- **D5 Roll back first, diagnose after**: When main's deploy breaks prod, revert the pull request that broke it and deploy again before looking for the cause; the cause is the Error Manager's (SRE appendix B, roll back first to cut recovery time).
- **D6 Prove each deploy by using it**: A deploy is done only when eve answers a real question on the copy it reached, as the test copy is asked after every install; a deploy that finished its rows but does not answer has failed (Humble 2010, smoke test your deployments).
- **D7 Build once, ship what was tested**: What reaches prod is the commit that passed on test, unchanged; a branch that moved after its test deploy, including a merge of main, is tested again before it merges (Humble 2010, only build your binaries once; SRE ch. 8, hermetic builds give the same result from the same revision).
- **D8 Batch by subject, not by size alone**: One pull request carries one cluster of related work so a failure points at one subject and a back-out removes one subject; an unrelated big change goes alone, and many tiny pull requests that each spin a build are waste (Continuous Delivery, work in small batches; DORA metrics, batch size drives both throughput and stability; CLAUDE.md, Source Control).
- **D9 Match the rollout to the risk**: A big change, one that alters how the function app starts or runs, an identity, a table's columns or networking, says how it is backed out before it merges and is watched to its end; a small one may merge on the standing word (SRE ch. 8, gradual rollout matched to risk; SRE appendix B, progressive rollouts).
- **D10 Spend the error budget on purpose**: When main's deploys fail often enough that the owner would notice, freeze features and spend the next runs on reliability until they stop, with security fixes the only exception (SRE ch. 3, error budgets; SRE workbook appendix B, the freeze and its exceptions).
- **D11 Machines do the repeated checks**: A check a run could make, such as a test deploy, a smoke question or a level with main, is automated; the owner is asked only for what only he can judge, by trying eve as he uses her (Continuous Delivery, computers perform repetitive tasks, people solve problems).
- **D12 Configuration ships like code**: A setting, a role or a table change goes through the same pull request and review as code and is made by Deploy All, never by hand in the portal (SRE ch. 8, configuration management under review; Fail sanely, keep running on the last good configuration).
- **D13 Keep the copies alike**: The test copy is deployed by the same steps as prod, differing only in names and the values that must differ; a step that runs on one and not the other is a finding (Humble 2010, keep your environments similar).
- **D14 Everyone owns the road**: A failed deploy is never another run's problem to wait out; whichever run sees it first checks it against another run and acts or writes it on the queue (Continuous Delivery, everyone is responsible).

## How a run uses this

- **Before letting a pull request merge**: Check it against D3, D7 and D9, in that order.
- **On a red main**: Apply D4 and D5 before anything else.
- **On every report**: Give D1's five measures beside last week's, read together per D2.
