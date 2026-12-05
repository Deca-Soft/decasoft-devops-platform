---
name: resource-impact
description: >-
  What a DevopsApp change consumes before it is planned, built or created: Azure money against the
  monthly cap named in CLAUDE.local.md, free tiers first, the price checked before anything is created, Azure SQL
  compute, App Service quotas, Blazor circuits, log volume, Azure and Claude API calls, Azure Pipelines
  minutes, idle, per user, per open tab and at ten times today's use, and how the decision is stated to
  Sebs.
when_to_use: >-
  Before Claude creates or changes anything in Azure, and before code adds or changes a background job,
  timer or poll, a per-circuit loop, a log line, an Azure or Claude call, a CI job, or a hosting plan or
  tier. Not for walking a finished diff line by line in review: use resource-impact-checklist.
---

Every change answers one question before it is planned, built or created: **what does it consume?**
Money, database compute, App Service quota, circuits, log volume, external calls, CI minutes, Claude
tokens: idle, per user, per open tab, and at ten times today's use. The analysis is the same on a free
tier and a paid one; only the consequence differs. On a paid tier waste is a bill; on a free or capped
one it is an outage.

The Azure rule itself (what Claude may do, the tags, who is told) is in `CLAUDE.md` ("Implementer
rules"); the cap and the actions log are named in `CLAUDE.local.md`. Without that file, create nothing
that costs. This skill is how to stay inside the rule.

### Before creating anything in Azure

1. **Free tier first.** Look for the free tier or offer of the service and its limits
   (`references/limits.md`). A free tier usually has to be asked for explicitly: an Azure SQL database
   created without the free-limit option is a billable serverless database.
2. **Price it before creating it.** Monthly cost from the
   [Azure pricing calculator](https://azure.microsoft.com/pricing/calculator/) or the
   [Azure Retail Prices API](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices)
   (unauthenticated, USD retail), for the region and SKU actually used, running all month.
3. **Add it to what Claude already runs.** The cap named in `CLAUDE.local.md` is for
   everything Claude created, in total, not per resource. Sum the open rows of the actions log named
   there with the new resource; if the total would cross the cap, stop and ask
   Sebs.
4. **Create, tag and log it** as that rule says, and put in the log row the monthly price you found
   and where it came from.
5. **Delete what is no longer needed**, and log that too. A resource that only costs while it runs
   (a stopped app, a paused database) is still counted at what it costs while running.

### Rules for code, and the failure each prevents

1. **State the impact and the decision** in the plan and the PR: numbers and the trade-off accepted.
   A recurring cost outside the Azure cap (Claude API tokens, CI minutes beyond the free tier), or one
   that would take the total across the cap, is stated for Sebs to approve; Azure costs inside the cap
   follow the Azure rule in `CLAUDE.md`. *Prevents* a cost nobody chose.
2. **Idle holds nothing awake.** A serverless or free-tier Azure SQL database pauses only after its
   whole delay with no session and no CPU; an open connection, a health probe or a poll keeps it
   online. *Prevents* spending the month's free compute in days.
3. **No timer where an event exists,** and none per circuit while nobody looks. In Blazor Interactive
   Server every open tab is a circuit on the server, so a per-component timer costs tabs × frequency
   in server CPU and database calls. *Prevents* load that grows with tabs, not with work.
4. **Azure and Claude calls are made once on the server, cached and single-flight, never per tab.**
   Azure Resource Manager throttles reads per subscription; Claude calls are paid per token.
   *Prevents* spending a rate limit or a budget once per viewer.
5. **Logs are a budget.** Nothing per iteration or per request at Information (`dotnet` skill,
   logging). *Prevents* a daily ingestion cap stopping collection and losing the logs of the failure
   itself.
6. **Every limited resource has a named limit, a known consequence and an alert before it.** A cost
   budget cannot see free usage and runs behind by a day or more. *Prevents* finding out from the
   outage.
7. **CI minutes and Claude tokens are consumption.** Make each pipeline job earn its minutes; bound
   agent loops and keep prompts cache-friendly. *Prevents* CI blocked until the monthly reset, or a
   bill.
8. **Measure before and after**: requests and database batches from one idle tab over ten minutes, log
   lines a day, tokens a run. *Prevents* "should be fine" merges.

### Examples (from an earlier platform on the same stack)

- A serverless database on a free monthly allowance never paused under 1–15 s polling, spent the month
  in about four days, and paused with the application on it. Rules 2, 3, 6.
- About 427 000 log lines a day, mostly polling, hit a 0.15 GB daily cap; the failure's own logs were
  dropped. Rule 5.
- CI minutes ran out, and automated review was blocked until the reset. Rule 7.
- A status page made one outbound API call per open tab per tick. Rule 4.

### References

- `references/limits.md`: a free tier, quota, daily cap, rate limit or alert point is involved.

### When not to use this skill

Reviewing a finished diff for the same questions is `resource-impact-checklist`. Whether a call is
safe to retry is `CLAUDE.md` invariant 13, not cost.
