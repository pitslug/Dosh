# Dosh

Envelope budgeting for Australian households, run on your own computer or server. Every dollar you have gets a job, and your budget is built around how you are actually paid: weekly, fortnightly or monthly. Your financial data stays in your own database and goes nowhere else.

![The budget page: categories with what each needs, what is allocated and what is left, and the next pay](docs/images/budget.jpg)

## What it does

- **Envelopes.** Give each dollar a category ("envelope"): rent, groceries, petrol, a holiday. Spend from the envelope, and you always know what is left.
- **Built around your pay.** Plan from one pay to the next, see what falls due before then, and fund it in one press.
- **Needs by a date.** Bills that come quarterly or yearly are saved for a little each pay, so they are covered when they land.
- **Your bank's transactions.** Import your bank's file, or connect your bank through openfeed (an accredited Consumer Data Right recipient), so transactions arrive on their own. Dosh never sees your bank sign-in.
- **Reports and a loan simulator.** Net worth, profit and loss, spending and balances over time, and what extra repayments would do to a loan.

Amounts are in Australian dollars and the words are in Australian English. Other countries' currencies and banks will follow if there is demand.

## Two ways to run it

### On a Windows PC

1. From [Releases](https://github.com/pitslug/Dosh/releases), download `Dosh-<version>-Setup.exe` and run it. It installs for your Windows account only and needs no administrator rights.
2. Windows SmartScreen may warn that it does not recognise the program until it is signed: choose **More info**, then **Run anyway**.
3. Dosh opens in your browser. It starts each time you sign in to Windows and lives in the notification area by the clock.

Updates arrive on their own: when one is ready, the side panel says so and **Install** puts it in. Your budget is kept in `%LOCALAPPDATA%\DoshData`, and Dosh offers to keep a daily copy in `Documents\Dosh Backups`.

### On a server, with Docker

The image is `ghcr.io/pitslug/dosh`, and it needs Postgres. An example compose file behind a reverse proxy is in [`deploy/compose.traefik.yml`](deploy/compose.traefik.yml). Every setting, single sign-on, snapshots before an update and the bank feed are in [`docs/DEPLOY.md`](docs/DEPLOY.md).

## Your first budget

New to envelope budgeting? Dosh walks you through it on the budget page, six steps:

1. **Add your accounts**, with today's balances. That is the money you have to give jobs to.
2. **Set up your pay**: when you are paid and roughly how much.
3. **Make your envelopes**: start with the suggested list, or your own.
4. **Say what each one needs**: groceries might need $200 a week, and rent $2,000 by the 1st. Dosh then shows what is still short.
5. **Give every dollar a job**: move money from Unallocated into your categories until Unallocated is $0.
6. **Spend from the envelopes**: add spending as it happens, or let the bank feed bring it in.

When an envelope runs low, you choose which other envelope to take from. That is the whole method.

Coming from YNAB? Budget settings, **Import**, brings your accounts, categories and history across.

## Privacy

Dosh keeps your data in your own copy and sends it nowhere. The [privacy notice](https://pitslug.github.io/Dosh/privacy) covers any copy that connects a bank through openfeed.

## Licence

GNU Affero General Public License v3.0: see [`LICENSE`](LICENSE).
