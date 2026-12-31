# Slipway

Build business applications without writing a program for each one.

You describe an application: its data, its screens and who may do what. Slipway checks the description and runs it. You will be able to do that on screen, or ask an AI agent to do it for you.

**Slipway is at its very beginning.** Today it reads an application, checks it, makes the tables for its records, and shows a page with its own name. The rest of what you read above is where it is going.

## Try it

You need three things:

- **The .NET SDK 10.0.4xx**, the newest one, since each brings repairs for .NET itself. Pick it from the [list of downloads](https://dotnet.microsoft.com/download/dotnet/10.0).
- **[Node.js](https://nodejs.org)** 22.12 or newer.
- **[Docker](https://docs.docker.com/get-docker)**, which runs the database.

```sh
scripts/build.sh
docker compose up --wait
dotnet run --project src/Server -- --application samples/trade-permits --database "Host=localhost;Port=54320;Username=slipway;Password=only-for-trying"
```

Then open the address that it prints.

`samples/trade-permits` is an application: a folder of files that describe it. Make a mistake in one of them and start again. Slipway then tells you everything that is wrong, and where.

When you are done, `docker compose down` stops the database and keeps what is in it. With `--volumes` it is deleted too.

## Change something

Read [AGENTS.md](AGENTS.md) first. It is short, and it is for people too.
