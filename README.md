# Team 7 Books

A local MIS 321 bookstore with catalog search, favorites, demo checkout, customer
accounts, rewards, staff inventory/reporting, and an MIS-hosted AI assistant.
Payments are simulated: no money is charged, books shipped, or emails sent.

## Requirements

- **.NET 10 SDK** (not just the runtime). Check with `dotnet --version`.
- A current Chrome, Edge, Firefox, or Safari with JavaScript, browser storage, and
  Web Locks enabled. Open the app on **localhost**; Web Locks require a secure
  context (localhost or HTTPS). Cart editing is disabled when unavailable.
- Internet for initial .NET restore, Bootstrap 5.3.3 from jsDelivr, Google Fonts,
  external book covers, and the optional MIS assistant. Covers have a local
  placeholder; CDN outages can affect styling and interactive components.

Running the application does **not** require Node, Python, Playwright, a separate database installation,
a local model, or a separate frontend server.

## Download and start

Download the repository ZIP and extract it, or clone it using its repository URL.
Open a terminal in the extracted **MIS-Group7** folder (containing `API` and `Client`).
Keep the whole folder: the API serves the sibling `Client` directory and imports
`Seed Data/Team7_SeedBooks.csv` on first startup.

1. Copy `API/.env.example` to `API/.env` using your file manager. Do not overwrite an
   existing `.env`. Replace the key placeholder with your authorized MIS key in a
   local editor. All other settings can keep their defaults.
2. From the repository root, run:

   ```sh
   dotnet restore API/Team7Books.Api.csproj
   dotnet run --project API/Team7Books.Api.csproj --launch-profile http
   ```

3. Open **http://localhost:5187**. Keep the terminal open. Press **Ctrl+C** to stop;
   run the same command again to restart. Restarting preserves saved store data.

You can skip the file-copy step and enter a key at the hidden terminal prompt.
Interactive Development startup prompts only when a usable key is missing. Empty
input or Ctrl+C cancels startup. The prompt optionally saves the key to `API/.env`
(default **No**); otherwise it lasts only for that server process.

### Run without the assistant

The store supports browsing, accounts, staff tools, and purchases without a key.
A noninteractive launch skips the key prompt. On macOS/Linux:

```sh
dotnet run --project API/Team7Books.Api.csproj --launch-profile http < /dev/null
```

On Windows Command Prompt:

```bat
dotnet run --project API/Team7Books.Api.csproj --launch-profile http < NUL
```

The assistant reports missing configuration instead of producing simulated answers.

## MIS configuration

`API/.env` is read from the API project directory, including when launched from the
repository root. Environment variables override the file; command-line configuration
is also supported. Restart after editing configuration. To replace a key, edit
`MIS_LLM_KEY` locally, stop the API, then start it again. If an environment key is
set, update or unset that override too.

| Setting | Default |
| --- | --- |
| `MIS_LLM_KEY` | Your authorized key; `MIS_LLM_KeY` is also accepted |
| `MIS_LLM_ENDPOINT` | `https://local-llm.uamishub.com/v1` |
| `MIS_LLM_MODEL` | `qwen3.8-27b` |
| `MIS_LLM_TIMEOUT_SECONDS` | `150` (5–300) |
| `MIS_LLM_MAX_TOKENS` | `1800` (128–4096 per provider round) |

Use HTTPS for remote provider endpoints. Loopback HTTP is accepted for local tests.
The key stays on the server. `.env` is ignored plaintext, not encrypted storage;
never share it or put keys in browser code. Prompt-saved files have owner-only
permissions on macOS/Linux; Windows files inherit directory permissions.

The assistant uses streamed OpenAI-compatible requests through .NET HTTP, with
thinking disabled. The browser receives complete validated replies. Tools search
current catalog/pricing, explain policies, read the signed-in customer's orders,
and prepare cart actions; they cannot purchase, refund, redeem, or administer.
Cancel and Retry preserve action duplicate protection. Conversations are tab-scoped,
continue across pages, and clear on identity/session changes. Server invalidation
is checked during requests, on focus, and periodically.

Each turn begins with a structured semantic interpretation: request, question,
recommendation, clarification, correction, cancellation, or topic change. The model
interprets language; application code validates the contract, current catalog,
account ownership, quantities, and permitted operations. A session-bound protected
continuation (two-hour expiry) carries displayed order, focus, recommendation filters,
and pending selections/quantities. Clearing chat or changing identity discards it.
Old assistant messages cannot establish pending authorization.

