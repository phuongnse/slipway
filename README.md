# Slipway

Build business applications without writing a program for each one.

You describe an application: its data, its screens and who may do what. Slipway checks the description and runs it. You will be able to do that on screen, or ask an AI agent to do it for you.

**Slipway is at its very beginning.** Today it reads an application, checks it, and shows a page with its own name. The rest of what you read above is where it is going.

## Try it

You need two things:

- **The .NET SDK 10.0.3xx**, such as 10.0.300. Other versions of .NET 10 do not work. Pick it from the [list of downloads](https://dotnet.microsoft.com/download/dotnet/10.0).
- **[Node.js](https://nodejs.org)** 22.12 or newer.

```sh
scripts/build.sh
dotnet run --project src/Server -- --application samples/trade-permits
```

Then open the address that it prints.

`samples/trade-permits` is an application: a folder of files that describe it. Make a mistake in one of them and start again. Slipway then tells you everything that is wrong, and where.

## Change something

Read [AGENTS.md](AGENTS.md) first. It is short, and it is for people too.
