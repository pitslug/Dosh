# Dosh

Envelope budgeting for Australian households, run on your own computer or server. Every dollar you have gets a job, and your budget is built around how you are paid: weekly, fortnightly or monthly.

![The budget page: categories with what each needs, what is allocated and what is left, and the next pay](docs/images/budget.jpg)

There are two ways to run it. The app is the same either way.

| | [On a Windows PC](#run-it-on-windows) | [On a server, with Docker](#deploy-with-docker) |
| --- | --- | --- |
| Best for | One person, or one shared computer | Several people, each on their own device |
| You need | Windows and five minutes | A home server that runs Docker |
| Your budget is kept | In a file on that PC | In a Postgres database on your server |
| [Android app](#use-it-on-an-android-phone) | No | Yes, over HTTPS |
| [In a phone's browser](#use-it-in-a-phones-browser), iPhone included | No | Yes |

**Contents**

- [Run it on Windows](#run-it-on-windows)
- [Deploy with Docker](#deploy-with-docker)
- [Use it on an Android phone](#use-it-on-an-android-phone)
- [Use it in a phone's browser](#use-it-in-a-phones-browser)
- Using Dosh, the same for both
  - [Your first budget](#your-first-budget)
  - [The budget page](#the-budget-page)
  - [What a category needs](#what-a-category-needs)
  - [Accounts and transactions](#accounts-and-transactions)
  - [Bank transactions](#bank-transactions)
  - [Reports](#reports)
  - [Loans and the loan simulator](#loans-and-the-loan-simulator)
  - [More people and more budgets](#more-people-and-more-budgets)
- [Check a download](#check-a-download)
- [Help](#help) · [Privacy](#privacy) · [Licence](#licence)

---

# Run it on Windows

## Install

1. Go to [Releases](https://github.com/pitslug/Dosh/releases) and download `Dosh-<version>-Setup.exe` from the newest one. Ignore the other files.
2. Run it. If Windows says it protected your PC, choose **More info**, then **Run anyway**: Dosh is not signed with a certificate yet.
3. Dosh opens in your browser. Enter your name, a username and a password of at least 10 characters, and press **Create account and sign in**.
4. Dosh asks whether to keep a daily copy of your budget in `Documents\Dosh Backups`. Press **Use this folder**.

Dosh now starts whenever you sign in to Windows, with an icon near the clock. Double-click the icon to open your budget. If you can't see it, press the small arrow beside the clock.

Next: [your first budget](#your-first-budget).

## Look after it

- **Updates.** When there is a new version, Dosh says so at the bottom of the side panel on the left. Press **Install**: Dosh closes, updates and opens your budget again.
- **Backups.** Dosh copies your budget once a day to the folder you chose and keeps the newest 14. To change the folder, right-click the icon near the clock and choose **More**, then **Backup folder…**. Choose a folder that is itself backed up, such as one in OneDrive, or you could lose both if the computer fails. [How to restore a backup](docs/DEPLOY.md#the-windows-app).
- **Forgotten password.** Right-click the icon and choose **More**, then **Reset password…**.
- **Removing it.** Uninstall Dosh in Windows Settings, under Apps. Your budget stays on the computer in case you come back. To remove that too, paste `%LOCALAPPDATA%` into File Explorer's address bar and delete the `DoshData` folder.

---

# Deploy with Docker

You need Docker with Compose, on a 64-bit Intel or AMD machine. Dosh runs as two containers: the app, and a Postgres database that holds your budget.

## Install

**1. Make a folder and get the example [`docker-compose.yml`](deploy/docker-compose.yml):**

```sh
mkdir dosh && cd dosh
curl -fsSLO https://raw.githubusercontent.com/pitslug/Dosh/main/deploy/docker-compose.yml
```

<details>
<summary>What is in it</summary>

```yaml
# Dosh with its own database, for a server at home. Instructions: the README, "Deploy with Docker".
services:
  dosh:
    image: ghcr.io/pitslug/dosh:latest
    restart: unless-stopped
    security_opt:
      - no-new-privileges:true
    ports:
      - "${DOSH_PORT:-8080}:8080"
    environment:
      TZ: ${TZ:-Australia/Sydney}
      TRUSTED_PROXIES: ${DOSH_TRUSTED_PROXIES:-none}   # behind a reverse proxy, its own fixed address
      DB_HOST: db
      DB_NAME: dosh
      DB_USER: dosh
      DB_PASSWORD: ${DOSH_DB_PASSWORD:?set it in the .env file}
    volumes:
      - config:/config                                 # sign-in keys
    depends_on:
      db:
        condition: service_healthy
    logging:                                           # about 100 MB of log at most
      driver: local
      options:
        max-size: 20m
        max-file: "5"

  db:
    image: postgres:17
    restart: unless-stopped
    environment:
      POSTGRES_DB: dosh
      POSTGRES_USER: dosh
      POSTGRES_PASSWORD: ${DOSH_DB_PASSWORD:?set it in the .env file}
    volumes:
      - db:/var/lib/postgresql/data                    # your budget
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -h 127.0.0.1 -U dosh -d dosh"]
      interval: 5s
      timeout: 5s
      retries: 12
    logging:                                           # about 100 MB of log at most
      driver: local
      options:
        max-size: 20m
        max-file: "5"

volumes:
  config:
  db:
```

</details>

**2. Make a password for the database.** It goes in a file named `.env` beside the compose file, which only you can read. You won't need to type it again:

```sh
(umask 077; echo "DOSH_DB_PASSWORD=$(openssl rand -hex 32)" > .env)
```

**3. Start it:**

```sh
docker compose up -d
```

**4. Open `http://<your server's address>:8080` and create your account straight away.** The first person to create an account becomes the administrator.

Next: [your first budget](#your-first-budget).

## Settings

Add any of these to the `.env` file, then run `docker compose up -d` again.

| Setting | What it does | If you leave it out |
| --- | --- | --- |
| `DOSH_PORT` | The port you open Dosh on | `8080` |
| `TZ` | Your time zone, which decides what "today" is | `Australia/Sydney` |
| `DOSH_TRUSTED_PROXIES` | Your reverse proxy's own address, if you put one in front | `none` |

This set-up is for your home network only. It uses plain HTTP, so your password and your sign-in cross that network unencrypted. A browser also sends your Dosh sign-in to every other service at the same host name or address, whatever its port, so give Dosh a host name of its own and use HTTPS if that server runs anything else. Before you open Dosh to the internet, put it behind a reverse proxy with HTTPS. [docs/DEPLOY.md](docs/DEPLOY.md) covers that, with an example for Traefik, single sign-on and every other setting.

## Look after it

Run all of these in the `dosh` folder.

**Update** to the newest version:

```sh
docker compose pull
docker compose up -d
```

**Back up**, on a schedule if you can, and keep the files somewhere else:

```sh
(umask 077; docker compose exec -T db pg_dump -U dosh dosh > dosh-backup-$(date +%F).sql)
```

**Restore a backup.** First check that the file isn't empty, because this replaces the budget you have now. Put your file's name in the fourth line:

```sh
docker compose stop dosh
docker compose exec -T db dropdb -U dosh dosh
docker compose exec -T db createdb -U dosh dosh
docker compose exec -T db psql -q -v ON_ERROR_STOP=1 --single-transaction -U dosh dosh < dosh-backup-2026-12-31.sql
docker compose start dosh
```

The fourth line restores all of the file or none of it: if it stops with an error, run all five lines again once the file is right.

The backup holds your budget and sign-ins, so the command makes a file only you can read. On a new server, everyone signs in again, and single sign-on and the bank feed need setting up again. Anyone who uses two-step sign-in needs one of their backup codes there, so keep those somewhere safe.

**Forgotten password:** see [If you are locked out](docs/DEPLOY.md#if-you-are-locked-out).

---

# Use it on an Android phone

The Android app is for every day: see what each category has, fund on pay day, move money, add or split a transaction and approve what the bank sent. Setting up the budget stays on the website.

You need a phone on Android 10 or later, and a Dosh server your phone can open in its browser at an address that starts with `https://`. The Windows app can't be used from a phone.

1. On the phone, open the [newest release](https://github.com/pitslug/Dosh/releases/latest) and download `Dosh-<version>.apk`.
2. Open the download. Android asks whether your browser may install apps: allow it, go back, and press **Install**. You can turn that off again afterwards.
3. Open Dosh, type the address you use in your browser, and sign in as you do there.

**Updates.** Update your server first. The app then shows a dot beside the budget's name: press the name, then **Update**, and Android asks you to confirm. To look straight away, press the circular arrow beside the version there. The first time it also asks whether Dosh may install apps.

**Google Play Protect** may say it hasn't seen the app before, when you install or update. Press **Scan app** to have Google check it, or **More details**, then **Install without scanning**.

---

# Use it in a phone's browser

The same screens as the Android app, served by your Dosh server: nothing to download, on an iPhone or an Android phone. It always matches your server's version.

1. Open your Dosh address in the phone's browser. A phone is taken to the phone version.
2. Add it to the home screen: on an iPhone, Safari's **Share** button, then **Add to Home Screen**; on Android, Chrome's menu, then **Add to home screen**.
3. Open it from the icon and sign in as you do on the website: with your username and password, or with single sign-on if your server has it.

**Full site** in the menu opens the website, and this browser stays on it. **Phone version** in the website's budget menu brings it back.

On a tablet, or if Dosh opens the wrong one, choose **App** or **Web** under **This device** in the website's **Settings**. That browser remembers it.

---

# Using Dosh

Everything from here is the same on Windows and on a server.

## Your first budget

Think of each category as an envelope of cash. Your money goes into the envelopes, and you spend from them. When one runs low, you choose which other one to take from.

The budget page has a **Getting started** card with the same six steps as below, and it ticks each one off as you go. If you skip it, you can open it again from the menu under your budget's name.

**1. Add your accounts.** Press **Add an account**. Choose the kind of account and enter today's balance from your bank. That balance already includes everything you have spent so far, so you don't need to enter old transactions. Start with the account you spend from. For your credit cards and any other accounts, press **+ Add account** on the left.

**2. Set up your pay.** Press **Set up pay**, then **Add a pay**. Enter roughly what lands in your account, the date of your next pay as the start date, and how often it comes. For fortnightly pay, choose **Every week or few weeks** and set **Weeks apart** to 2.

**3. Make your envelopes.** Press **Use a suggested list** for 13 common categories, or **Add my own**. You can rename, add or delete them at any time.

**4. Say what each one needs.** Click a category, then **Set Needs** in the panel on the right. [What a category needs](#what-a-category-needs) has examples.

**5. Give every dollar a job.** **Unallocated**, at the top left, is the money you have that isn't in a category yet. Press **Fund it** to fill the categories that are short. If there isn't enough for all of them, choose **From Unallocated** and press **Fund**, which fills the most important first. Or type an amount in a category's **Allocated** column. Keep going until Unallocated is $0. Only share out money you have now, not your next pay.

**6. Spend from the envelopes.** Open an account, press **Add transaction**, and enter what you spent and its category, then press **Save**. The category's **Available** figure goes down to match.

**Coming from YNAB?** Open the menu under your budget's name, choose **Budget settings**, then **Import from YNAB**. It asks for a personal access token, which you make in YNAB's account settings. It brings in your accounts, categories, transactions and allocations. Then do step 2, because your pay doesn't come across, and check what each category needs in step 4.

### After that, week to week

- **When you spend:** add the transaction, or let your bank's transactions come in and give each one a category.
- **When you are paid:** add the pay with the category **Unallocated**, then press **Fund until next pay** on the budget page.
- **When a category goes below zero:** click its **Available** figure, choose another category to take the money from, and press **Cover**.
- **Now and then:** open an account and press **Reconcile** to check its balance against your bank's.

## The budget page

Each month has a row for every category:

- **Needed** is what the category needs this month.
- **Allocated** is what you have given it this month. Click the figure to change it.
- **Spent** is what has gone out.
- **Available** is what is left to spend, including anything left over from earlier months. Click it to move money to another category.

The figures along the top answer the bigger questions: how much is **Unallocated**, how much your categories are still short (**Underfunded**), what is due before your next pay, how far ahead you are funded, and how many days your cash would last at your usual spending.

Click a category to see its details on the right: how its figure is worked out, its latest spending, and every change to its **Allocated** figure this month. **Undo** and **Redo** work here too.

**Three ways to look at it.** **List** is the everyday view. **Runway** runs across the coming weeks and shows when your pays land, when each bill falls due, and how far your money reaches. **Board** shows each category as a tile, with what is coming up in the next three weeks along the top.

![The Runway: weeks across the top with pays landing, and each bill marked in the week it falls due](docs/images/runway.jpg)

**Now and Plan.** **Now** shows what this month actually needs. **Plan** shows the average over a year, to check whether your pay covers your costs in the long run.

**Arranging categories.** Open the menu under your budget's name and choose **Categories** to add, rename, reorder, merge, hide or delete them. A category can be broken into line items: Utilities, for example, into electricity, gas and water.

## What a category needs

Set this and Dosh can tell you what is short, and fill it in one press. Click a category, then **Set Needs**. For example:

| Category | Needed | Amount |
| --- | --- | --- |
| Groceries | Each week | $200 |
| Haircuts | Each fortnight | $30 |
| Eating out | Each month | $150 |
| Rent | By a date, repeating every month | $2,000 |
| Council rates | By a date, repeating every 3 months | $450 |
| New laptop | By a date, does not repeat | $1,800 |

- **By a date** spreads the cost over the months before it. For council rates of $450 a quarter, Dosh asks for about $150 a month. If the first one is due sooner than that, it asks for more each month until it is paid. Set **Next due** to the next date it has to be paid.
- **If money is short** says which categories to fill first: critical, important or flexible. **Critical** savings are filled right after critical needs. **Flexible** savings are a goal: never short, and filled only when you choose, with **Put what's left here** if you like.
- **Money left over** says what happens to what you don't spend. **Top up to this amount** counts it towards the next time. **Set aside this much every time** keeps it and adds the full amount again, which suits savings.

Some months have five weeks to pay for and some have four. If that makes your weekly and fortnightly amounts jump around, choose a **Monthly buffer** in Budget settings. In short months Dosh asks you to put a little into it. In long months, click it and press **Release** to put that money back in Unallocated for the extra week.

## Accounts and transactions

![An account: its balance, transactions waiting for approval, and the running total](docs/images/account.jpg)

**Kinds of account.** Everyday, savings and offset accounts, credit cards and loans are part of the budget. Property, super and shares are tracked for your net worth only: you record what they are worth from time to time.

**Adding a transaction.** Press **Add transaction**, or the **N** key. To split one purchase over several categories, choose **Split** as the category. To move money between your own accounts, choose the other account in the **Payee** box. Right-click a transaction for everything else you can do with it.

**Credit cards.** Give a card purchase its category, as you would if you had paid cash. Dosh moves that money to the card's own category, so it is there when you pay the bill. It doesn't cover what you already owed when you added the card: put money in the card's category yourself to pay that off.

**All accounts** lists every transaction in one place. You can filter by category, payee, account and date, search, and change the category of many transactions at once.

**Reconcile** compares an account with your bank. If the balances match, Dosh locks those transactions, so their amounts, dates and payees can't be changed by accident. You can still change a category. If they don't, it shows how much you are out by.

**Payees.** In the menu under your budget's name, **Payees** lets you rename them, merge two into one, and add rules, such as "anything containing EVERGAS is Evergas".

## Bank transactions

You can enter everything by hand. If you'd rather not, there are two ways to bring transactions in.

### Import a file

1. Download your transactions from your bank's website as a CSV or OFX file, **starting from the day after you added the account**. The balance you entered already includes everything up to then, so older transactions would be counted twice.
2. In Dosh, open the same account and press **Import**.
3. Choose the file and check the preview. For a CSV, Dosh asks what each column is the first time and remembers it.

Transactions you have already imported are left out, so it doesn't matter if two files overlap.

To bring in older history as well, add the account with an earlier **As at** date and the balance at the end of that day, then download from the day after it.

### Connect your bank

Dosh can collect transactions every few hours through [openfeed](https://openfeed.au), an accredited Consumer Data Right recipient. Dosh never sees your bank sign-in. Setting it up takes some patience: you register your own copy of Dosh in openfeed's developer portal, and openfeed may charge for it. On a server, it also needs Dosh to have an HTTPS address. Follow [Bank feed in docs/DEPLOY.md](docs/DEPLOY.md#bank-feed-openfeed).

### Check what came in

New transactions are bold until you approve them. Check the category, then click the circle at the end of the row. From then on, Dosh suggests that category for the same payee. If a bank transaction matches one you typed yourself, Dosh joins the two.

## Reports

![The net worth report: assets, debts and net worth by month](docs/images/reports.jpg)

- **Net worth:** what you own less what you owe, month by month.
- **Profit and loss:** income and spending by month, which you can download as a CSV file.
- **Spending:** by category or by payee. Click one to see its transactions.
- **Balance over time:** for any of your accounts.

Choose the dates at the top, including this or last financial year, and which accounts to count.

## Ask an AI assistant about your budget

If you use an AI assistant such as Claude, it can answer questions like "what did we spend on groceries last month?" from your own figures. It can read one budget and can't change anything.

1. An administrator opens **Budget settings** and, under **AI assistant**, presses **Turn on**.
2. Copy the address and the key into the assistant. [AI assistant in docs/DEPLOY.md](docs/DEPLOY.md#ai-assistant) has the steps for Claude.

What the assistant reads goes to the company that runs it, so it is off until you turn it on. Payees and notes are left out unless you tick **Include payees and notes**. On a Windows PC, or a server you can only reach at home, it works with Claude Code on that PC or network, and not with Claude's website.

## Loans and the loan simulator

Add a home or personal loan as an account, with its rate and repayment. Dosh adds a category for the repayments and asks for the money before each one is due. You can also say which offset account goes with the loan.

The **Loan simulator** shows what would happen if you did something different: paid extra, added to your offset, put a lump sum in, or had a rate change. It compares that with making only the minimum repayments, and shows when the loan would be paid off and how much interest you would save. It never changes your real loan, and it is not financial advice.

![The loan simulator: a loan paid off years earlier with extra repayments](docs/images/loan-simulator.jpg)

## More people and more budgets

**Another person.** An administrator can go to **Settings**, **Users**, **+ Add a user**, choose the invite link, and choose **Can edit** or **View only** for each budget they should see. View only suits someone like a financial planner: they see everything in the budget, the reports included, and can change nothing. Adding people is most useful on a server, where they can sign in from their own device.

**Another budget.** An administrator can choose **New budget** in the menu under your budget's name. Each budget has its own accounts, categories and transactions.

---

# Check a download

You don't have to do this. It is for anyone who wants to be sure of a file before opening it.

**The Windows setup file or the Android app.** With [GitHub's command line](https://cli.github.com) installed and signed in, run this in the folder the file is in, with your file's version:

```sh
gh release verify-asset v1.5.2 Dosh-1.5.2-Setup.exe --repo pitslug/Dosh
```

"Verification succeeded" means the file is exactly the one published in that release here. It doesn't say what is in the file. The check works for version 1.4.1 and later.

**The Android app's signature.** `apksigner` comes with the Android SDK's build tools:

```sh
apksigner verify --print-certs Dosh-1.5.2.apk
```

The certificate's SHA-256 digest must be the one in [`src/phone/signing-cert.sha256`](src/phone/signing-cert.sha256):

```
e21cce96557b8da889a085373c9cf2d41b2f549da25cd9cba7d13b8ad8c77cc4
```

That means the app was signed with this project's key. It doesn't say which release it is from.

---

# Help

Something wrong, or an idea? [Tell us on GitHub](https://github.com/pitslug/Dosh/issues/new/choose), or use **Report a problem or idea** under the list of accounts. Reports are public, so leave out names, account numbers and real amounts. For a security hole, [report it privately](SECURITY.md) instead.

# Privacy

Your data stays in your own copy of Dosh, unless you turn on **AI assistant**, which lets the assistant you choose read one budget. Once a day Dosh asks GitHub whether there is a new version, and sends nothing about you or your budget. If you connect a bank, the [privacy notice](https://pitslug.github.io/Dosh/privacy) covers it.

# Licence

GNU Affero General Public License v3.0: see [`LICENSE`](LICENSE).