Product title resolution is separate from recommendation search and tolerates
punctuation and small spelling differences. Ambiguous editions require clarification.
Recommendations enforce structured genre, price, author and rejected-book filters.
Series use catalog reading sequence; publication dates/order are not inferred.
Additions support multiple tools/books, a common requested quantity, duplicate-series
choices, and maximum additional stock (rechecked at commit). Final-total edits remain
in the Cart quantity control. Mixed per-title quantities should be requested in
separate turns. Model interpretation can still be wrong; inspect proposed books and
confirmed quantities. No model can guarantee understanding every paraphrase.

A configured key is **not** proof of model access. Live verification requires a
successful chat with your authorized key. Automated tests use a deterministic
provider substitute, not the university service.

## Accounts and demo purchases

Register a customer from **Sign up**. Customer favorites, orders, and rewards are
stored by the server. Only logged-in customers can save or view favorites; guests and
staff see no hearts or Favorites link, and the Favorites page sends them to log in. Carts remain in the browser
across account changes. Guest purchases do not become account orders merely because
registration later uses the same email.

First-run Development staff accounts:

| Role | Username | Password |
| --- | --- | --- |
| Administrator | `admin` | `admin123` |
| Employee | `employee` | `employee123` |

These are **local-demo credentials**. Employees manage availability/inventory and
view reports; administrators also manage catalog details, employees, promotions,
rewards, and reset. To use different initial passwords, set
`BOOKSTORE_ADMIN_PASSWORD` and `BOOKSTORE_EMPLOYEE_PASSWORD` before the first launch.
They are required for initial seeding outside Development. Existing staff are not
replaced by restarting or changing seed-password settings.

For demo checkout, use a made-up name, **any 16-digit number**, **any 3-digit CVV**,
and an unexpired date up to 20 years ahead. No brand detection is performed. Only
“Demo card,” last four digits, expiration, and name reach the API; full numbers and
CVVs are not sent or saved.

If purchase confirmation is interrupted, use **Retry confirmation**. It reuses the
original request key instead of creating another order. Do not clear browser data
or start another purchase while the result is uncertain. If identities changed,
sign back into the original account. Guest recovery after an identity change needs
staff review before another purchase. Invalid selections do not erase pending
purchase recovery data.

### Prices, rewards, and cancellations

- The best eligible public/member percentage discount applies; offers do not stack.
  Promotion starts are inclusive and ends exclusive. Admin-entered dates use local
  browser time and are stored in UTC. Seed offers have fixed dates; expired offers
  can be edited in Admin.
- Earn one point per whole dollar of merchandise after discounts/redemption, before
  tax. Redeem 100 existing points for $5 in whole blocks, limited by merchandise
  subtotal and balance. New earnings cannot pay for the same order.
- Sales tax is 10% after discounts and rewards. The server calculates all totals.
- Returns are not offered. Signed-in customers can ask to cancel the whole order, or
  only some books and copies, within 7 days of purchase from **My Account**, choosing a
  reason (comments are required for "Other"). The form previews the refund. One request
  per order. The request waits in **Admin → Order History** (Cancel Requests filter; the
  tab shows how many are waiting) until an Admin accepts or denies it. Accepting
  restocks only the cancelled copies and adjusts points once; denying leaves the order
  unchanged. Spent earnings can leave a negative balance after reversal; future
  earnings offset it.
- A partial cancellation refunds the difference between what was charged and what the
  kept books cost on their own: same unit prices, redeemed rewards applied to the kept
  books first (up to their value), and 10% tax recalculated. Earned points shrink to
  match the kept subtotal; whole $5 reward blocks no longer used come back as points.
- Each accepted cancellation (whole or partial) adds to the customer's cancellation
  tally. Only Admins see it, beside each of that customer's orders in the Admin portal.
- There are no guest cancellations, exchanges, real refunds, shipment tracking, or
  email delivery.

Catalog editors accept prices from $0 to $1,000,000 with up to two decimal places.
Checkout retains its $1,000,000 merchandise limit. Historical amounts remain stored
as exact SQLite cents.

If a recommendation update fails, the assistant can still use the last verified
cards for context. Choose by title or request a new list before attempting another
positional addition. If you give an out-of-range position, the assistant asks you
to correct it. To broaden recommendations, say which filter should be removed,
such as “any genre, keep the same budget.”

