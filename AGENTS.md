# Working on Slipway

[README.md](README.md) says what Slipway is. So far the folder of an application is released into the database, which makes the tables for its records and is refused when something is wrong. Whatever is done is done by the newest release, on every server and without starting it again, and an earlier one can be released again. That is ensured where the data is reached (`src/Server/Data/DataOfRelease.cs`) and not where somebody comes in. People sign in with OpenID Connect, which says who they are. An application can have several sign-ins, and each site names its own, so that one can use Google Workspace and another Microsoft Entra ID. A sign-in can also say to which record somebody belongs, such as the company that they are from, and give them a role while that is there. Slipway keeps which roles people were given in which application, and asks on every request. Studio has a sign-in of its own in the settings and depends on no release (`src/Server/Studio.cs`), so that it works while the newest one cannot be used. Who has the right to change or to release an application sees its releases there, and whoever may release can go back to an earlier one. Records are listed, added and changed over HTTP as the roles allow, and each change is kept with who made it, when, and what the values were before. A role can be for some records only, such as those of the companies that somebody belongs to, which other records or the sign-in say, and for some fields only. What it does not show is never sent. A record can refer to others, which people find by searching, and can get a number that Slipway counts. It can have rows, which are saved, guarded and remembered as a part of it, and a page of its own, which also shows its history. The application describes the steps that a record takes, such as being refused: who may take one, when, what it asks for, what it writes, and which other record it creates, such as a permit. A table on a page can show only the records for which a condition is true, such as those that wait for a decision. An entity says by which fields its records are sorted and searched, and nothing in an application names an index: Slipway makes those that the lists need. The browser asks what a site shows to this person, and draws just that with Ant Design. The types that it uses are made from the server at each build.

**Slipway is to become a platform for real use:** many applications, many people and many records, over years. What is costly to change later has to hold for that from the start. This is about how something needed is made, not a reason to build more than is needed now.

Apart from that goal, this guide says only what exists. Ideas for later are issues.

## Verify

```sh
scripts/build.sh   # first: lint and test use what it leaves
scripts/lint.sh
scripts/test.sh
```

The name of a test is a sentence with underscores that says what is true: `A_page_that_does_not_exist_is_not_found`.

## Rules

**The browser shows, the server computes and decides.** The browser never works out a value, a right or whether an entry is correct. It asks the server, which cannot trust the browser anyway.

**How the screen looks is told to Ant Design's own theme**, in `web/src/Look.tsx`, and never in styles over the library. Those are why screens come to differ from each other. Whatever the theme changes in Ant Design has its reason beside it, and what has none stays as Ant Design has it. Only how things are arranged, such as the space around them, is said where they stand. When the theme cannot do something, ask the owner first.

## What does what

| Job | Where |
|---|---|
| What the files of an application look like, reading and checking them | `src/Model/` |
| The server: releases, Studio, signing in, people and their roles, tables, records with their history, and the only way to them | `src/Server/` |
| What the browser shows | `web/` |
| The application that proves the platform | `samples/` |
| What Slipway needs beside itself to try it out | `compose.yaml`, `keycloak/` |
| Tests of what Slipway does | `tests/Model/`, `tests/Server/`, `tests/Screen/`, `tests/Slipway.Tests.csproj` |
| Tests of what holds for the whole repository | `tests/Rules/` |
| Build, lint and test | `scripts/` |
| .NET projects, versions and libraries | `Slipway.slnx`, `global.json`, `Directory.Build.props`, `Directory.Packages.props` |
| How files are written | `.editorconfig`, `.gitattributes`, `.gitignore` |
| Keel on this repository, its checks and protected files | `.keel/`, `.github/` |
| What Slipway is and how to start it | `README.md` |
| How to work here | `AGENTS.md`, `.claude/` |
