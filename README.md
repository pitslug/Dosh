# Dosh

Dosh is a self-hosted, envelope-style budgeting app for Australian households. Every dollar gets a job, and the budget is built around how people here are actually paid: weekly, fortnightly or monthly pays, needs that fall due on a date, and a look ahead to the next pay. It runs as one Docker image with Postgres on your own server, so your financial data stays in your own database and goes nowhere else.

It is built for Australia first. Amounts are in Australian dollars and the interface is in Australian English. Bank feeds are coming through openfeed, an accredited Consumer Data Right recipient, so transactions will arrive from Australian banks through Open Banking without Dosh ever seeing your bank sign-in; the privacy notice and keys openfeed needs are already in place (`docs/DEPLOY.md`, "Bank feed"). You can bring your history across from YNAB today. Other countries' currencies and banking systems will follow if there is demand.

## Logs

`docker logs` shows one line per entry, for example:

```
Dec 01 07:42:11.305 INF Started app=Dosh version=1a2b3c4 area=Startup
Dec 01 07:43:02.118 WRN Request refused method=POST path=/api/budgets/.../import/ynab/preview status=409 code=import-stopped ms=842 user=... trace=00-... area=Requests
```

A refused request's `trace` is the `traceId` in the error the browser received, so the two can be matched. `LOG_LEVEL` (`trace`, `debug`, `information`, `warning`, `error`; default `information`) sets how much is written, and `LOG_FORMAT=json` writes one JSON object per line instead. Logs never contain amounts, names, memos, tokens, passwords or query strings. Details are in `docs/SPEC.md` section 6.1.

## Licence

GNU Affero General Public License v3.0: see `LICENSE`.