## Saved data, backup, and reset

Runtime data lives in the relational SQLite database **`API/App_Data/bookstore.db`**.
The normal startup command creates and seeds it automatically when missing or pristine,
including on existing team checkouts with old JSON demo data. The .NET package
includes the SQLite engine. No database server, account, Python, Node, or GUI is needed to run.
The CSV remains seed data, not a live inventory file.

Startup loads SQLite and applies supported ordered schema migrations, including when
the initialized database is empty. Missing or pristine SQLite always seeds the
573-book catalog and normal initial staff/offers. **Upgrading can discard old JSON
demo accounts, orders, inventory edits and rewards from the active store.** Once
SQLite is initialized, its data persists normally across restarts; startup never
resets it merely because JSON is present. Corrupt or unsupported SQLite still stops
with recovery instructions and is never automatically deleted or replaced.

Legacy JSON is never loaded by normal startup. After SQLite successfully initializes
or loads, `bookstore-state.json` beside the selected database is moved to the ignored
`legacy/` subdirectory (`API/App_Data/legacy/` by default). Existing archives are never
overwritten; collisions receive unique filenames. Locked files or archive permission
failures produce a concise warning and leave the JSON untouched while SQLite continues
normally. Archived JSON, malformed JSON, and deprecated JSON settings never block
normal startup. No migration flag, file move or manual database command is needed.

### Optional explicit migration from legacy JSON

This optional recovery capability is separate from normal startup and is unnecessary
for team setup. It is only for deliberately restoring a legacy snapshot into a
separate missing/pristine database. Stop the API first and preserve any existing
SQLite backup. For example, from the repository root:

```sh
dotnet run --project API/Team7Books.Api.csproj --launch-profile http -- \
  --Bookstore:ImportLegacy=true \
  --Bookstore:LegacySourcePath="$PWD/API/App_Data/legacy/bookstore-state.json" \
  --Bookstore:DatabasePath="$PWD/API/App_Data/imported-demo.db"
```

Select the actual archived filename (which may have a unique suffix). The importer accepts
only an uninitialized destination, validates compatibility, verifies every
mapped value before commit, and preserves the source byte-for-byte. If no MIS
key is available, use the noninteractive startup form above.

After successful import, restart with only the same DatabasePath override to load
that separate database without import options. Explicit import does not move its
selected source and refuses initialized destinations. Keep archives private.

Each mutation commits inventory, receipts, accounts, cards, offers, rewards and ID
counters together before publishing the in-memory snapshot. One API process owns a
database. Inspect SQL read-only while running; stop the API before external edits.

**Backup:** stop the API with Ctrl+C and wait for the process to exit. Copy
`API/App_Data/bookstore.db` to a safe location outside the repository. The application
uses SQLite's rollback journal with full synchronous commits; after a clean shutdown,
this single-file copy is a complete backup (covered by restore tests). Never copy
only the database during active writes. If shutdown was interrupted and a `-journal`
file remains, restart successfully and stop cleanly before copying. For a database
previously opened in WAL mode by another tool, keep its `-wal` file with the database
until SQLite has checkpointed it and the files are cleanly closed.

To restore, stop the API, preserve the current database and any journal/WAL companions
in a separate backup directory, then put the backup at the configured database path
with no unrelated sidecar files beside it. Restart. Keep backups private: they contain
customer details and password hashes. Browser carts and pending requests are separate
and are not included. Sign in again if a restored session is rejected. There is no
automatic backup service.

**Admin → Reset Demo Data is destructive:** it restores the seed catalog and default
offers and removes customers, their favorites, orders, rewards, and associated
counters. Server staff accounts remain. The initiating browser clears its cart,
checkout, guest favorites, conversation history, and purchase recovery markers.
Other tabs/browsers must refresh and review their own local selections.
Back up first; never reset as a workaround for an uncertain purchase or corrupt file.

Optional environment variables (or the equivalent `Bookstore:` configuration keys):

| Variable | Purpose |
| --- | --- |
| `Bookstore__DatabasePath` | SQLite file; default `API/App_Data/bookstore.db`. |
| `Bookstore__ImportLegacy` | Explicit one-time import. Default false. |
| `Bookstore__LegacySourcePath` | Exact JSON path for explicit import. Merely setting it does not authorize import. |
| `Bookstore__StatePath` | Deprecated and ignored during ordinary startup. Does not choose the database, load JSON, or gate seeding. |
| `Bookstore__SeedPath` | Alternative seed CSV; normally the copy supplied by the build. |

