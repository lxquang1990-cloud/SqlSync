<p align="center"><img src="docs/images/banner.png" alt="SqlSync" width="100%"></p>

<p align="center"><a href="README.md">Tiếng Việt</a> · <b>English</b></p>

SqlSync compares two Microsoft SQL Server databases and makes the Target identical to the Source, in both schema and data. The databases can live on different servers. It runs on your own machine and opens in the browser.

> [!NOTE]
> The user interface and the detailed docs are currently in Vietnamese only.

<p align="center"><img src="docs/images/demo.gif" alt="Demo: compare, review the diff and warnings, deploy the schema, sync the data" width="900"></p>

## Quick start

**Prebuilt, no .NET required.** Download the file for your system from [Releases](https://github.com/lxquang1990-cloud/SqlSync/releases/latest), unzip it, run `SqlSync.exe` (Windows) or `./SqlSync` (Linux, macOS), and open <http://localhost:5080>.

**From source, with the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):**

```bash
git clone https://github.com/lxquang1990-cloud/SqlSync.git
cd SqlSync
dotnet run --project src/SqlSync.Web
```

> [!CAUTION]
> SqlSync **writes directly to the Target**. Try it on a copy first, and always have a backup before running it against production.

## Features

- **Schema compare:** tables, indexes, keys, views (including indexed views), procedures, functions, triggers, sequences, synonyms, user-defined types and extended properties, with a line-by-line DDL diff.
- **Rename detection:** renamed tables and columns keep their data through `sp_rename`.
- **Data compare:** streaming merge-join, so whole tables are never loaded into memory. Pick tables, filter rows with a WHERE condition, or tick individual rows.
- **Data-loss warnings:** checked against the real Target data before deployment.
- **Safety:** runs in a transaction, takes a snapshot or `BACKUP DATABASE` first, and generates rollback scripts.
- **Sources:** live database, snapshot file, or a folder of `.sql` scripts in Git, in any combination.
- **Reports and automation:** HTML and Excel reports, plus an [HTTP API](docs/api.md).

**Not supported yet:** partitioning, full-text, temporal tables, memory-optimized tables, CLR, DDL triggers and modules created `WITH ENCRYPTION`. The test suite runs on SQL Server 2022; other versions are untested.

## Security

SqlSync has no login and is meant for local use only. Don't expose it to a network. See [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE). SqlSync is an independent project and is not affiliated with Microsoft. SQL Server is a trademark of Microsoft Corporation.
