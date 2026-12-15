# GenOnline Server

The game services behind Command & Conquer: Generals Online (Zero Hour): sign-in, lobbies, quick match, chat, friends, stats and ladders. They replace what GameSpy did for the original game.

[![Windows](https://github.com/community-outpost/genonline-server/actions/workflows/Windows.yml/badge.svg)](https://github.com/community-outpost/genonline-server/actions/workflows/Windows.yml)
[![Linux](https://github.com/community-outpost/genonline-server/actions/workflows/Linux.yml/badge.svg)](https://github.com/community-outpost/genonline-server/actions/workflows/Linux.yml)
[![macOS](https://github.com/community-outpost/genonline-server/actions/workflows/MacOS.yml/badge.svg)](https://github.com/community-outpost/genonline-server/actions/workflows/MacOS.yml)

## Requirements

- .NET 10 SDK
- PostgreSQL 15 or newer

## Getting started

1. Build with `dotnet build GenServices.sln`.
2. Fill in `appsettings.json`, including the `Database` section (`db_provider` is `postgres`, the only database the service runs on).
3. Create the schema with `GenOnlineService migrate`. The service never migrates on its own.
4. Run `GenOnlineService`.

To upgrade, stop the service, run `GenOnlineService migrate --yes` and start the new version.

Once it's running, the API docs are at `/api/docs`.

## Permission tickets

`GET /api/v1/me/permission-ticket` signs the caller's permissions and client features with Ed25519, so the game client can use them while it is not signed in. Run `GenOnlineService permission-ticket-key` to make a key pair: put the seed in `PermissionTickets:current_key` and the key id in `current_key_id`, and build the public key into the client. `next_key` and `next_key_id` hold the key that replaces it; the service signs only with the current key. Without a current key the endpoint answers 503 `permission_ticket.unavailable`.

## Legacy import

Run `GenOnlineService import --yes` against a freshly migrated database. It reads the old production database, which is MariaDB or MySQL (the `Import` section), and writes the PostgreSQL database of the `Database` section. It verifies full row checksums before committing by default. For a faster import, `GenOnlineService import --yes --fast` checks table row counts and the exact legacy user IDs, without hashing and reading back every row. Identity sequence checks and rollback on verification failure still apply. The fast mode cannot detect column-level differences that keep the same counts and user IDs.

## Docker

```
docker run --rm -v ./appsettings.json:/app/appsettings.json:ro ghcr.io/community-outpost/genonline-server:<version> migrate --yes
docker run -p 8080:8080 -v ./appsettings.json:/app/appsettings.json:ro -v ./data:/app/data ghcr.io/community-outpost/genonline-server:<version>
```

The image listens on port 8080 over plain HTTP; put TLS in front of it. Start `./data` from a copy of `GenOnlineService/data`, and make it writable for the container's non-root user.

## Tests

```
dotnet test GenOnlineService.Tests/GenOnlineService.Tests.csproj -p:Platform=x64
```

The database tests run when `GENONLINE_PROBE_POSTGRES` holds a connection string to a server they can create databases on.

## Contributing

Changes land on `main` through pull requests. A model change needs an EF Core migration for `PostgresAppDbContext`.

Releases are tags named after the month, `vYYYY.MM.P`. A release candidate (`vYYYY.MM.P-rc.N`) goes to the test environment first, and the release tag on the same commit goes live. Each tag publishes an image and a linux-x64 archive.

## License

AGPL-3.0, see [LICENSE](LICENSE).
Third-party notices are in [LICENSE-THIRD-PARTY.md](LICENSE-THIRD-PARTY.md).