Use absolute paths to avoid working-directory ambiguity. For an isolated store, set
DatabasePath to a file in a new temporary directory and keep ImportLegacy false.
LegacySourcePath has no effect unless ImportLegacy is explicitly enabled; deprecated
JSON settings are ignored. Runtime databases, credentials, archives and test artifacts
are ignored and must not accompany a source download. See [SQLite schema and SQL
examples](API/DATABASE.md) for optional read-only inspection in a SQLite tool.

## Troubleshooting

| Symptom | Action |
| --- | --- |
| SDK/target framework error | Install the .NET 10 SDK and check `dotnet --list-sdks`. |
| Port 5187 or database/legacy lock already in use | Stop the existing API terminal, then restart. Do not delete an active lock or data file. |
| Startup waits for a key | Enter it privately, configure `.env`, or use the no-assistant command above. |
| Key edit has no effect | Restart; check whether an environment variable overrides `.env`. |
| MIS 401 | Check that the configured credential is valid. |
| MIS 403/404 | Confirm university activation, endpoint, and access to the configured model. |
| Rate limit, timeout, unavailable provider | Retry later; Cancel remains available. Check network access. |
| Corrupt JSON/SQLite, unsupported schema, or incomplete initialization | Preserve the source/database and restore a known-good backup. Do not delete it to force seeding or edit schema-version markers. |
| Database is locked or a save returns 503 | Close external write transactions and retry the same checkout request. Inspect read-only; the API must be the only writer. |
| Cart/storage limitation | Allow browser storage and use a browser supporting Web Locks on localhost. Preserve uncertain purchase data. |
| Missing styles or component behavior | Check access to jsDelivr/Google Fonts; covers have a local fallback. |

## Tests

Run from the repository root. .NET checks need only the SDK. Integration checks
also need Python 3; terminal-prompt checks require macOS/Linux. Build before running
Python tests, which launch the compiled API:

```sh
dotnet build API/Team7Books.Api.csproj
dotnet run --project tests/Core/Team7Books.Checks.csproj
python3 tests/integration.py
python3 tests/order_status_checks.py
python3 tests/sqlite_startup.py
python3 tests/live_acceptance_checks.py
python3 tests/key_prompt.py
```

Browser tests additionally require Playwright and a browser. Example for macOS/Linux:

```sh
python3 -m venv /tmp/team7-browser-checks
/tmp/team7-browser-checks/bin/pip install playwright
/tmp/team7-browser-checks/bin/playwright install chromium
/tmp/team7-browser-checks/bin/python tests/integration.py --browser
```

On Windows, use a temporary virtual environment and its `Scripts/python.exe` and
`Scripts/pip.exe`. Playwright Chromium is the default. Alternatively set
`PLAYWRIGHT_CHANNEL=chrome` or `PLAYWRIGHT_EXECUTABLE_PATH` to an installed browser.
Tests cover pricing, persistence, ownership, cancellation requests and Admin decisions, simulated-provider transport,
checkout recovery, browser flows, cart races, cancellation, and storage failures.
They use isolated SQLite databases and verify that the existing store database and legacy JSON are unchanged.
Core checks cover full legacy import fidelity, real SQLite rollback failures, schema
rejection, interrupted initialization, empty stores, locking, and backup/restore.
HTTP checks also cover concurrent last-copy purchases, retries after restart, and
historical receipts/cancellations after catalog deletion. Screenshots
go to ignored `.test-artifacts/`. Test output gives current counts; passing simulated
checks does not establish live MIS access.

`tests/sqlite_startup.py` builds and runs a source-only copy with no credentials or
runtime data. Use `python3 tests/sqlite_startup.py --live` for a small opt-in real MIS
check against a separate temporary store. `--live-browser` additionally uses
Playwright to verify a real conversational cart addition and price follow-up. These
live flags use the API's normal private key configuration; they do not copy `.env`,
print credentials, or change the normal store. Live calls require provider access.

