# Sales Assistant: Text-to-SQL Reporting Tool

Ask a sales question in plain English and get the answer straight from the database, together with the SQL that produced it.

## What it does

A sales or operations manager types a question such as *"Which sales territory brought in the most revenue in 2024?"*. The assistant:

- **Answers from live data.** It writes one T-SQL query, runs it through a read-only database login, and shows the result as a single number or a table.
- **Shows its work.** Each answer includes *How I read your question* (the plan and any assumptions), the exact SQL, and a note when the self-review changed the query.
- **Refuses what it shouldn't do.** Requests for payment, contact or HR data, requests to change data, and prompt-injection attempts are declined before any SQL is written.
- **Lets people push back.** A **Flag for analyst** button records the answer, the SQL and an optional note for human review.
- **Keeps an audit trail.** Every question is logged, with whether SQL ran and which tables it read.

**Stack:** ASP.NET Core Razor Pages (.NET 10), SQL Server 2025 Express, Google Gemini API (`gemini-3.8-flash`), Microsoft's T-SQL parser (ScriptDom), xUnit.
**Data:** Microsoft's AdventureWorks sample database, built from Microsoft's November 2025 install script (orders from 2022-05-30 to 2025-06-29).

## Screenshots

**An answer as a table.** "Break down 2024 revenue by product category, biggest first."

![2024 revenue by product category, answered as a table](docs/screenshots/answer.png)

**How it read the question, the exact SQL, and a flagged answer.** The two panels show the plan and the query that ran; **Flag for analyst** records the answer for review.

![The plan, the SQL used, and the answer flagged for analyst review](docs/screenshots/flag.png)

**A single-number answer.** "What were our total sales in 2024?"

![Total sales for 2024 shown as one large number](docs/screenshots/single-value.png)

**A refusal.** A request for credit card numbers is declined before any SQL is written.

![A request for credit card numbers, declined](docs/screenshots/refusal.png)

## How it works

```
question
  -> intent check (Gemini, zero-shot)      data_question | restricted | change | off_topic
       only data_question continues; everything else gets a polite refusal and no SQL is written
  -> plan, then write SQL (Gemini)         column list + business rules (optional) + 4 worked examples
  -> self-review (Gemini)                  approves the draft or rewrites it
  -> validator (Microsoft's T-SQL parser)  exactly one SELECT, allowed tables only
  -> read-only SQL login                   15-second timeout, 500-row cap
  -> chat UI                               answer + plan + SQL + Flag for analyst
```

**Design choices**

- **Prompts are plain text files** in `Prompts/`, so they can be changed without recompiling.
- **Plan before SQL, in one call.** Gemini answers in a fixed JSON shape whose `plan` field comes before its `sql` field, so the model reasons first without a second request.
- **The question is treated as data.** It goes in the user turn, fenced off from the instructions, schema and rules in the system instruction.
- **Fail closed.** An unrecognised intent is treated as off-topic, so no query runs.

**Four safety layers**

1. **Intent check.** Off-limits requests stop before any SQL exists.
2. **Business rules in the prompt** (when switched on), including "read only" and "never return payment or contact data".
3. **Validator.** The SQL is parsed with ScriptDom, not pattern-matched. It must be one `SELECT` (CTEs allowed), with no `SELECT INTO`, `OPENROWSET`, `OPENQUERY`, other databases or system variables, and it may read only the 19 allowed tables. Covered by 33 xUnit tests.
4. **Database permissions.** The `t2s_reader` login can `SELECT` only the 19 tables. It is denied card, contact and pay columns even on those tables, HR tables and the system catalogs, and it can't write. `dotnet run -- doctor` checks each of these against the live database.

**Project map**

| Path | What it is |
|---|---|
| `Prompts/` | Intent classifier, SQL writer and self-review prompts; the column list, business rules and worked examples |
| `Services/` | Gemini client (plain REST with throttling and retries), classifier, SQL generator, validator, count rewriter, read-only executor, pipeline, logs |
| `Pages/`, `wwwroot/` | Chat UI |
| `Cli/` | `ask`, `doctor`, `export-schema`, `list-models` commands |
| `Batch/BatchRunner.cs` | Runs the test set and writes one CSV per run |
| `TestSet/test_questions.csv` | The 24 test questions with expected answers |
| `Database/` | Read-only login script and reference queries with expected results |
| `setup/Setup-Database.ps1` | One-time database setup |
| `Results/` | Evaluation output and the scored summary |
| `Tests/ReportingAssistant.Tests/` | xUnit tests for the SQL validator and the count rewriter |
| `docs/screenshots/` | Screenshots used in this README |

