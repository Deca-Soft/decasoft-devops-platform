---
name: resource-impact-checklist
description: >-
  Review checklist for what a DevopsApp change consumes idle, per open tab and at ten times today's
  use: Azure resources and their monthly cost against the cap in CLAUDE.local.md, database sessions, Blazor
  circuits, timers, logs, Azure and Claude calls, CI minutes.
when_to_use: >-
  Reviewing a diff that adds or changes a background job, timer or poll, a per-circuit loop, a log
  line, an Azure or Claude call, a pipeline job, a hosting plan or tier, or anything Claude created in
  Azure. Not for planning such a change or stating its cost to Sebs: use resource-impact.
---

### Resource impact: review checklist

A box that cannot be ticked is a finding; name the rule in `resource-impact` it breaks.

- [ ] Impact stated idle, per user, per tab and at 10×, with a before and after measurement.
- [ ] Anything new in Azure: free tier checked first, monthly price found before it was created, and
      the Azure rule in `CLAUDE.md` ("Implementer rules") followed for the tags, and the cap and log named
      in `CLAUDE.local.md` (no such file: nothing that costs was created).
- [ ] No new timer that calls the server or the database where an event exists; none per circuit while
      nobody looks.
- [ ] Nothing new holds a database session open or keeps a serverless database online while idle;
      background loops sleep.
- [ ] Azure and Claude calls made once on the server, cached and single-flight, never per tab.
- [ ] No Information log per iteration or per request.
- [ ] Limited resources named, with limit, consequence and alert.
- [ ] New pipeline jobs and agent loops bounded and justified.
- [ ] A recurring cost outside the Azure cap (Claude API tokens, CI minutes beyond the free tier), or
      one that would cross the cap, is stated for Sebs to approve.
