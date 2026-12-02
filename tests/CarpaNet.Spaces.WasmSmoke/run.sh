#!/bin/sh
set -e
cd "$(dirname "$0")"
dotnet build -c Release
cp main.mjs bin/Release/net10.0-browser/wwwroot/
cd bin/Release/net10.0-browser/wwwroot
node main.mjs
