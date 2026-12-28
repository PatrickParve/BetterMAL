# Development

How to run BetterMAL without Docker, run the tests, and find your way around
the code.

## Running natively

Install:

- [.NET SDK 10](https://dotnet.microsoft.com/download)
- [Node.js 22](https://nodejs.org/) or newer
- PostgreSQL 17. The simplest way is to run only the database from Docker
  Compose:

  ```bash
  docker compose up -d postgres
  ```

Set up `.env` at the repo root as in the [README](../README.md#2-configure).
The backend and the frontend's dev server both read it.

Start the backend from its project folder, which is where it looks for `.env`:

```bash
cd backend/AnimeTracker.Api
dotnet run
```

It listens on `BACKEND_PORT` (5050) and applies database migrations when it
starts.

In a second terminal, start the frontend:

```bash
cd frontend
npm install
npm run dev
```

Vite serves the app on `FRONTEND_PORT` (5173) and passes `/api` calls on to the
backend. MyAnimeList's sign-in returns to that port, so open the app there.

## Tests and checks

The backend tests use xUnit with an in-memory database, so they need no
Postgres:

```bash
cd backend
dotnet test
```

The frontend's type check and build, and the linter:

```bash
cd frontend
npm run build
npm run lint
```

The release script has a test of its own, which needs `jq`:

```bash
bash .github/scripts/publish-release.test.sh
```

## What GitHub checks

Every push to `main` is checked on GitHub's own machines, starting from a clean
copy of the repository. Pull requests are checked the same way.

| Check | What it does |
| --- | --- |
| Backend tests | builds the backend and runs its tests |
| Frontend build and lint | type-checks, builds and lints the frontend |
| App starts in Docker | builds and starts everything with an empty database, and waits for the app to answer |
| Release script tests | runs the release script's own test |

The result shows as a green tick or a red cross next to the commit. To see what
went wrong, click the cross, then **Details** next to the check that failed.

A red cross doesn't undo the push, but no release is published until the checks
pass. Fix the problem and push again.

## Database migrations

The backend applies EF Core migrations when it starts. To add one after changing
the model, with the [`dotnet-ef`](https://learn.microsoft.com/ef/core/cli/dotnet)
tool installed:

```bash
cd backend/AnimeTracker.Api
dotnet ef migrations add <Name>
```

## Rebuilding the Docker images

`docker compose up -d --build` rebuilds whatever changed and leaves the database
alone. To rebuild one service, or to rebuild without the cache:

```bash
docker compose up -d --build backend
docker compose build --no-cache backend frontend && docker compose up -d
```

`backend/custom/` is copied into the backend image, so an edit to
`id-mapping.json` needs a rebuild too.

To start over with an empty database, which deletes everything the app holds:

```bash
docker compose down -v
```

## Making a release

Running apps learn of a new version from the repository's releases on GitHub,
and Settings then tells people it's out. A release publishes itself when the
version number goes up.

To make one, raise `<Version>` in
`backend/AnimeTracker.Api/AnimeTracker.Api.csproj` in the commit that should go
out, and push it to `main`. Once the [checks](#what-github-checks) have passed,
the Releases page shows the new version, listing the titles of the commits since
the last release. Apps running an older version show the notice within a day. A
push that leaves the number as it was publishes nothing.

Which number to raise:

- the last (1.0.0 → 1.0.1) for fixes and small polish;
- the middle (1.0.1 → 1.1.0) for new features, such as a new page or option;
- the first (1.1.0 → 2.0.0) when people have to do something themselves to
  update, such as add a new required setting to `.env`.

The numbers after the one you raise go back to 0. A change to the docs alone
needs no release.

If a release fails, its run in the Actions tab has a red cross. Open it and
read the message. If a check failed, fix that and push again: the number can stay
as it is. If the message names the version, fix the number and push again.
Otherwise, click **Re-run jobs** at the top right of the run, then **Re-run all
jobs**, or push again.

If Actions can't run, make the release by hand:

1. On the repository's main page, click **Releases**, to the right of the list
   of files, then **Draft a new release**.
2. Open **Choose a tag**, type `v` and the number in the project file, such as
   `v1.2.0`, and click **Create new tag**. Leave **Target** on `main`.
3. Leave **This is a pre-release** unticked, and click **Publish release**.

The tag has to match the number in the project file. Otherwise apps that have
updated keep showing the notice.

Running apps can see releases only while the repository is public.

## Project layout

```
.github/                    the checks (What GitHub checks) and the release script (Making a release)
backend/
  AnimeTracker.Api/         ASP.NET Core Web API
    Controllers/            the HTTP endpoints under /api
    Services/               the app's logic, one folder per area (Sync, Setup, Series, Airing, Tmdb, …)
    Data/                   EF Core context and repositories
    Models/                 database entities
    Migrations/             EF Core migrations
  AnimeTracker.Api.Tests/   xUnit tests
  custom/                   hand-made corrections to the id mapping
frontend/
  src/pages/                one component per page
  src/components/           shared UI
  src/api/                  calls to the backend
docker-compose.yml          postgres, backend and frontend
```

The C# projects and the database are named `AnimeTracker`.
