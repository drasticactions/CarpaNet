#!/bin/sh
set -e
cd "$(dirname "$0")"
for tfm in net10.0-browser net11.0-browser; do
  echo "== $tfm"
  dotnet publish -c Release -f "$tfm" -o "bin/smoke/$tfm"
  cp main.mjs "bin/smoke/$tfm/wwwroot/"
  (cd "bin/smoke/$tfm/wwwroot" && node main.mjs)
done
