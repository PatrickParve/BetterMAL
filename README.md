# BetterMAL

A self-hosted front end for your MyAnimeList list. It keeps your list in its own
database, adds the views MyAnimeList doesn't have (an airing calendar, whole
franchises in watch order, recaps and stats), and syncs every change back to
your MyAnimeList account.

It runs on your own computer with Docker, for one person, with no accounts of
its own.

## Features

- **Home**: what you're watching, what airs today, and this season at a glance.
- **Airing calendar**: a week grid of when the shows on your list air, with
  per-episode dates from AniList.
- **Seasons, years and Top Anime**: browse any season or year, MyAnimeList's
  rankings or your own, and add anime to your list from there.
- **Series**: each franchise in watch order on a timeline, with how far behind
  you are and your scores next to MyAnimeList's.
- **Studio pages**: search for a studio by name, or open one from an anime, a
  series or your profile, for a page of its anime with yours marked: your
  favourites from it, your mean score, ranks and time spent on it (each rank
  opening your top studios with this one lit), what's airing now and coming
  next, the best of it you haven't seen, its anime per year and the studios it
  works with most.
- **My list**: grouped by status, with sorting and filters by score, type,
  genre, studio, source, era and more.
- **Compare lists**: set someone else's list beside yours, by their MyAnimeList
  user name or from a list file (a BetterMAL list backup or a MyAnimeList
  export), and see where your scores agree, where they differ, and what only one
  of you has. Your stats sit beside theirs too: ratings, top genres and studios,
  favourite combos, years and seasons.
- **Recap and Profile**: recap any season, year or run of years, and open its
  watching days to see your busiest days, streaks and a calendar of what you
  watched; see your stats, your ratings with an all-time score board and each
  score's anime in your list, a year-by-year calendar of everything you
  watched, favourite genres and studios, favourite seasons, where your scores
  differ most from MyAnimeList's, and rank your favourites, by dragging them
  or by picking between two at a time. On a computer, play a year back as its
  Wrapped: a full-screen journey through your favourites and figures, scene by
  scene, with songs from your anime.
- **My rank**: see where an anime stands in your ranking on its page, and where
  a series stands among your series on its page.
- **Updates**: news about the shows on your list, such as a sequel announced, a
  start date or episode count released, or a broadcast moving.
- **Hide scores**: hide MyAnimeList's scores everywhere, so they don't sway
  yours.
- **Score history**: a graph of how an anime's MyAnimeList score, or a
  franchise's average, has moved, with each episode or new season marked where
  it came out. It starts when the app does, as MyAnimeList keeps no history of
  its own.
- **Games**: Higher or Lower, a quick game of guessing which of two anime has
  the higher MyAnimeList score, and how many you can get in a row; Guess the
  Anime, where you find a hidden anime in ten guesses, each one showing how close
  it was; Guess the Opening/Ending, where you name the anime from a clip of its
  song, starting at a tenth of a second; and Timeline, where you drag five anime
  into the order they first aired.
- **Openings and endings**: every anime's and series' songs, with the artist and
  the episodes they play in, and a button to watch or listen. The search page's
  **OP/ED** switch finds a song by its title, its artist or its anime.
- **Pictures**: choose any MyAnimeList picture for an anime or a series, or,
  with a TMDB key, a full-size poster or backdrop.
- **Two-way sync**: your edits reach MyAnimeList within seconds, and changes
  made elsewhere wait for your review before they're applied.
- **Files**: back up your list, and move your ranking, chosen pictures and edit
  history to another computer.

