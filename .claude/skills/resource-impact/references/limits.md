### Limits, consequences and alert points

Checked on Microsoft Learn on 2026-12-05. Limits change: check the linked page again before relying on
a number.

| Resource | Limit | At the limit |
| --- | --- | --- |
| [Azure SQL Database free tier](https://learn.microsoft.com/azure/azure-sql/database/free-tier) | Per database a month: 100 000 vCore-seconds, 32 GB data, 32 GB backup; up to 10 free databases per subscription; auto-pause after 15 minutes idle, fixed | "Auto-pause until next month": inaccessible until the 1st. "Continue for additional charges": billed at serverless rates |
| Azure SQL serverless, online | Billed for at least the minimum vCores for every second it is online, whatever the CPU | Resuming from pause delays the first connection |
| [App Service Free (F1)](https://learn.microsoft.com/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-app-service-limits) | 60 CPU minutes a day, 3 per 5 minutes; 165 MB outbound a day; 1 GB storage; 5 WebSockets per instance | The app is stopped and answers 403 until the quota resets. Each Blazor Interactive Server tab holds a WebSocket |
| [Azure Pipelines free tier](https://learn.microsoft.com/azure/devops/pipelines/licensing/concurrent-jobs) | Private project: one Microsoft-hosted job, 60 minutes each, 1 800 minutes a month | Jobs do not run until the monthly reset or a paid parallel job |
| Log Analytics / Application Insights daily cap | Set per workspace | Collection stops until the reset hour; data in between is lost |
| Claude API | Paid per token; rate limits per organization | A bill; runs refused mid-stage at the rate limit |

**Alert points.** A monthly free compute allowance: at 50% and at 20% remaining (50 000 and 20 000
vCore-seconds for a free database); a 10% alert is under half a day at a runaway rate. Watch the
database's "Free amount remaining" metric. A log cap: at 80% and 100%. On a paid tier the same points
become alerts on a [cost budget](https://learn.microsoft.com/azure/cost-management-billing/costs/tutorial-acm-create-budgets).

**Irreversible.** A free database switched to "continue using for additional charges" cannot go back
to auto-pause. That switch is Sebs's call.

Cost budgets are evaluated on data that can be a day or more old, and free usage counts as zero.
