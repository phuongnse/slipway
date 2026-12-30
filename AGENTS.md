# Working on Slipway

[README.md](README.md) says what Slipway is. So far a server reads the folder of an application, makes the tables for its records, refuses to run when something is wrong, and shows one page that knows nothing of it yet. The code that lists, adds and changes records as the roles allow is there, and nothing reaches it from outside.

**Slipway is to become a platform for real use:** many applications, many people and many records, over years. What is costly to change later has to hold for that from the start. This is about how something needed is made, not a reason to build more than is needed now.

Apart from that goal, this guide says only what exists. Ideas for later are issues.

## Verify

```sh
scripts/build.sh   # first: lint and test use what it leaves
scripts/lint.sh
scripts/test.sh
```

The name of a test is a sentence with underscores that says what is true: `An_address_that_does_not_exist_is_not_found`.

## Rule

**The browser shows, the server computes and decides.** The browser never works out a value, a right or whether an entry is correct. It asks the server, which cannot trust the browser anyway.

## What does what

| Job | Where |
|---|---|
| What the files of an application look like, reading and checking them | `src/Model/` |
| The server, with tables and records and the only way to them | `src/Server/` |
| What the browser shows | `web/` |
| The application that proves the platform | `samples/` |
| What Slipway needs beside itself to try it out | `compose.yaml` |
| Tests of what Slipway does | `tests/Model/`, `tests/Server/`, `tests/Slipway.Tests.csproj` |
| Tests of what holds for the whole repository | `tests/Rules/` |
| Build, lint and test | `scripts/` |
| .NET projects, versions and libraries | `Slipway.slnx`, `global.json`, `Directory.Build.props`, `Directory.Packages.props` |
| How files are written | `.editorconfig`, `.gitattributes`, `.gitignore` |
| Keel on this repository, its checks and protected files | `.keel/`, `.github/` |
| What Slipway is and how to start it | `README.md` |
| How to work here | `AGENTS.md`, `.claude/` |