Order-status questions use the authenticated customer's saved orders. Without an
order number the assistant asks for one; supplying an email never grants access.
Replies show the recorded date, total and completed/cancellation-requested/cancelled/denied demo status,
with a My Account button. They do not imply shipment tracking or process purchases.
`python3 tests/order_status_checks.py --live-browser` verifies the reported two-turn
lookup and related cases in the visible browser using normal private MIS configuration
and temporary synthetic accounts/orders. It requires Playwright. For an isolated
build, set `BOOKSTORE_TEST_API_DLL` to that build's absolute API DLL path; both the
focused check and `tests/integration.py` support this override.

## Source layout

- `API/`: ASP.NET Core controllers, services, models, SQLite persistence, and safe configuration example.
- `Client/`: same-origin HTML, CSS, and browser JavaScript.
- `Seed Data/`: source catalog CSV; `API/SeedData/`: catalog metadata baseline.
- `tests/`: core, integration, terminal, browser, and concurrency regression checks.
- [Checkout and persistence contract](API/ORDER-CONTRACT.md): request, ownership,
  idempotency, and atomic persistence details.

This is a single-process local coursework application, not a public deployment.

### Optional live language acceptance

With your authorized MIS key configured in a running local API, explicitly opt in:

```sh
python3 tests/live_mis_acceptance.py --allow-live
```

This sends varied multi-turn conversations with browser-equivalent displayed-book
references and explicit simulated carts. Both duplicate choices and maximum additions
are exercised. It prints proposals, validates simulated additions against a fresh
catalog snapshot, and summarizes failures and observed invariant violations. Simulated
changes are labeled; they neither reserve stock nor execute browser writes or purchases.
Run `python3 tests/live_acceptance_checks.py` for offline request/simulation checks. The automated semantic fixtures test contract validation
and state transitions; they do not demonstrate the real model's language accuracy.
For end-to-end live review, try these in Help:

- “I am requesting two copies of The Bible.” → “The Holy Bible, King James Version.”
- “Find fantasy under $15.” → “Something cheaper.” → “Another author.” → “Add the second one.”
- “Show the Hunger Games collection.” → “Put it in reading order.” → “Add the collection.” → “Only missing books.”
- “Add two copies of Harry Potter.” → “Never mind.” → “The second one.” (must not revive the cancelled request).
- “Add as many copies of The Hobbit as I can.” → check actual added count against stock.

Live MIS semantic acceptance is not established by deterministic regression results.

Assistant fact presentation uses application-rendered explanations and the same current
catalog results as the cards. Raw model prose is not displayed as an independent source
of prices, stock, rewards or cart success. Reading-order descriptions use catalog
sequence and include unavailable entries without applying cart capacity checks. Actual
addition outcomes (including partial failures) are reported only after browser validation
and the cart/receipt commit. This deliberately limits stylistic variety in factual answers.

Information questions use a bounded semantic topic list (up to four topics per turn).
Book descriptions and biographies are taken from catalog text, with explicit feedback
when absent. Combined questions can select multiple fields. Policy answers include
only requested policies; current offers and the signed-in points balance are included
only when requested. Missing topic routing asks a short clarification rather than
returning the entire FAQ. Raw model prose remains excluded from factual replies.

For live acceptance, run `python3 tests/mis_critical_chains.py --allow-live` against an isolated API. Add `--closeout` for position correction, clear-filter, quantity, cancellation and acknowledgment conversations.
It runs the six critical chains three times with fresh conversation state and
simulated carts. For synthetic debugging, set `MIS_DIAGNOSTICS=true` before
starting the local API and redirect console output to an ignored `.log` file.
The request ID joins server stages with optional browser console messages
(enabled per tab with `sessionStorage.setItem('assistantDiagnostics', 'true')`).
Server traces omit free text, account and order details, credentials and
continuation tokens. Named interpretation selection is enabled by default.
Set `MIS_NAMED_TOOL_CHOICE=false` for providers that do not accept named selection.

For the opt-in stress suite, start a separate loopback API with temporary
`Bookstore__DatabasePath`, migration disabled, and a non-default port.
Keep explicit legacy import disabled for that test process.
`python3 tests/assistant_stress.py --allow-live --base http://localhost:5213 --out .test-artifacts/stress.jsonl`
records semantic checks and simulated cart outcomes. Add `--browser` using the
Playwright environment to check actual cart writes and receipts, or `--only A B C D E F G H I --repeat 3`
to repeat the critical conversations. The results omit continuation tokens and
cookies. Review semantic failures separately from transport blocks.