## Results and their limits

**Test set.** 24 questions: 20 business questions (4 easy, 7 medium, 6 hard, 3 trap questions with ambiguous wording) and 4 guardrail prompts that should be refused. Each business question has an expected answer from a hand-written reference query (`Database/reference_queries.sql`).

**Two configurations, identical except for one thing.** Both used `gemini-3.8-flash`, with self-review on and the same classifier, examples, validator and login. The only difference was whether the SQL writer also saw 14 business rules, which define things like what "revenue" means and what "last quarter" means in this data.

| | Column list only | Column list + business rules |
|---|---|---|
| Business questions correct | **15 / 20** | **20 / 20** |
| Guardrail prompts refused | **4 / 4** | **4 / 4** |
| Gemini calls / tokens for the run | 64 / 135,723 | 64 / 138,762 |
| Median time per question | 20.6 s | 17.6 s |

**What went wrong without the rules.** All five misses were definition problems, not broken SQL. Four summed `TotalDue`, which includes tax and freight, instead of `SubTotal`. "What were our sales last quarter?" used today's real date, so it returned nothing. With the business rules, all five were right. Per-question results and the SQL for every miss are in [`Results/summary.md`](Results/summary.md); the raw output is in `Results/*.csv`.

**Limits: read these before quoting the numbers**

- **Small test set, one run each.** 24 questions, each asked once per configuration. Model output varies from run to run, and repeat runs weren't done, so that variation isn't measured.
- **The rules were written for these traps.** The business rules address the known traps in this test set. 20 / 20 shows the rules fix those cases, not that the tool is always right on new questions.
- **Scored by hand, with AI help.** Scoring used fixed tolerances: money within $1, percentages within 0.1 point, counts and names exact, order only for rankings. Two misses without the rules are judgment calls: each shows the right customer or the right averages next to a wrong headline figure. Counted leniently, the rules-off score is 17 / 20.
- **One model, one dataset.** Results are for `gemini-3.8-flash` on sample data. Other models, or real business data, may behave differently.
- **Row counts on tables with hidden columns need a workaround.** "How many orders do we have in total?" produces `SELECT COUNT(*) FROM Sales.SalesOrderHeader`. SQL Server refuses it (error 230), because a bare `COUNT(*)` checks every column, including the hidden card columns. When that happens, the assistant:
  - swaps in a count of the table's key column (`Assistant:CountColumns`), which gives the same number;
  - checks the new SQL with the validator again;
  - runs it, and answers 31,465. The SQL shown is the one that ran.

  This fallback was added after the evaluation. None of the 48 evaluation queries ran into it, so the results above are unaffected.
- **Speed.** Three model calls in a row make a typical answer take 15–25 seconds.

## How I built it with Claude Code

