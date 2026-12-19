# Dosh

Envelope budgeting for Australian households, run on your own computer or server. Every dollar you have gets a job, and your budget is built around how you are paid: weekly, fortnightly or monthly.

![The budget page: categories with what each needs, what is allocated and what is left, and the next pay](docs/images/budget.jpg)

- **Envelopes.** Put your money into categories such as rent, groceries and a holiday, and spend from those. You always know what is left for each.
- **Built around your pay.** See what falls due before your next pay, and cover it in one press.
- **Bills by a date.** Save a little each month towards the quarterly and yearly ones, so the money is there when they land.
- **Your bank's transactions.** Type them in, import a file from your bank, or connect your bank through openfeed.
- **Reports and a loan simulator.** Net worth, spending over time, and what extra repayments would do to a loan.
- **Private.** Your budget stays on your own computer or server.

Amounts are in Australian dollars.

**On this page:** [Install on Windows](#install-on-windows) · [Install with Docker](#install-with-docker) · [Set up your first budget](#set-up-your-first-budget) · [Week to week](#week-to-week) · [Bring in bank transactions](#bring-in-bank-transactions) · [Backups](#backups) · [Updates](#updates) · [Help](#help)

## Install on Windows

For one computer. Nothing else to set up.

1. Go to [Releases](https://github.com/pitslug/Dosh/releases) and download `Dosh-<version>-Setup.exe` from the newest one. Ignore the other files.
2. Run it. If Windows says it protected your PC, choose **More info**, then **Run anyway**: Dosh is not signed with a certificate yet.
3. Dosh opens in your browser. Enter your name, a username and a password of at least 10 characters, and press **Create account and sign in**.
4. Dosh asks whether to keep a daily copy of your budget in `Documents\Dosh Backups`. Press **Use this folder**.

Dosh now starts whenever you sign in to Windows, with an icon near the clock. Double-click the icon to open your budget. If you can't see it, press the small arrow beside the clock.

To remove Dosh, uninstall it in Windows Settings, under Apps. Your budget stays on the computer in case you come back. To remove that too, paste `%LOCALAPPDATA%` into File Explorer's address bar and delete the `DoshData` folder.

## Install with Docker

For a server at home, so everyone in the house can use it from their own device. You need Docker with Compose, on a 64-bit Intel or AMD machine.

1. Make a folder and download the compose file into it:

   ```sh
   mkdir dosh && cd dosh
   curl -fsSLO https://raw.githubusercontent.com/pitslug/Dosh/main/deploy/compose.yml
   ```

2. Make a password for the database. You won't need to type it again:

   ```sh
   echo "DOSH_DB_PASSWORD=$(openssl rand -hex 32)" > .env
   ```

3. Start it:

   ```sh
   docker compose up -d
   ```

4. Open `http://<your server's address>:8080` and create your account straight away. The first person to create an account becomes the administrator.

To use another port or time zone, add `DOSH_PORT=9000` or `TZ=Australia/Perth` to the `.env` file and run step 3 again.

To add someone else, go to **Settings**, **Users**, **+ Add a user**, choose the invite link, and tick the budgets they can use.

This set-up is for your home network only. Before you open Dosh to the internet, put it behind a reverse proxy with HTTPS: [docs/DEPLOY.md](docs/DEPLOY.md) covers that, with single sign-on and every setting.

## Set up your first budget

The budget page has a **Getting started** card with these same six steps, and it ticks each one off as you go. If you skip it, you can open it again from the menu under your budget's name.

**1. Add your accounts.** Press **Add an account**. Choose the kind of account and enter today's balance from your bank. That balance already includes everything you have spent so far, so you don't need to enter old transactions. Start with the account you spend from. For your credit cards and any other accounts, press **+ Add account** on the left. A credit card also gets a category of its own, which fills up as you spend on the card from your other categories, so the money is there to pay for it. It doesn't cover what you already owe: put money in that category yourself to pay that off.

**2. Set up your pay.** Press **Set up pay**, then **Add a pay**. Enter roughly what lands in your account, the date of your next pay as the start date, and how often it comes. For fortnightly pay, choose **Every week or few weeks** and set **Weeks apart** to 2.

**3. Make your envelopes.** Press **Use a suggested list** for 13 common categories, or **Add my own**. You can rename, add or delete them at any time.

**4. Say what each one needs.** Click a category, then **Set Needs** in the panel on the right. For example:

| Category | Needed | Amount |
| --- | --- | --- |
| Groceries | Each week | $200 |
| Rent | By a date, repeating every month | $2,000 |
| Council rates | By a date, repeating every 3 months | $450 |
| Eating out | Each month | $150 |

For **By a date**, set **Next due** to the next date it has to be paid.

**5. Give every dollar a job.** **Unallocated**, at the top left, is the money you have that isn't in a category yet. Press **Fund it** to fill the categories that are short. If there isn't enough for all of them, choose **From Unallocated** and press **Fund**, which fills the most important first. Or type an amount in a category's **Allocated** column. Keep going until Unallocated is $0. Only share out money you have now, not your next pay.

**6. Spend from the envelopes.** Open an account, press **Add transaction**, and enter what you spent and its category, then press **Save**. The category's **Available** figure goes down to match.

**Coming from YNAB?** Open the menu under your budget's name, choose **Budget settings**, then **Import from YNAB**. It asks for a personal access token, which you make in YNAB's account settings. It brings in your accounts, categories, transactions and allocations. Then do step 2, because your pay doesn't come across, and check what each category needs in step 4.

## Week to week

- **When you spend:** add the transaction, or let your bank's transactions come in and give each one a category.
- **When you are paid:** add the pay with the category **Unallocated**, then press **Fund until next pay** on the budget page.
- **When a category goes below zero:** click its **Available** figure, choose another category to take the money from, and press **Cover**. That is how envelope budgeting is meant to work.
- **Now and then:** open an account and press **Reconcile** to check its balance against your bank's.

## Bring in bank transactions

You can do all of it by hand. If you'd rather not type, there are two ways.

### Import a file

1. Download your transactions from your bank's website as a CSV or OFX file, **starting from the day after you added the account**. The balance you entered already includes everything up to then, so older transactions would be counted twice.
2. In Dosh, open the same account and press **Import**.
3. Choose the file and check the preview. For a CSV, Dosh asks what each column is the first time and remembers it.

Transactions you have already imported are left out, so it doesn't matter if two files overlap.

To bring in older history as well, add the account with an earlier **As at** date and the balance at the end of that day, then download from the day after it.

### Connect your bank

Dosh can collect transactions every few hours through [openfeed](https://openfeed.au), an accredited Consumer Data Right recipient. Dosh never sees your bank sign-in. Setting it up takes some patience: you register your own copy of Dosh in openfeed's developer portal, and openfeed may charge for it. On a server, it also needs Dosh to have an HTTPS address. Follow [Bank feed in docs/DEPLOY.md](docs/DEPLOY.md#bank-feed-openfeed).

### Check what came in

New transactions are bold until you approve them. Check the category, then click the circle at the end of the row. From then on, Dosh suggests that category for the same payee.

## Backups

**On Windows**, Dosh copies your budget once a day to the folder you chose and keeps the newest 14. To change the folder, right-click the icon near the clock and choose **More**, then **Backup folder…**. Choose a folder that is itself backed up, such as one in OneDrive, or you could lose both if the computer fails. [How to restore a backup](docs/DEPLOY.md#the-windows-app).

**With Docker**, run this in the `dosh` folder, on a schedule if you can, and keep the files somewhere else:

```sh
docker compose exec -T db pg_dump -U dosh dosh > dosh-backup-$(date +%F).sql
```

To go back to a backup, first check that the file isn't empty, because this replaces the budget you have now. Put your file's name in the fourth line:

```sh
docker compose stop dosh
docker compose exec -T db dropdb -U dosh dosh
docker compose exec -T db createdb -U dosh dosh
docker compose exec -T db psql -q -U dosh dosh < dosh-backup-2026-12-31.sql
docker compose start dosh
```

The backup holds your budget and sign-ins. On a new server, everyone signs in again, and single sign-on and the bank feed need setting up again.

## Updates

When there is a new version, Dosh says so at the bottom of the side panel on the left.

**On Windows**, press **Install** there, signed in as an administrator (the first person to create an account is one). Dosh closes, updates and opens your budget again.

**With Docker**, run this in the `dosh` folder:

```sh
docker compose pull
docker compose up -d
```

## Help

- **Forgot your password on Windows?** Right-click the icon near the clock and choose **More**, then **Reset password…**. On a server, see [If you are locked out](docs/DEPLOY.md#if-you-are-locked-out).
- **Something wrong, or an idea?** [Open an issue](https://github.com/pitslug/Dosh/issues). Issues are public, so leave out names, account numbers and real amounts.

## Privacy

Your data stays in your own copy of Dosh. Once a day Dosh asks GitHub whether there is a new version, and sends nothing about you or your budget. If you connect a bank, the [privacy notice](https://pitslug.github.io/Dosh/privacy) covers it.

## Licence

GNU Affero General Public License v3.0: see [`LICENSE`](LICENSE).
