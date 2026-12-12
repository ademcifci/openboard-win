# Cloudflare feasibility check

Checked against Cloudflare's published limits on 2026-12-12. This is a design assessment, not a deployed or certified
Cloudflare build.

- [Workers Free limits](https://developers.cloudflare.com/workers/platform/limits/) list 100,000 requests per day,
  10 ms CPU time per request and 128 MB memory. Request-body size depends on the Cloudflare domain plan.
- [D1 limits](https://developers.cloudflare.com/d1/platform/limits/) list 500 MB per free database, 5 GB total per free
  account, 50 queries per Worker invocation, and a 2,000,000-byte maximum string, BLOB or row. [D1 pricing](https://developers.cloudflare.com/d1/platform/pricing/)
  lists 5 million rows read and 100,000 rows written per day on the free tier; [daily limits are enforced](https://developers.cloudflare.com/changelog/post/2026-09-01-d1-free-tier-limit-enforcement/).
- A measured native first sync of the 5,000-task test store forwarded approximately 50 MB of JSON, including an
  initial echo. A later local PHP-adapter first sync of a similar fixture completed in 183 requests, with 331.4 MB
  sent and 71.1 MB received over 168 seconds (Windows, local debug server). The HTTP implementation pages and keeps
  each request under 8 MiB, but these measurements do not measure D1
  row counts, Worker CPU, peak Worker memory, database size or a Cloudflare first-sync duration. One idle client
  polling once per minute uses 1,440 requests per day before retries and edits; this arithmetic alone does not prove
  that the workload fits the other limits.
- The current core uses synchronous `rusqlite` connections, transactions, triggers and SQLite extensions. D1's async
  API is not a drop-in replacement, and its 2 MB row/string limit is below the HTTP protocol's 8 MiB request cap.
  A Cloudflare implementation needs an explicit storage/transaction design, a policy for oversized changes, and
  measurements for CPU, memory, query counts, stored size, concurrent writes and recovery of the 5,000-task fixture.

Do not claim free-tier support or deploy a Worker until those measurements pass on an actual account. Limits and
pricing can change; re-check the linked official pages before implementing or releasing the integration.
