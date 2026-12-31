#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

npm ci --prefix web --no-audit --no-fund
# The types of the browser come from the server, and the server then takes the page with it.
dotnet build src/Server -c Release
dotnet src/Server/bin/Release/net10.0/Slipway.Server.dll describe | npm run types --prefix web
npm run build --prefix web
dotnet build Slipway.slnx -c Release