**Stack:** ASP.NET Core 10 (C#) with EF Core, PostgreSQL 17, React 19 with
TypeScript and Vite, Docker Compose.

## Quick start

You need [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or
another Docker with Compose) and a MyAnimeList account.

### 1. Create a MyAnimeList API app

1. Go to https://myanimelist.net/apiconfig and create an app with App Type
   **other**.
2. Set the **App Redirect URL** to `http://localhost:5050/callback`.
3. Save, and copy the **Client ID** and the **Client Secret**.

### 2. Configure

```bash
cp .env.example .env
```

Open `.env` and fill in `MAL_CLIENT_ID` and `MAL_CLIENT_SECRET`. Everything
else can stay as it is (see [Configuration](#configuration)).

### 3. Start it

```bash
docker compose up -d --build
```

Open http://localhost:5173 and press **Connect to MyAnimeList**. The first run
then reads your list and fetches the details of every anime on it, about one
anime a second, so a long list takes a while. You can close the tab in the
meantime: the app opens by itself when it's ready.

Settings tells you when a new version is out. To update, pull the new changes
and run the same command again.
`docker compose down` stops the app, and your data stays in a Docker volume.

## Openings and endings

The songs and videos come from AnimeThemes and need no key or account. See
[guides/ANIMETHEMES.md](guides/ANIMETHEMES.md).

## Optional: better pictures from TMDB

With a free TMDB API key, the picture picker also offers TMDB's full-size
posters and backdrops. See [guides/TMDB.md](guides/TMDB.md).

## Configuration

All settings live in `.env`, which is git-ignored.

| Variable            | What it is                                                     | Default            |
| ------------------- | -------------------------------------------------------------- | ------------------ |
| `MAL_CLIENT_ID`     | Your MyAnimeList app's Client ID                               | *(required)*       |
| `MAL_CLIENT_SECRET` | Your MyAnimeList app's Client Secret                           | *(required)*       |
| `TMDB_API_KEY`      | TMDB v3 API key, for TMDB pictures                             | *(empty)*          |
| `BACKEND_PORT`      | Port of the backend, and part of the redirect URL you gave MAL | `5050`             |
| `FRONTEND_PORT`     | Port you open the app on                                       | `5173`             |
| `POSTGRES_DB`       | Database name                                                  | `animetracker`     |
| `POSTGRES_USER`     | Database user                                                  | `animetracker`     |
| `POSTGRES_PASSWORD` | Database password; change it before the first start            | `devlocalpassword` |
| `POSTGRES_PORT`     | Port the database is reachable on from your computer           | `5434`             |

If you change `BACKEND_PORT`, change your MyAnimeList app's redirect URL to
match.

Everything listens on `localhost` only. The app has no login, so don't expose
it to a network.

## More

- [guides/SETTINGS.md](guides/SETTINGS.md): what syncs by itself, and what each
  action on the Settings page does.
- [guides/DEVELOPMENT.md](guides/DEVELOPMENT.md): running without Docker, the
  tests, and how the code is laid out.
- [backend/custom/README.md](backend/custom/README.md): correcting an anime's
  TMDB or IMDb id.

## Credits

- Anime data and your list: the
  [MyAnimeList API](https://myanimelist.net/apiconfig/references/api/v2).
- Episode air dates and links to studios on AniList: the
  [AniList](https://anilist.co/) API.
- The MyAnimeList-to-TMDB/IMDb id mapping:
  [Fribb/anime-lists](https://github.com/Fribb/anime-lists).
- Openings and endings: [AnimeThemes](https://animethemes.moe/).
- Pictures (optional): [TMDB](https://www.themoviedb.org/). This application
  uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise
  approved by TMDB.
- The Wrapped's typefaces: [Archivo](https://github.com/Omnibus-Type/Archivo)
  and [Instrument Serif](https://github.com/Instrument/instrument-serif), both
  under the SIL Open Font License, kept beside them in
  `frontend/src/wrapped/fonts`.

BetterMAL is an independent project, not affiliated with or endorsed by
MyAnimeList, AniList or AnimeThemes.

## License

[MIT](LICENSE). The TMDB logo in `frontend/assets` is TMDB's trademark and isn't
covered by it. The services above have their own terms, which apply when you
use them through this app.
