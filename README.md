# Dosh

## Logs

`docker logs` shows one line per entry, for example:

```
Dec 01 07:42:11.305 INF Started app=Dosh version=1a2b3c4 area=Startup
Dec 01 07:43:02.118 WRN Request refused method=POST path=/api/budgets/.../import/ynab/preview status=409 code=import-stopped ms=842 user=... trace=00-... area=Requests
```

A refused request's `trace` is the `traceId` in the error the browser received, so the two can be matched. `LOG_LEVEL` (`trace`, `debug`, `information`, `warning`, `error`; default `information`) sets how much is written, and `LOG_FORMAT=json` writes one JSON object per line instead. Logs never contain amounts, names, memos, tokens, passwords or query strings. Details are in `docs/SPEC.md` section 6.1.

## Licence

GNU Affero General Public License v3.0: see `LICENSE`.