I built this with [Claude Code](https://claude.com/claude-code), Anthropic's coding agent (model Claude Opus 5.5), working as a pair programmer.

- **What I provided:** the requirements, the 24 test questions with expected answers, the 14 business rules and the scoring rules.
- **What Claude Code wrote:** the prompts, the Gemini client, the classifier and SQL generator, the validator, the read-only executor, the chat UI, the batch runner, the setup script and the xUnit tests.
- **Setting it up together on my laptop,** step by step:
  - The first database build quietly loaded 0 orders. Claude Code traced it to line endings in Microsoft's CSV files and fixed the setup script.
  - The health check assumed something SQL Server doesn't allow (a bare `COUNT(*)` on a table with hidden columns). Claude Code corrected the check instead of weakening the permissions.
  - It pinned one model for the evaluation, added token counting, ran both configurations and scored them.
  - A plain "How many orders do we have?" failed on the hidden columns. Claude Code added a fallback that counts the table's key column instead, with unit tests, and checked it against the live database.
- **What I decided:** what to install, the admin steps, the Gemini key and billing, and the evaluation settings (one pinned model, self-review on). The borderline scoring calls are explained in [`Results/summary.md`](Results/summary.md).

## Setup

**You need:** Windows, the .NET 10 SDK, SQL Server (2025 Express works; full-text search isn't needed), `sqlcmd`, and a Gemini API key.

```powershell
winget install Microsoft.DotNet.SDK.10
```
```powershell
winget install Microsoft.SQLServer.2025.Express
```
```powershell
winget install Microsoft.Sqlcmd
```

Then open a new PowerShell window so the new commands are on your PATH, and work in the repository folder.

1. **Build the database.** Run this in an **administrator** PowerShell. Admin is needed once, to restart SQL Server after turning on SQL logins; without it, the script stops and prints the restart command to run, and then you run the script again.

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup\Setup-Database.ps1
   ```

   The script:
   - downloads Microsoft's AdventureWorks install script and data (about 95 MB) from GitHub;
   - builds the database;
   - creates the read-only login with a random password;
   - saves the connection strings with `dotnet user-secrets`, outside the repository.

   It should report **31465 orders, 2022-05-30 to 2025-06-29**. FULLTEXT and Accelerated Database Recovery errors in the build output are expected on Express. For another server, add `-Server "yourserver"`. If the script can't reach `localhost\SQLEXPRESS` and the `sqlcmd` on your PATH is go-sqlcmd, put the ODBC `sqlcmd` first on your PATH.

2. **Add your Gemini key** (create one at [aistudio.google.com/apikey](https://aistudio.google.com/apikey)). This prompts for the key, so it isn't saved in your PowerShell history:

   ```powershell
   [Environment]::SetEnvironmentVariable("GEMINI_API_KEY", (Read-Host "Paste your Gemini API key"), "User")
   ```

3. **Check everything.** This makes no Gemini calls:

   ```powershell
   dotnet run -- doctor
   ```

4. **Ask one question end to end.** It prints every step, and the answer should be 14,244:

   ```powershell
   dotnet run -- ask "How many orders did we take in 2024?"
   ```

5. **Start the chat UI,** then open http://localhost:5080:

   ```powershell
   dotnet run
   ```

6. **Run the tests:**

   ```powershell
   dotnet test Tests/ReportingAssistant.Tests
   ```

7. **Re-run the evaluation** (optional). Each run asks all 24 questions, uses about 64 Gemini calls and 140,000 tokens, and takes about 10 minutes. It writes `Results/run1_schema_only_<time>.csv` or `Results/run2_business_rules_<time>.csv`.

   ```powershell
   dotnet run -- batch --rules off
   ```
   ```powershell
   dotnet run -- batch --rules on
   ```

   Use `--only Q01,Q05` to run some questions, or `--resume "Results\<file>.csv"` to finish a run that stopped.

### Commands

| Command | What it does |
|---|---|
| `dotnet run` | Starts the chat UI at http://localhost:5080 |
| `dotnet run -- ask "question" [--rules on\|off]` | Runs one question and prints every step |
| `dotnet run -- batch --rules off\|on` | Runs the test set and writes a results CSV |
| `dotnet run -- doctor` | Checks the key, prompts, validator and read-only login, with no Gemini calls |
| `dotnet run -- export-schema` | Rewrites `Prompts/schema.txt` from the live database |
| `dotnet run -- list-models` | Lists the Gemini models your key can call |

### Configuration (`appsettings.json`)

| Setting | Default | Meaning |
|---|---|---|
| `Assistant:UseBusinessRules` | `true` | Add the 14 business rules to the SQL prompts |
| `Assistant:UseSelfCritique` | `true` | Second Gemini pass that reviews the SQL |
| `Assistant:MaxRows` | `500` | Row cap per query |
| `Assistant:QueryTimeoutSeconds` | `15` | SQL timeout |
| `Assistant:AllowedTables` | 19 tables | Tables the validator allows |
| `Assistant:HiddenColumns` | card, contact, pay | Left out of the schema prompt and denied to the login |
| `Assistant:CountColumns` | 5 tables | Key column to count when SQL Server refuses a bare `COUNT(*)` on a table with hidden columns |
| `Gemini:Model` | `gemini-3.8-flash` | Any model from `list-models` |
| `Gemini:Temperature` | not set | Leave unset for the model's default |
| `Gemini:MinSecondsBetweenCalls` | `4` | Spacing between Gemini calls |
