#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

npm ci --prefix web --no-audit --no-fund
npm run build --prefix web
dotnet build Slipway.slnx -c Release
