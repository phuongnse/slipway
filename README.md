# Slipway

Build business applications without writing a program for each one.

You describe an application: its data, its screens and who may do what. Slipway checks the description and runs it. You will be able to do that on screen, or ask an AI agent to do it for you.

**Slipway is at its very beginning.** Today it runs one small application: companies apply for permits on a site of their own, each time under a programme, with the products and how much of each. Officers enter the applications that come on paper. Slipway gives each one a number and shows it on a page of its own, together with its history: who changed what, and when. One officer assesses an application, and another one issues the permit or sends the application back. Each of them finds in the menu what waits for them. Companies complete an application when an officer says that something is missing, and they see their permits. Programmes, products and companies are lists of their own. People sign in, look at what is there, and add or change something if their role allows it. The rest of what you read above is where it is going.

## Try it

You need three things:

- **The .NET SDK 10.0.4xx**, the newest one, since each brings repairs for .NET itself. Pick it from the [list of downloads](https://dotnet.microsoft.com/download/dotnet/10.0).
- **[Node.js](https://nodejs.org)** 22.19 or newer.
- **[Docker](https://docs.docker.com/get-docker)**, which runs the database and [Keycloak](https://www.keycloak.org), where people sign in.

```sh
scripts/build.sh
docker compose up --wait
dotnet run --project src/Server -- release samples/trade-permits
dotnet run --project src/Server
```

Open http://localhost:5080, choose the office, and sign in as `programme-keeper`. The password is the same word.

Slipway knows you now, but you may not do anything yet. Give yourself a role, in a second terminal:

```sh
dotnet run --project src/Server -- give programme-keeper programme-keeper
```

The first word is the role and the second the person. Load the page again, and you can add your first programme, your first product and your first company. `take` takes the role away again, and `people` lists everybody with the roles that were given to them.

The button on the page signs you out. The second account is `officer`, with the password `officer`. Sign in and give it the role `officer` in the same way. Officers enter applications: open Applications in the menu, press Add, and choose a company, a programme and the products by typing a part of their names. The first list in the menu has what waits to be assessed. On the page of an application they propose the permit, ask for more, or refuse it. The lists of programmes, products and companies they may only look at.

Who proposed a permit cannot issue it. To be the second officer, give `programme-keeper` the role `officer` too, and sign in with that account: the second list has the application, and on its page you can issue the permit, or send the application back with a reason.

Companies have a site of their own, with accounts of their own: `first-company` and `second-company`, each with its name as the password. Go to http://localhost:5080 again, choose the companies, and sign in as `first-company`. Slipway says that the company `DN-0001` is not there yet. Add a company with this code as `programme-keeper` and load the page again. Whoever comes from it can now enter applications for it, and sees how far each one is, why one was refused, and its permits. Nobody had to give them a role. The code of the second company is `DN-0002`.

A company cannot change an application that it has submitted. When something is missing, the officer who assesses it presses "Ask for more" and says what. The company then changes the application and submits it again.

The page speaks Vietnamese or English, as your browser asks.

When you are done, `docker compose down` stops both and keeps the records, the people and their roles. With `--volumes` they are deleted too.

## What it runs

`samples/trade-permits` is an application: a folder of files that describe it. Slipway does not run the folder itself. You release it, which puts all of its files into the database, and the newest release is what runs.

To change the application, change its files and release the folder again. Slipway first checks the files, the settings and the records that are there. When something is wrong, it tells you all of it, and nothing is released. Otherwise the release counts at once, on every server and for whatever is done from then on. People stay signed in, unless the release changes how they sign in. Nothing has to be started again, unless the release needs a new setting (see below). Whoever has a page open from before is told to load it again.

A field, a kind of rows or an entity that you take out of the application goes from the database too when nothing is in it. When something is, the release is refused.

| Command | What it does |
|---|---|
| `release <folder>` | Checks a folder and releases it |
| `releases` | Lists the releases, with the files that changed in each |
| `back <number>` | Releases the files of an earlier release again, for when something was wrong with a later one |
| `export <number> <folder>` | Writes the files of a release into a new folder, where you can go on working with them |

`back` is refused like any other release, such as when people have entered something already in a field that the earlier one does not have. Then correct the files of the newest release instead.

A release can need a new setting, such as that of another sign-in. Slipway reads its settings only when it starts. So set it and start every server again before you release. Slipway takes the settings of a sign-in that is still to come when they are complete.

Each stands where `release samples/trade-permits` does above. Any word that is no command, such as `help`, shows all commands.

Which application, database and sign-in it uses stands in `src/Server/Properties/launchSettings.json`. That file is only for trying Slipway out. Elsewhere you say it when you start Slipway or give it a command, and it tells you what is missing. The setting `application` is the name in `application.json`.

**An installation from before there were releases** had a folder as that setting. Set the name instead, and then release the folder once. The records, the people and their roles stay as they are.

## Studio

Studio is where people look after an application, at `/studio`. So far it shows the releases: when each came, who released it and what it changed. Whoever may release can go back to an earlier one there, as with the command `back`.

To try it, open http://localhost:5080/studio and sign in as `programme-keeper`. Nobody may do anything there at first, so give yourself the right to release, and load the page again:

```sh
dotnet run --project src/Server -- allow release programme-keeper
```

There are two rights, `release` and `change`. Whoever has one of them sees the releases, and nothing in Studio can be changed yet. `disallow` takes a right away again. These rights have nothing to do with the roles in the application: whoever looks after it does not see its records, and no role lets anybody into Studio.

Where people sign in to Studio, you say when you start Slipway, with the settings `studio:address`, `studio:client`, `studio:secret` and, if you need it, `studio:requires`. They mean the same as those of a sign-in below. The addresses to register there end with `/studio-signin` and `/studio-signout-callback`. Without these settings there is no Studio.

With Studio, Slipway starts also when the newest release cannot be used, or when nothing is released yet. Everybody is told then that the application cannot be used, and the log says why. Somebody who may release can go back from it in Studio.

## Where people sign in

Slipway keeps no passwords. People sign in where they have an account already, such as Google Workspace, Microsoft Entra ID or a Keycloak of your own. It has to speak OpenID Connect.

An application has a file for each way to sign in, in the folder `sign-ins`, and each site names the one that it uses. With a second file you can have a site for your staff and another for guests who sign in elsewhere. People then choose a site first.

Where that is, you say when you start Slipway, under the name of the file. For `sign-ins/officers.json` and Google Workspace:

| Setting | What it says |
|---|---|
| `signIns:officers:address` | Where people sign in: `https://accounts.google.com` |
| `signIns:officers:client` | What Slipway is called there. You get this when you register Slipway with Google. |
| `signIns:officers:secret` | What Slipway proves with that it is Slipway. You get it there too. |
| `signIns:officers:requires:hd` | The domain that an account has to be of, such as `example.com` |

**Do not leave out the last one with Google**, or everybody with a Google account can sign in. They could do nothing without a role, but they have no business there. `hd` is what Google calls the domain. Another provider can have another name for what you want to ask for. When you change what is asked for, everybody who came through that sign-in has to sign in again.

When you register Slipway, you are asked which addresses people may be sent back to. Each is the address of Slipway with this after it:

- `/signin-officers`, for after signing in.
- `/signout-callback-officers`, for after signing out. Keycloak and Microsoft Entra ID need this one too. Google does not, since it cannot sign people out for Slipway.

An environment variable has two underscores in place of each colon, such as `signIns__officers__secret`.

### From which company somebody is

A sign-in can also say from which company somebody is, or to which other record they belong. The file then names the kind of record and the field that has the code, and it can give a role to whoever comes that way. This is `sign-ins/companies.json` of the sample:

```json
{
  "label": { "vi": "Doanh nghiệp", "en": "Companies" },
  "belongsTo": { "company": "code" },
  "role": "applicant"
}
```

The setting `signIns:companies:claims:company` says where the code stands in an account, such as `company_code`. It has to be in the ID token, and an account that has none there, or more than one, is not let in. Slipway reads it only when somebody signs in, so a code that is changed there, or an account that is closed, counts from the next sign-in, at the latest after 12 hours.

A role can let people add only records of their own company, as `roles/applicant.json` does. The form for a new record then has that company in it already.

**Make sure that people cannot change the code in their own account.** Whoever could would see what belongs to any company, and could do in its name all that the role allows.

## Change something

Read [AGENTS.md](AGENTS.md) first. It is short, and it is for people too.
