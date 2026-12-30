# Slipway

Build business applications without writing a program for each one.

You describe an application: its data, its screens and who may do what. Slipway checks the description and runs it. You will be able to do that on screen, or ask an AI agent to do it for you.

**Slipway is at its very beginning.** Today it starts and shows a page with its name. The rest of what you read above is where it is going.

## Try it

You need two things:

- **The .NET SDK 10.0.3xx**, such as 10.0.300. Other versions of .NET 10 do not work. Pick it from the [list of downloads](https://dotnet.microsoft.com/download/dotnet/10.0).
- **[Node.js](https://nodejs.org)** 22.12 or newer.

```sh
scripts/build.sh
dotnet run --project src/Server
```

Then open the address that it prints.

## Change something

Read [AGENTS.md](AGENTS.md) first. It is short, and it is for people too.
