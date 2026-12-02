# Spike: Requestrr + AudioBookRequest (audiobook slice)

Throwaway branch measuring the real cost of extending Requestrr for audiobooks,
instead of writing a standalone Discord bot.

Upstream: `thomst08/requestrr` @ `c310680` (net10.0, DSharpPlus 4.5.3, React SPA).

## What this branch implements

The request path end-to-end **plus notifications**, backed by
**AudioBookRequest** (not Prowlarr directly — see "Why ABR" below):

```
/request audiobook the hunger games
   → ABR GET /api/search?q=…&num_results=5        (Audible catalogue + ABS flags)
   → select menu (5 results, marks "already in library" / "already requested")
   → ABR POST /api/requests/{asin}                (Prowlarr → MAM/Jackett → Transmission)
   → "Requested … I'll let you know when it lands"

   already requested → 🔔 Notify me → AuNR
   every 60 s: ABR GET /api/requests → book.fulfilled → DM or channel post
```

Notifications reuse the existing engine pattern: one HTTP call per tick for all
pending ASINs (the Music engine asks Lidarr per artist).

New (1574 lines across 20 files; 1216 lines of C# + notes):

| file | lines |
| --- | --- |
| `RequestrrBot/Audiobooks/*` (models, interfaces, workflow, factory, settings, notification workflow) | 377 |
| `RequestrrBot/Notifications/Audiobooks/*` (repository, engine, PM + channel notifiers) | 360 |
| `RequestrrBot/DownloadClients/AudioBookRequest/*` (client + settings) | 266 |
| `RequestrrBot/ChatClients/Discord/DiscordAudiobookUserInterface.cs` | 213 |

Modified (15 files, +336 −10):

| file | what |
| --- | --- |
| `RequestrrBot/DownloadClients/DownloadClient.cs` | `+ AudioBookRequest` constant |
| `RequestrrBot/ChatClients/Discord/DiscordSettings.cs` | 2 fields + Equals/GetHashCode |
| `.../DiscordSettingsProvider.cs` | read them + config hash |
| `config/DownloadClientsSettings.cs` | typed settings |
| `SettingsTemplate.json` | `Audiobooks`, `DownloadClients.AudioBookRequest`, `AudiobookRoles`, version 2.1.5 |
| `SettingsFileUpgrader.cs` | 2.1.4 → 2.1.5 migration |
| `Startup.cs` | 2 DI registrations |
| `RequestrrBot/ChatBot.cs` | client + factory, DI for the compiled module, component routing, 2 handlers |
| `RequestrrBot/SlashCommands/SlashCommandBuilder.cs` | command type, placeholders, enabled/disabled codegen branch |
| `SlashCommands.txt` | the `[AUDIOBOOK_COMMAND_*]` template block |
| `NotificationsFile.cs`, `NotificationsTemplate.json` | `Audiobooks` array + writers |
| `RequestrrBot/Locale/Language.cs`, `LanguageExtensions.cs`, `locales/english.json` | 17 strings + token |

## Ebook slice, second pass: BookOrbit instead of Prowlarr

Z-Library serves files directly, so it cannot be a Prowlarr indexer
(Torznab/Newznab only). BookOrbit hosts it as a plugin, so the ebook slice talks
to **BookOrbit** and Prowlarr keeps only torrent indexers:

```
/request ebook neuromancer
   → BookOrbit GET /api/v1/search?q=…            (already on the shelf?)
   → BookOrbit GET /api/v1/metadata-fetch/stream?title=…&mediaKind=ebook
        (SSE: one candidate metadata record per event, from every provider)
   → select menu of *books* (author · year · provider), one entry per work
   → BookOrbit POST /api/v1/book-requests        (BookOrbit searches its sources —
        the Z-Library plugin among them — and grabs the best-scoring release)
   → "Requested … I'll DM you once it is in the library"

   every 60 s: BookOrbit GET /api/v1/search?q=… per pending query → DM
```

Differences from the Prowlarr client that shaped the code:

* **A result is a book, not a release.** The candidates come from metadata
  providers, so the picker shows author/year/source instead of seeders/size, and
  the work is deduped by title+first-author (13 stream events for "The Martian"
  collapse to 5 works).
* **The arrival check is the library**, exactly as before (a title-token match
  against `/api/v1/search`), because the promise is "in your library" rather
  than "a torrent finished". `data.books.items[]` are `{ item, matchedField,
  matchedText }` hits, not book cards.
* **The stream is Server-Sent Events and never says "done"** — it stays open
  while the slowest provider answers, so the client reads for at most 20 s with
  `HttpCompletionOption.ResponseHeadersRead` and `Timeout.InfiniteTimeSpan`
  (the client timeout cannot govern a long-lived response).
* **Auth is an API key** (`X-Api-Key: bok_…`) minted by the homelab's
  `bookorbit-init` Job with `book_request_access` + `book_request_auto_approve`:
  the second one is what turns a submitted request straight into a search
  instead of a moderation queue.

Settings: `DownloadClients.BookOrbitEbooks` (`Hostname`, `Port`, `ApiKey`,
`BaseUrl`, `UseSSL`, `MaxResults`, `LibraryId` — 0 lets BookOrbit use its own
default destination) and `Ebooks.Client = "BookOrbitEbooks"`. The settings-file
upgrade is 2.1.6 → 2.1.7, and the Prowlarr ebook client stays in the tree: a
deployment that has not migrated keeps working.

Verified against BookOrbit 3.11.0 on the homelab (2026-12-02): search for
"Neuromancer" → 5 works; request → BookOrbit grabbed, verified and imported
`/books/William Gibson/Sprawl/01. Neuromancer (2020)/` and the request reached
`available` in about 40 s; the library look-up then found it by title.

## Verified

- `dotnet build` clean (net10.0 SDK, via `nix shell nixpkgs#dotnet-sdk_10`).
- App boots: fresh `settings.json` migrates to 2.1.5 and contains the new keys;
  `/api/settings/downloadclients` and `/api/configuration` return 200.
- **Runtime slash-command codegen works**: `SlashCommandBuilder.Build()` was run
  against a fabricated `DiscordSettings` with `AudiobookDownloadClient =
  AudioBookRequest`. The generated C# (Roslyn, compiled in-process) contains
  `Task AudiobookByName0(...)` and compiled with no diagnostics and no leftover
  `[PLACEHOLDER]` tokens.
- Not verified: an actual Discord interaction (needs a bot token), and the
  "audiobook client disabled while another client is enabled" codegen branch
  (same 3 lines as the Music branch, but not exercised).

## Why ABR and not Prowlarr

Requestrr's backend contract is `IXSearcher` (rich metadata + availability),
`IXRequester` ("add this item"), `IXNotificationWorkflow` (requested →
available). Prowlarr satisfies none of them: its search returns release rows,
its "grab" is a guid from a short-lived in-memory cache, and it has no library
concept. AudioBookRequest is the audiobook analogue of Overseerr and fits all
three, so Prowlarr stays behind it where it already is.

The client is **231 lines** because ABR's API is three endpoints with plain
JSON. Lidarr's equivalent is 790 lines of DTO plumbing, so the "port the Music
slice" estimate is pessimistic — the audiobook client is the easy part.

## What is still missing

Deliberately **out of scope** (decided: no admin web UI, no approvals):

- **Approvals** — the ✅/❌ admin path. Requests download immediately instead.
- **Admin UI** — `ClientApp/src/views/Audiobooks.jsx`, a
  `Controllers/DownloadClients/...` settings controller and a React page
  (~400 lines). Not needed: settings are edited in `config/settings.json`,
  which is a better fit for a git-managed homelab anyway. Note the web UI's
  other pages still work; the new keys survive a save because
  `DownloadClientsSettings` was extended.

Still worth doing before calling it done:

1. **Locales** — the 17 strings exist in `locales/english.json` + `Language.cs`;
   the other 6 locale files fall back to their own missing strings (they just
   won't have audiobook text). ~15 min each, optional.
2. **Docker/CI** — `Requestrr.WebApi/dockerfile` needs no change (it builds the
   SPA and publishes); a fork needs an image registry + build job, or a Nix build.
3. **Real Discord smoke test** — needs a bot token: slash command registration,
   dropdown → request → notify-me → DM.

**Total: ~1,200 lines of C# for full feature parity with the request UX.** The
fork is now roughly 1.9× a standalone bot, not 2.5× — and no JSX at all.

## Sharp edges found

- Slash commands are **generated as C# source at runtime and compiled with
  Roslyn** in-process (`SlashCommandBuilder`, 512 lines, `SlashCommands.txt`
  template with `[PLACEHOLDER]` tokens). Adding a media type means touching the
  template, the placeholder replacements, the enabled branch, the disabled
  branch, and the `CommandType` enum. It works, but it is the least obvious
  seam in the codebase and errors surface only at bot startup.
- One command per "category". ABR has no profiles/folders, so the spike fakes a
  single category (`Id = 0`, name `audiobook`) to reuse `GenerateCategories`.
- `ABR` returns search results keyed by ASIN only through `GET /api/search`;
  there is no "get one book" endpoint, so the client caches the last search
  (a real implementation would add `/api/books/{asin}` upstream or keep the
  cache).
- Settings are schema-versioned with hand-written migrations
  (`SettingsFileUpgrader`); every new key needs a migration step or existing
  installs break at startup.
- The tree has a `d-sharp-v5-implementation` branch upstream, so DSharpPlus v4 →
  v5 churn is expected for a fork.

## Verdict

With notifications in, the fork is **~1,200 lines of C#** for the whole request
UX (search → pick → request → notify-me → DM on arrival), plus 336 lines of
edits. No React, no controllers, no approvals.

That is ~1.9× a standalone Python bot for the same behaviour. The fork wins if
you value: settings file + web UI for other media, role/channel permissions,
help text, multi-user notification bookkeeping, and the bot lifecycle you
inherit (reconnect/heartbeat handling in `ChatBot.cs`). It loses on: a C#
rebase against upstream (DSharpPlus v4 → v5 is in flight upstream) and net10
tooling.

The remaining sharp edges are the runtime slash-command codegen and the
schema-versioned settings migrations — both already exercised here.
