#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

dotnet format Slipway.slnx --verify-no-changes
npm run lint --prefix web
